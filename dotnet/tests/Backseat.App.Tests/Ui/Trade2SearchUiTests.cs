using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2.Trade;
using Backseat.Windows.Audio;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class Trade2SearchUiTests
{
    private static Trade2SearchOffer CreateValidOffer(
        string league = "Conquerors of Wraeclast",
        IReadOnlyList<string>? warnings = null)
    {
        var builder = new Poe2TradeLinkBuilder();
        Poe2TradeLinkResult result = builder.BuildFromNaturalLanguage(
            "Find a helmet with 80 life and 30 fire res under 20 exalted",
            league);
        Assert.True(result.Success);
        Assert.NotNull(result.SearchUri);
        return new Trade2SearchOffer
        {
            Uri = result.SearchUri!.OriginalString,
            League = result.Spec!.League,
            Summary = result.Summary ?? string.Empty,
            SummaryPills = [.. result.Spec.SummaryPills],
            Warnings = warnings ?? [],
        };
    }

    [Fact]
    public void TurnItemViewModel_trade2_card_binds_opens_valid_uri_and_rejects_tampered_uri()
    {
        Trade2SearchOffer valid = CreateValidOffer(warnings: ["Ignored unrecognized term 'shiny'."]);
        var opened = new List<Uri>();
        var copied = new List<string>();
        var errors = new List<string>();

        var turn = new TurnItemViewModel(
            "turn-trade-1",
            onOpenTrade2Uri: uri => opened.Add(uri),
            onCopyTrade2Link: link => copied.Add(link),
            onTrade2Error: err => errors.Add(err));

        turn.SetTrade2Search(valid);
        Assert.True(turn.HasTrade2Search);
        Assert.NotNull(turn.Trade2Search);
        Assert.Equal("Conquerors of Wraeclast", turn.Trade2Search!.League);
        Assert.True(turn.Trade2Search.HasSummaryPills);
        Assert.True(turn.Trade2Search.HasWarnings);
        Assert.Equal("Copy link", turn.Trade2Search.CopyButtonLabel);

        turn.Trade2Search.OpenCommand.Execute(null);
        Assert.Single(opened);
        Assert.Equal(valid.Uri, opened[0].OriginalString);

        turn.Trade2Search.CopyCommand.Execute(null);
        Assert.Single(copied);
        Assert.Equal(valid.Uri, copied[0]);
        Assert.True(turn.Trade2Search.IsCopied);
        Assert.Equal("Copied", turn.Trade2Search.CopyButtonLabel);
        turn.Trade2Search.ResetCopyState();
        Assert.False(turn.Trade2Search.IsCopied);
        Assert.Equal("Copy link", turn.Trade2Search.CopyButtonLabel);
        Assert.Empty(errors);

        // Tampered non-Trade2 / http URIs rejected on direct card VM invocation.
        var tamperedCard = new Trade2SearchCardViewModel(
            new Trade2SearchOffer
            {
                Uri = "http://www.pathofexile.com/trade2/search/poe2/Standard?q=%7B%22query%22%3A%7B%7D%7D",
                League = "Standard",
            },
            onOpenUri: uri => opened.Add(uri),
            onCopyLink: link => copied.Add(link),
            onError: err => errors.Add(err));
        tamperedCard.OpenCommand.Execute(null);
        tamperedCard.CopyCommand.Execute(null);
        Assert.Single(opened);
        Assert.Single(copied);
        Assert.Equal(2, errors.Count);

        // Tampered offer passed to SetTrade2Search clears/rejects cleanly.
        turn.SetTrade2Search(new Trade2SearchOffer
        {
            Uri = "https://evil.example/trade2/search/poe2/Standard?q=%7B%22query%22%3A%7B%7D%7D",
            League = "Standard",
        });
        Assert.False(turn.HasTrade2Search);
        Assert.Null(turn.Trade2Search);
        tamperedCard.Dispose();
        turn.DisposeTrade2();
    }

    [Fact]
    public void Trade2_copy_handles_com_exception_safely()
    {
        Trade2SearchOffer valid = CreateValidOffer();
        var errors = new List<string>();
        using var card = new Trade2SearchCardViewModel(
            valid,
            onCopyLink: _ => throw new COMException("Clipboard busy", unchecked((int)0x800401D0)),
            onError: err => errors.Add(err));

        card.CopyCommand.Execute(null);
        Assert.False(card.IsCopied);
        Assert.Equal("Copy link", card.CopyButtonLabel);
        Assert.Single(errors);
    }

    [Fact]
    public async Task Trade2_copy_reset_handles_rapid_clicks_delay_and_disposal_in_flight()
    {
        Trade2SearchOffer valid = CreateValidOffer();
        int copyCount = 0;

        var dispatcher = new ManualUiDispatcher();
        using (var card = new Trade2SearchCardViewModel(
            valid,
            onCopyLink: _ => copyCount++,
            dispatcher: dispatcher,
            copiedResetDelay: TimeSpan.FromMilliseconds(1)))
        {
            card.CopyCommand.Execute(null);
            Assert.True(card.IsCopied);
            Assert.Equal(1, copyCount);
            await dispatcher.WaitForPendingCountAsync(1);
            Assert.True(card.IsCopied);
            Assert.Equal("Copied", card.CopyButtonLabel);

            // Rapid second click supersedes the first timer before either callback runs.
            card.CopyCommand.Execute(null);
            Assert.True(card.IsCopied);
            Assert.Equal(2, copyCount);
            await dispatcher.WaitForPendingCountAsync(2);

            // Firing the stale first callback must not clear the newer copied state.
            dispatcher.RunNext();
            Assert.True(card.IsCopied);
            Assert.Equal("Copied", card.CopyButtonLabel);

            // Firing the current callback resets copied state and label.
            dispatcher.RunNext();
            Assert.False(card.IsCopied);
            Assert.Equal("Copy link", card.CopyButtonLabel);
            Assert.Equal(0, dispatcher.PendingCount);
        }

        // Disposing after the reset callback is queued suppresses the stale reset on drain.
        var inFlightDispatcher = new ManualUiDispatcher();
        var inFlightCard = new Trade2SearchCardViewModel(
            valid,
            onCopyLink: _ => copyCount++,
            dispatcher: inFlightDispatcher,
            copiedResetDelay: TimeSpan.FromMilliseconds(1));
        inFlightCard.CopyCommand.Execute(null);
        Assert.True(inFlightCard.IsCopied);
        await inFlightDispatcher.WaitForPendingCountAsync(1);
        inFlightCard.Dispose();
        inFlightCard.Dispose(); // Idempotent
        inFlightDispatcher.RunNext();
        Assert.True(inFlightCard.IsCopied); // Callback suppressed after dispose
        Assert.Equal("Copied", inFlightCard.CopyButtonLabel);
        Assert.Equal(0, inFlightDispatcher.PendingCount);

        // Disposing before a long reset timer elapses cancels cleanly without queueing reset work.
        var earlyDispatcher = new ManualUiDispatcher();
        var earlyCard = new Trade2SearchCardViewModel(
            valid,
            onCopyLink: _ => copyCount++,
            dispatcher: earlyDispatcher,
            copiedResetDelay: TimeSpan.FromMinutes(1));
        earlyCard.CopyCommand.Execute(null);
        Assert.True(earlyCard.IsCopied);
        earlyCard.Dispose();
        earlyCard.Dispose(); // Idempotent
        Assert.True(earlyCard.IsCopied);
        Assert.Equal(0, earlyDispatcher.PendingCount);
    }

    [Fact]
    public void LiveViewModel_eviction_disposes_trade2_and_load_earlier_preserves_trade2_cards()
    {
        StaTestApplication.RunOnSta(() =>
        {
            var dispatcher = new ImmediateUiDispatcher();
            using var toasts = new ToastService(dispatcher);
            var orchestrator = new LiveFakeOrchestrator();
            var clipboard = new LiveFakeClipboard();
            using var vm = new LiveViewModel(dispatcher, toasts, orchestrator, memory: null, clipboard: clipboard);

            Trade2SearchOffer earlyOffer = CreateValidOffer("Hardcore");
            var turns = new List<TurnRecord>();
            for (int i = 0; i < LiveViewModel.DefaultVisibleTurnWindow + 5; i++)
            {
                turns.Add(new TurnRecord
                {
                    TurnId = $"turn-{i}",
                    Question = $"Q{i}",
                    Answer = $"A{i}",
                    Mode = PttMode.Typed,
                    Status = "done",
                    Trade2Search = i == 0 ? earlyOffer : null,
                });
            }

            vm.ApplySnapshot(LiveTestData.Ready() with { Turns = turns });
            Assert.Equal(LiveViewModel.DefaultVisibleTurnWindow, vm.Turns.Count);
            Assert.True(vm.HasEarlierMessages);

            // Paging earlier restores turn-0 with its validated Trade2 card intact.
            vm.LoadEarlierMessagesCommand.Execute(null);
            TurnItemViewModel earliest = Assert.Single(vm.Turns, t => t.TurnId == "turn-0");
            Assert.True(earliest.HasTrade2Search);
            Assert.Equal("Hardcore", earliest.Trade2Search!.League);

            // Start an active copy timer, then evict turns via Clear Chat snapshot.
            earliest.Trade2Search.CopyCommand.Execute(null);
            Assert.True(earliest.Trade2Search.IsCopied);

            vm.ApplySnapshot(LiveTestData.Ready() with { Turns = [] });
            Assert.Empty(vm.Turns);
            // Calling ResetCopyState/Dispose on evicted card is safe (no race or throw).
            earliest.DisposeTrade2();
        });
    }

    [Fact]
    public void AppHost_TryLaunchTrade2ExternalUri_validates_disposes_and_surfaces_errors()
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        int startCalls = 0;

        // Invalid URI rejected without calling processStarter.
        bool blocked = AppHost.TryLaunchTrade2ExternalUri(
            new Uri("https://evil.example/trade2/search/poe2/Standard?q=%7B%22query%22%3A%7B%7D%7D"),
            _ =>
            {
                startCalls++;
                return null;
            },
            err => errors.Add(err),
            warn => warnings.Add(warn));
        Assert.False(blocked);
        Assert.Equal(0, startCalls);
        Assert.Single(errors);
        Assert.Single(warnings);

        // Valid URI calls starter with UseShellExecute=true and absolute URI.
        errors.Clear();
        warnings.Clear();
        Uri validUri = new Poe2TradeLinkBuilder()
            .BuildFromNaturalLanguage("Find a helmet under 20 exalted", "Standard")
            .SearchUri!;
        System.Diagnostics.ProcessStartInfo? captured = null;
        bool launched = AppHost.TryLaunchTrade2ExternalUri(
            validUri,
            info =>
            {
                captured = info;
                startCalls++;
                return null;
            },
            err => errors.Add(err),
            warn => warnings.Add(warn));
        Assert.True(launched);
        Assert.Equal(1, startCalls);
        Assert.NotNull(captured);
        Assert.True(captured!.UseShellExecute);
        Assert.Equal(validUri.AbsoluteUri, captured.FileName);
        Assert.Empty(errors);

        // Launch exception is caught, logged, and surfaced cleanly.
        bool failed = AppHost.TryLaunchTrade2ExternalUri(
            validUri,
            _ => throw new InvalidOperationException("No browser registered"),
            err => errors.Add(err),
            warn => warnings.Add(warn));
        Assert.False(failed);
        Assert.Single(errors);
        Assert.Single(warnings);
    }

    [Fact]
    public async Task SettingsViewModel_trade_league_preserves_trailing_space_mid_typing()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "backseat-trade2-space-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.toml");
            File.WriteAllText(configPath, "[poe2]\nenabled = true\ntrade_league = \"Standard\"\n");
            AppConfig cfg = new ConfigLoader().Load(configPath);
            var configService = new ConfigService(configPath, cfg);
            var dispatcher = new ImmediateUiDispatcher();
            using var toasts = new ToastService(dispatcher);
            using var vm = new SettingsViewModel(
                dispatcher,
                toasts,
                configService,
                new StubAudioDeviceService(),
                autoSaveDebounceDelay: TimeSpan.FromMilliseconds(5));

            await vm.LoadAsync();
            vm.TradeLeague = "Conquerors";
            await vm.FlushPendingSaveAsync();
            Assert.Equal("Conquerors", cfg.Poe2.TradeLeague);

            // Trailing space mid-typing must not be eaten and must not re-dirty or error.
            vm.TradeLeague = "Conquerors ";
            Assert.Equal("Conquerors ", vm.TradeLeague);
            Assert.Null(vm.TradeLeagueError);
            Assert.False(vm.IsDirty);
            await vm.FlushPendingSaveAsync();
            Assert.Equal("Conquerors ", vm.TradeLeague);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void LiveViewModel_session_restore_strips_tampered_trade2_and_accepts_valid()
    {
        StaTestApplication.RunOnSta(() =>
        {
            var opened = new List<Uri>();
            var dispatcher = new ImmediateUiDispatcher();
            var toasts = new ToastService(dispatcher);
            var orchestrator = new LiveFakeOrchestrator();
            var clipboard = new LiveFakeClipboard();
            using var vm = new LiveViewModel(
                dispatcher,
                toasts,
                orchestrator,
                memory: null,
                clipboard: clipboard,
                openExternalUri: uri => opened.Add(uri));

            Trade2SearchOffer valid = CreateValidOffer("Hardcore");
            UiSnapshot snapshot = LiveTestData.Ready() with
            {
                Turns =
                [
                    new TurnRecord
                    {
                        TurnId = "turn-tampered",
                        Question = "Find helm",
                        Answer = "Here you go.",
                        Mode = PttMode.Typed,
                        Status = "done",
                        Trade2Search = new Trade2SearchOffer
                        {
                            Uri = "https://attacker.example/trade2/search/poe2/Standard?q=%7B%22query%22%3A%7B%7D%7D",
                            League = "Standard",
                        },
                    },
                    new TurnRecord
                    {
                        TurnId = "turn-valid",
                        Question = "Find helm",
                        Answer = "Here you go.",
                        Mode = PttMode.Typed,
                        Status = "done",
                        Trade2Search = valid,
                    },
                ],
            };

            vm.ApplySnapshot(snapshot);
            Assert.Equal(2, vm.Turns.Count);
            Assert.False(vm.Turns[0].HasTrade2Search);
            Assert.True(vm.Turns[1].HasTrade2Search);
            Assert.Equal("Hardcore", vm.Turns[1].Trade2Search!.League);

            vm.Turns[1].Trade2Search!.OpenCommand.Execute(null);
            Assert.Single(opened);
            Assert.Equal(valid.Uri, opened[0].OriginalString);

            // Live event update attaches to existing turn.
            Trade2SearchOffer standardOffer = CreateValidOffer("Standard");
            Assert.True(vm.ApplyTrade2Search("turn-tampered", standardOffer));
            Assert.True(vm.Turns[0].HasTrade2Search);
            Assert.Equal("Standard", vm.Turns[0].Trade2Search!.League);

            toasts.Dispose();
        });
    }

    [Fact]
    public async Task SettingsViewModel_trade_league_validates_hot_reloads_and_persists()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "backseat-trade2-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.toml");
            File.WriteAllText(configPath, "[poe2]\nenabled = true\n");
            AppConfig cfg = new ConfigLoader().Load(configPath);
            var configService = new ConfigService(configPath, cfg);
            var dispatcher = new ImmediateUiDispatcher();
            using var toasts = new ToastService(dispatcher);
            using var vm = new SettingsViewModel(
                dispatcher,
                toasts,
                configService,
                new StubAudioDeviceService(),
                autoSaveDebounceDelay: TimeSpan.FromMilliseconds(5));

            await vm.LoadAsync();
            Assert.Equal(Poe2TradeLeagues.DefaultSeasonalLeague, vm.TradeLeague);
            Assert.Null(vm.TradeLeagueError);
            Assert.Equal(Poe2TradeLeagues.Presets.Count, vm.TradeLeaguePresets.Count);

            // Invalid league blocks save and surfaces inline error.
            vm.TradeLeague = "../evil";
            Assert.NotNull(vm.TradeLeagueError);
            Assert.True(vm.HasValidationErrors);
            Assert.False(vm.CanSave);

            vm.TradeLeague = "!!!";
            Assert.NotNull(vm.TradeLeagueError);

            vm.TradeLeague = new string('A', 65);
            Assert.NotNull(vm.TradeLeagueError);

            // Preset league saves cleanly with zero restart.
            vm.TradeLeague = Poe2TradeLeagues.Standard;
            Assert.Null(vm.TradeLeagueError);
            Assert.False(vm.HasValidationErrors);
            await vm.FlushPendingSaveAsync();
            Assert.Equal("Standard", cfg.Poe2.TradeLeague);
            Assert.Empty(vm.RestartRequired);

            // Custom valid league hot-reloads cleanly with zero restart.
            vm.TradeLeague = "Custom League 2";
            Assert.Null(vm.TradeLeagueError);
            await vm.FlushPendingSaveAsync();
            Assert.Equal("Custom League 2", cfg.Poe2.TradeLeague);
            Assert.Empty(vm.RestartRequired);

            AppConfig reloaded = new ConfigLoader().Load(configPath);
            Assert.Equal("Custom League 2", reloaded.Poe2.TradeLeague);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void VisualQa_trade2_live_card_and_settings_picker_render_cleanly_in_both_themes_and_widths()
    {
        StaTestApplication.RunOnSta(() =>
        {
            string previousTheme = ThemePaletteService.CurrentThemeKey;
            string? qaDir = Environment.GetEnvironmentVariable("BACKSEAT_TRADE2_QA_DIR");
            if (!string.IsNullOrWhiteSpace(qaDir))
            {
                Directory.CreateDirectory(qaDir);
            }

            try
            {
                string[] themes = [ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure];
                (string Label, double Width, double Height)[] viewports =
                [
                    ("wide", 1280, 820),
                    ("narrow", 760, 800),
                ];

                Trade2SearchOffer offer = CreateValidOffer(
                    "Conquerors of Wraeclast",
                    warnings: ["Ignored unrecognized term 'gg'."]);

                foreach (string theme in themes)
                {
                    ThemePaletteService.ApplyTheme(theme);

                    foreach ((string vpLabel, double width, double height) in viewports)
                    {
                        // 1. Live view with Trade2 Search Card in an assistant turn.
                        RunWithBindingTrace(() =>
                        {
                            using var harness = new LiveHarness();
                            LiveViewModel vm = harness.ViewModel;
                            UiSnapshot snapshot = LiveTestData.Ready() with
                            {
                                Turns =
                                [
                                    new TurnRecord
                                    {
                                        TurnId = "turn-qa-1",
                                        Question = "Find me a rare helmet with 80 life, 30 fire res, under 20 exalted",
                                        Answer = "Here is a pre-filtered Trade2 search for a helmet matching your life, fire resistance, and budget. Prioritize high open prefixes so you can craft more life or armour.",
                                        Mode = PttMode.Voice,
                                        Status = "done",
                                        TotalMs = 1400,
                                        Model = "gemini-4-neon-low",
                                        Trade2Search = offer,
                                    },
                                ],
                            };
                            vm.ApplySnapshot(snapshot);
                            var liveView = new LiveView { DataContext = vm };

                            var window = new Window
                            {
                                Content = liveView,
                                Width = width,
                                Height = height,
                                Background = (Brush)Application.Current.FindResource("BgCanvasBrush"),
                            };
                            TestWindowPlacement.PositionOnSecondaryMonitor(window);
                            window.Show();
                            PumpDispatcher();
                            window.UpdateLayout();

                            AssertWindowOnNonPrimaryIfAvailable(window);
                            Trade2SearchCardControl card = FindVisualChild<Trade2SearchCardControl>(liveView)!;
                            Assert.NotNull(card);
                            Assert.Equal(Visibility.Visible, card.Visibility);
                            Assert.True(card.ActualWidth > 200, $"Trade2 card too narrow ({card.ActualWidth}) at {vpLabel}");
                            Assert.True(card.ActualHeight > 60, $"Trade2 card collapsed ({card.ActualHeight}) at {vpLabel}");

                            Button openBtn = FindButtonByAutomationName(card, "Open Trade2 Search")!;
                            Button copyBtn = FindButtonByAutomationName(card, "Copy Trade2 search link")!;
                            Assert.NotNull(openBtn);
                            Assert.NotNull(copyBtn);
                            AssertInsideBounds(openBtn, card, $"{theme}/{vpLabel}/OpenButton");
                            AssertInsideBounds(copyBtn, card, $"{theme}/{vpLabel}/CopyButton");

                            if (!string.IsNullOrWhiteSpace(qaDir))
                            {
                                SaveElementPng(liveView, (int)width, (int)height, Path.Combine(qaDir, $"live-trade2-{theme}-{vpLabel}.png"));
                            }

                            window.Close();
                        });

                        // 2. Settings -> Games & Profiles (PoE2 Trade2 league picker).
                        RunWithBindingTrace(() =>
                        {
                            var dispatcher = new ImmediateUiDispatcher();
                            using var toasts = new ToastService(dispatcher);
                            var cfgService = new FakeConfigService(ConfigService.ToView(new AppConfig()));
                            using var settingsVm = new SettingsViewModel(
                                dispatcher,
                                toasts,
                                cfgService,
                                new StubAudioDeviceService());
                            settingsVm.LoadAsync().GetAwaiter().GetResult();
                            settingsVm.ActiveSection = SettingsSection.GamesAndProfiles;

                            var settingsView = new SettingsView { DataContext = settingsVm };
                            var window = new Window
                            {
                                Content = settingsView,
                                Width = width,
                                Height = height,
                                Background = (Brush)Application.Current.FindResource("BgCanvasBrush"),
                            };
                            TestWindowPlacement.PositionOnSecondaryMonitor(window);
                            window.Show();
                            PumpDispatcher();
                            window.UpdateLayout();

                            AssertWindowOnNonPrimaryIfAvailable(window);
                            ComboBox leagueCombo = FindComboBoxByAutomationName(settingsView, "Trade2 league")!;
                            Assert.NotNull(leagueCombo);
                            Assert.Equal(Visibility.Visible, leagueCombo.Visibility);
                            Assert.Equal("Conquerors of Wraeclast", leagueCombo.Text);
                            Assert.True(leagueCombo.ActualWidth >= 180, $"Trade2 league ComboBox too narrow ({leagueCombo.ActualWidth}) at {vpLabel}");

                            if (!string.IsNullOrWhiteSpace(qaDir))
                            {
                                SaveElementPng(settingsView, (int)width, (int)height, Path.Combine(qaDir, $"settings-trade2-{theme}-{vpLabel}.png"));
                            }

                            window.Close();
                        });
                    }
                }
            }
            finally
            {
                ThemePaletteService.ApplyTheme(previousTheme);
            }
        });
    }

    private sealed class StubAudioDeviceService : IAudioDeviceService
    {
        public Task<DevicesResponse> GetAsync() => Task.FromResult(new DevicesResponse { Inputs = [], Outputs = [] });
    }

    private sealed class CapturingTraceListener : TraceListener
    {
        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }
    }

    private static void RunWithBindingTrace(Action action)
    {
        var listener = new CapturingTraceListener();
        TraceSource source = PresentationTraceSources.DataBindingSource;
        SourceLevels previous = source.Switch.Level;
        source.Switch.Level = SourceLevels.Error | SourceLevels.Warning;
        source.Listeners.Add(listener);
        try
        {
            action();
        }
        finally
        {
            source.Listeners.Remove(listener);
            source.Switch.Level = previous;
        }

        Assert.True(
            listener.Messages.Count == 0,
            "Unexpected WPF binding errors/warnings:\n" + string.Join("\n", listener.Messages));
    }

    private static void AssertWindowOnNonPrimaryIfAvailable(Window window)
    {
        if (TestWindowPlacement.TryGetSecondaryMonitor(out _))
        {
            Assert.True(
                TestWindowPlacement.IsWindowOnNonPrimaryMonitor(window),
                "Test window must render on the non-primary monitor.");
        }
    }

    private static void AssertInsideBounds(FrameworkElement child, FrameworkElement container, string label)
    {
        Point topLeft = child.TranslatePoint(new Point(0, 0), container);
        Point bottomRight = child.TranslatePoint(new Point(child.ActualWidth, child.ActualHeight), container);
        Assert.True(topLeft.X >= -1, $"{label} clipped left ({topLeft.X})");
        Assert.True(bottomRight.X <= container.ActualWidth + 1, $"{label} clipped right ({bottomRight.X} > {container.ActualWidth})");
        Assert.True(bottomRight.Y <= container.ActualHeight + 1, $"{label} clipped bottom ({bottomRight.Y} > {container.ActualHeight})");
    }

    private static void SaveElementPng(FrameworkElement element, int width, int height, string filePath)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(filePath);
        encoder.Save(stream);
    }

    private static void PumpDispatcher()
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Render);
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                return typed;
            }

            T? nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static Button? FindButtonByAutomationName(DependencyObject root, string name)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button && string.Equals(AutomationProperties.GetName(button), name, StringComparison.Ordinal))
            {
                return button;
            }

            Button? nested = FindButtonByAutomationName(child, name);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static ComboBox? FindComboBoxByAutomationName(DependencyObject root, string name)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is ComboBox combo && string.Equals(AutomationProperties.GetName(combo), name, StringComparison.Ordinal))
            {
                return combo;
            }

            ComboBox? nested = FindComboBoxByAutomationName(child, name);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private sealed class ManualUiDispatcher : IUiDispatcher
    {
        private readonly object _gate = new();
        private readonly Queue<Action> _pending = new();
        private readonly List<TaskCompletionSource<bool>> _waiters = [];

        public int PendingCount
        {
            get
            {
                lock (_gate)
                {
                    return _pending.Count;
                }
            }
        }

        public bool CheckAccess() => false;

        public void BeginInvoke(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            List<TaskCompletionSource<bool>> waiters;
            lock (_gate)
            {
                _pending.Enqueue(action);
                waiters = [.. _waiters];
                _waiters.Clear();
            }

            foreach (TaskCompletionSource<bool> waiter in waiters)
            {
                waiter.TrySetResult(true);
            }
        }

        public async Task WaitForPendingCountAsync(int expected)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                Task waitTask;
                lock (_gate)
                {
                    if (_pending.Count >= expected)
                    {
                        return;
                    }

                    var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiters.Add(waiter);
                    waitTask = waiter.Task;
                }

                TimeSpan remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    throw new TimeoutException(
                        $"Timed out waiting for {expected} queued dispatcher callback(s); pending={PendingCount}.");
                }

                await waitTask.WaitAsync(remaining);
            }
        }

        public void RunNext()
        {
            Action action;
            lock (_gate)
            {
                action = _pending.Dequeue();
            }

            action();
        }

        public Task InvokeAsync(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            action();
            return Task.CompletedTask;
        }

        public Task InvokeAsync(Func<Task> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            return action();
        }

        public Task<T> InvokeAsync<T>(Func<T> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            return Task.FromResult(action());
        }

        public Task<T> InvokeAsync<T>(Func<Task<T>> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            return action();
        }
    }
}
