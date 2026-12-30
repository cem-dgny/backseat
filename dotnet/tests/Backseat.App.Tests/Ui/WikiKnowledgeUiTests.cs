using System.Diagnostics;
using System.IO;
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
using Backseat.Core.Knowledge;
using Backseat.Windows.Audio;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class WikiKnowledgeUiTests
{
    private static byte[] CreateVisibleTestPngBytes()
    {
        const int size = 32;
        int stride = size * 4;
        byte[] pixels = new byte[stride * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int i = (y * stride) + (x * 4);
                bool border = x < 2 || x >= size - 2 || y < 2 || y >= size - 2;
                bool band = y >= 11 && y <= 20 && x >= 4 && x <= 27;
                bool buckle = y >= 9 && y <= 22 && x >= 12 && x <= 19;
                if (border)
                {
                    // BGRA muted gold border
                    pixels[i] = 0x5D;
                    pixels[i + 1] = 0x9A;
                    pixels[i + 2] = 0xEA;
                    pixels[i + 3] = 0xFF;
                }
                else if (buckle)
                {
                    // Bright gold buckle
                    pixels[i] = 0x79;
                    pixels[i + 1] = 0xD3;
                    pixels[i + 2] = 0xEC;
                    pixels[i + 3] = 0xFF;
                }
                else if (band)
                {
                    // Deep leather-amber belt
                    pixels[i] = 0x2A;
                    pixels[i + 1] = 0x56;
                    pixels[i + 2] = 0x9E;
                    pixels[i + 3] = 0xFF;
                }
                else
                {
                    // Dark translucent background
                    pixels[i] = 0x18;
                    pixels[i + 1] = 0x18;
                    pixels[i + 2] = 0x19;
                    pixels[i + 3] = 0x00;
                }
            }
        }

        var bitmap = BitmapSource.Create(
            size,
            size,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static WikiKnowledgeCardInfo SampleWikiCard(
        string cachedIconPath = "",
        string sourceUri = "https://www.poe2wiki.net/wiki/Headhunter",
        bool fromCache = true,
        IReadOnlyList<string>? keyFacts = null) => new()
    {
        Title = "Headhunter",
        KindLabel = "Item",
        Summary = "Unique Heavy Belt that steals Rare monster modifiers when you kill a Rare enemy.",
        KeyFacts = keyFacts ??
        [
            "Requires Level 40",
            "+40 to Strength and +40 to Dexterity",
            "Steals Rare monster modifiers for 60 seconds",
            "Fourth fact stored but hidden from compact card",
        ],
        SourceUri = sourceUri,
        CachedIconPath = cachedIconPath,
        FromCache = fromCache,
    };

    [Fact]
    public async Task TurnItemViewModel_wiki_card_binds_caps_display_facts_and_validates_uri_and_icon()
    {
        using var temp = new TempDirectory();
        string cacheRoot = temp.Combine("wiki-cache");
        var iconCache = new Poe2WikiIconCache(cacheRoot);
        string? validIconPath = await iconCache.SaveIconAsync("File:Headhunter.png", CreateVisibleTestPngBytes());
        Assert.NotNull(validIconPath);

        var opened = new List<Uri>();
        var errors = new List<string>();
        var turn = new TurnItemViewModel(
            "turn-wiki-1",
            onOpenWikiUri: uri => opened.Add(uri),
            onWikiError: err => errors.Add(err),
            wikiIconCacheRoot: cacheRoot);

        turn.SetWikiKnowledge(SampleWikiCard(cachedIconPath: validIconPath!));
        Assert.True(turn.HasWikiKnowledge);
        Assert.NotNull(turn.WikiKnowledge);
        Assert.Equal("Headhunter", turn.WikiKnowledge!.Title);
        Assert.Equal("Item", turn.WikiKnowledge.KindLabel);
        Assert.True(turn.WikiKnowledge.FromCache);
        Assert.Equal(4, turn.WikiKnowledge.KeyFacts.Count);
        Assert.Equal(3, turn.WikiKnowledge.DisplayFacts.Count);
        Assert.True(turn.WikiKnowledge.HasIconImage);
        Assert.False(turn.WikiKnowledge.HasFallbackIcon);
        Assert.True(turn.WikiKnowledge.HasSourceUri);

        // Icon file must not be locked after loading.
        using (FileStream fs = File.Open(validIconPath!, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.True(fs.Length > 0);
        }

        turn.WikiKnowledge.OpenCommand.Execute(null);
        Assert.Single(opened);
        Assert.Equal("https://www.poe2wiki.net/wiki/Headhunter", opened[0].AbsoluteUri);
        Assert.Empty(errors);

        // Direct VM invocation rejects non-poe2wiki.net and http:// URIs.
        var tamperedUriCard = new WikiKnowledgeCardViewModel(
            SampleWikiCard(sourceUri: "http://www.poe2wiki.net/wiki/Headhunter"),
            onOpenUri: uri => opened.Add(uri),
            onError: err => errors.Add(err),
            iconCacheRoot: cacheRoot);
        Assert.False(tamperedUriCard.HasSourceUri);
        tamperedUriCard.ExecuteOpen();
        Assert.Single(opened);
        Assert.Single(errors);

        // Uncontained or corrupt icon falls back safely without throwing.
        string outsideFile = temp.WriteFile("outside.png", "not-an-image");
        var fallbackCard = new WikiKnowledgeCardViewModel(
            SampleWikiCard(cachedIconPath: outsideFile),
            iconCacheRoot: cacheRoot);
        Assert.False(fallbackCard.HasIconImage);
        Assert.True(fallbackCard.HasFallbackIcon);
        Assert.Equal("IconShield", fallbackCard.FallbackIconKey);

        // Corrupt PNG bytes placed inside the cache dir still fall back without crashing WPF.
        string corruptInside = Path.Combine(
            iconCache.IconsDirectory,
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef.png");
        File.WriteAllBytes(corruptInside, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0xDE, 0xAD]);
        ImageSource? loaded = WikiIconLoader.LoadSafeIcon(corruptInside, cacheRoot);
        Assert.Null(loaded);
    }

    [Fact]
    public void WikiIconLoader_rejects_sibling_prefix_oversized_and_extension_mismatch()
    {
        using var temp = new TempDirectory();
        string cacheRoot = temp.Combine("wiki-cache");
        var iconCache = new Poe2WikiIconCache(cacheRoot);
        Directory.CreateDirectory(iconCache.IconsDirectory);
        byte[] validPng = CreateVisibleTestPngBytes();

        // 1. Sibling prefix bypass (icons2 alongside icons).
        string siblingDir = cacheRoot + Path.DirectorySeparatorChar + "icons2";
        Directory.CreateDirectory(siblingDir);
        string siblingPath = Path.Combine(
            siblingDir,
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.png");
        File.WriteAllBytes(siblingPath, validPng);
        Assert.Null(WikiIconLoader.LoadSafeIcon(siblingPath, cacheRoot));

        // 2. Oversized file (> MaxIconBytes / 512 KB).
        string oversizedPath = Path.Combine(
            iconCache.IconsDirectory,
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb.png");
        byte[] oversized = new byte[Poe2WikiIconCache.MaxIconBytes + 1];
        Array.Copy(validPng, oversized, validPng.Length);
        File.WriteAllBytes(oversizedPath, oversized);
        Assert.Null(WikiIconLoader.LoadSafeIcon(oversizedPath, cacheRoot));

        // 3. Extension / magic-byte mismatch (PNG bytes saved with .jpg extension).
        string mismatchPath = Path.Combine(
            iconCache.IconsDirectory,
            "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc.jpg");
        File.WriteAllBytes(mismatchPath, validPng);
        Assert.Null(WikiIconLoader.LoadSafeIcon(mismatchPath, cacheRoot));
    }

    [Fact]
    public void TryLaunchWikiExternalUri_enforces_allowlist_disposes_process_and_reports_errors()
    {
        int calls = 0;
        var errors = new List<string>();
        var warns = new List<string>();

        Assert.False(AppHost.TryLaunchWikiExternalUri(
            new Uri("https://evil.example/wiki/Headhunter"),
            _ => { calls++; return null; },
            msg => errors.Add(msg),
            msg => warns.Add(msg)));
        Assert.Equal(0, calls);
        Assert.Single(errors);
        Assert.Single(warns);

        Assert.True(AppHost.TryLaunchWikiExternalUri(
            new Uri("https://www.poe2wiki.net/wiki/Headhunter"),
            startInfo =>
            {
                calls++;
                Assert.True(startInfo.UseShellExecute);
                Assert.Equal("https://www.poe2wiki.net/wiki/Headhunter", startInfo.FileName);
                return null;
            },
            msg => errors.Add(msg),
            msg => warns.Add(msg)));
        Assert.Equal(1, calls);

        // Launch failure surfaces toast error instead of throwing.
        Assert.False(AppHost.TryLaunchWikiExternalUri(
            new Uri("https://www.poe2wiki.net/wiki/Headhunter"),
            _ => throw new InvalidOperationException("No browser"),
            msg => errors.Add(msg),
            msg => warns.Add(msg)));
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void LiveViewModel_load_earlier_preserves_wiki_cards_and_eviction_clears_them()
    {
        StaTestApplication.RunOnSta(() =>
        {
            var dispatcher = new ImmediateUiDispatcher();
            using var toasts = new ToastService(dispatcher);
            var orchestrator = new LiveFakeOrchestrator();
            var clipboard = new LiveFakeClipboard();
            using var vm = new LiveViewModel(dispatcher, toasts, orchestrator, memory: null, clipboard: clipboard);

            WikiKnowledgeCardInfo earlyCard = SampleWikiCard();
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
                    WikiKnowledge = i == 0 ? earlyCard : null,
                });
            }

            vm.ApplySnapshot(LiveTestData.Ready() with { Turns = turns });
            Assert.Equal(LiveViewModel.DefaultVisibleTurnWindow, vm.Turns.Count);
            Assert.True(vm.HasEarlierMessages);

            vm.LoadEarlierMessages();
            TurnItemViewModel? restored = vm.Turns.FirstOrDefault(t => t.TurnId == "turn-0");
            Assert.NotNull(restored);
            Assert.True(restored!.HasWikiKnowledge);
            Assert.Equal("Headhunter", restored.WikiKnowledge!.Title);

            // Eviction clears wiki cards cleanly.
            vm.ApplySnapshot(LiveTestData.Ready() with { Turns = [] });
            Assert.Empty(vm.Turns);
            Assert.False(restored.HasWikiKnowledge);
        });
    }

    [Fact]
    public async Task SettingsViewModel_wiki_toggles_default_true_hot_reload_and_disable_icons_when_lookup_off()
    {
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = new ToastService(dispatcher);
        var cfgService = new FakeConfigService(ConfigService.ToView(new AppConfig()));
        var nextPatch = new TaskCompletionSource<ConfigPatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        cfgService.PatchHandler = patch =>
        {
            FakeConfigService.ApplyPatch(cfgService.View, patch);
            nextPatch.TrySetResult(patch);
            return Task.FromResult(new ConfigPatchResult { Config = cfgService.View, RestartRequired = [] });
        };

        using var vm = new SettingsViewModel(dispatcher, toasts, cfgService, new StubAudioDeviceService());
        await vm.LoadAsync();

        Assert.True(vm.WikiLookupEnabled);
        Assert.True(vm.WikiCacheIcons);
        Assert.True(vm.CanEditWikiLookupEnabled);
        Assert.True(vm.CanEditWikiCacheIcons);

        vm.WikiLookupEnabled = false;
        Assert.False(vm.WikiLookupEnabled);
        Assert.False(vm.CanEditWikiCacheIcons);
        Assert.True(vm.WikiCacheIcons);

        ConfigPatch lookupPatch = await nextPatch.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(lookupPatch.Poe2?.WikiLookupEnabled ?? true);
        Assert.False(cfgService.View.Poe2.WikiLookupEnabled);

        nextPatch = new TaskCompletionSource<ConfigPatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.WikiLookupEnabled = true;
        Assert.True(vm.CanEditWikiCacheIcons);
        ConfigPatch reenablePatch = await nextPatch.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(reenablePatch.Poe2?.WikiLookupEnabled ?? false);

        nextPatch = new TaskCompletionSource<ConfigPatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.WikiCacheIcons = false;
        ConfigPatch iconPatch = await nextPatch.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(iconPatch.Poe2?.WikiCacheIcons ?? true);
        Assert.False(cfgService.View.Poe2.WikiCacheIcons);
        Assert.Empty(vm.RestartRequired);

        // Disabling PoE2 entirely disables both wiki controls.
        vm.Poe2Enabled = false;
        Assert.False(vm.CanEditWikiLookupEnabled);
        Assert.False(vm.CanEditWikiCacheIcons);
    }

    [Fact]
    public void WikiKnowledgeCard_and_Settings_toggles_render_cleanly_in_both_themes_and_viewports()
    {
        string? qaDir = Environment.GetEnvironmentVariable("BACKSEAT_WIKI_QA_DIR");
        if (!string.IsNullOrWhiteSpace(qaDir))
        {
            Directory.CreateDirectory(qaDir);
        }

        StaTestApplication.RunOnSta(() =>
        {
            using var temp = new TempDirectory();
            string cacheRoot = temp.Combine("wiki-cache");
            var iconCache = new Poe2WikiIconCache(cacheRoot);
            string? validIconPath = iconCache.SaveIconAsync("File:Headhunter.png", CreateVisibleTestPngBytes())
                .GetAwaiter().GetResult();
            Assert.NotNull(validIconPath);

            string previousTheme = ThemePaletteService.CurrentThemeKey;
            string[] themes = [ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure];
            (string Label, double Width, double Height)[] viewports =
            [
                ("wide", 1280, 820),
                ("narrow", 760, 800),
            ];

            try
            {
                foreach (string theme in themes)
                {
                    ThemePaletteService.ApplyTheme(theme);
                    foreach ((string vpLabel, double width, double height) in viewports)
                    {
                        // 1. Live view with BOTH cached PNG icon wiki card and fallback vector badge card.
                        RunWithBindingTrace(() =>
                        {
                            var dispatcher = new ImmediateUiDispatcher();
                            using var toasts = new ToastService(dispatcher);
                            var orchestrator = new LiveFakeOrchestrator();
                            var clipboard = new LiveFakeClipboard();
                            using var liveVm = new LiveViewModel(
                                dispatcher,
                                toasts,
                                orchestrator,
                                memory: null,
                                clipboard: clipboard,
                                wikiIconCacheRoot: cacheRoot);

                            var turns = new[]
                            {
                                new TurnRecord
                                {
                                    TurnId = "turn-wiki-icon",
                                    Question = "What does the Headhunter item do?",
                                    Answer = "Headhunter is a unique Heavy Belt that temporarily steals Rare monster modifiers when you kill a Rare enemy.",
                                    Mode = PttMode.Typed,
                                    Status = "done",
                                    Model = "gemini-4-neon-low",
                                    TotalMs = 640,
                                    WikiKnowledge = SampleWikiCard(cachedIconPath: validIconPath!, fromCache: true),
                                },
                                new TurnRecord
                                {
                                    TurnId = "turn-wiki-fallback",
                                    Question = "How does the Spark skill gem work?",
                                    Answer = "Spark launches erratic lightning projectiles that travel across the ground and hit enemies.",
                                    Mode = PttMode.Typed,
                                    Status = "done",
                                    Model = "gemini-4-neon-low",
                                    TotalMs = 520,
                                    WikiKnowledge = new WikiKnowledgeCardInfo
                                    {
                                        Title = "Spark",
                                        KindLabel = "Skill Gem",
                                        Summary = "Launches unpredictable sparks that move erratically until they hit an enemy or expire.",
                                        KeyFacts =
                                        [
                                            "Spell, Projectile, Lightning, Duration",
                                            "Fires multiple projectiles per cast",
                                            "Can ricochet off terrain",
                                        ],
                                        SourceUri = "https://www.poe2wiki.net/wiki/Spark",
                                        CachedIconPath = string.Empty,
                                        FromCache = false,
                                    },
                                },
                            };

                            liveVm.ApplySnapshot(LiveTestData.Ready() with { Turns = turns });

                            var liveView = new LiveView { DataContext = liveVm };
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
                            List<WikiKnowledgeCardControl> cards = FindVisualChildren<WikiKnowledgeCardControl>(liveView);
                            Assert.Equal(2, cards.Count);
                            foreach (WikiKnowledgeCardControl card in cards)
                            {
                                Assert.Equal(Visibility.Visible, card.Visibility);
                                Assert.True(card.ActualWidth > 200, $"Wiki card too narrow ({card.ActualWidth}) at {theme}/{vpLabel}");
                                Assert.True(card.ActualHeight > 60, $"Wiki card collapsed ({card.ActualHeight}) at {theme}/{vpLabel}");
                                Button openBtn = FindButtonByAutomationName(card, "Open on poe2wiki.net")!;
                                Assert.NotNull(openBtn);
                                AssertInsideBounds(openBtn, card, $"{theme}/{vpLabel}/OpenWikiButton");
                            }

                            if (!string.IsNullOrWhiteSpace(qaDir))
                            {
                                SaveElementPng(liveView, (int)width, (int)height, Path.Combine(qaDir, $"live-wiki-{theme}-{vpLabel}.png"));
                            }

                            window.Close();
                        });

                        // 2. Settings -> Games & Profiles (PoE2 wiki toggles).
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
                            CheckBox lookupToggle = FindCheckBoxByAutomationName(settingsView, "Auto-lookup PoE2 wiki facts (poe2wiki.net)")!;
                            CheckBox iconToggle = FindCheckBoxByAutomationName(settingsView, "Cache wiki item and gem icons locally")!;
                            Assert.NotNull(lookupToggle);
                            Assert.NotNull(iconToggle);
                            Assert.True(lookupToggle.IsChecked);
                            Assert.True(iconToggle.IsChecked);

                            if (!string.IsNullOrWhiteSpace(qaDir))
                            {
                                // Scroll the PoE2 toggles into view so the QA PNG shows them clearly.
                                lookupToggle.BringIntoView();
                                PumpDispatcher();
                                window.UpdateLayout();
                                SaveElementPng(settingsView, (int)width, (int)height, Path.Combine(qaDir, $"settings-wiki-{theme}-{vpLabel}.png"));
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

    private sealed class TempDirectory : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(),
            "backseat-wiki-ui-test-" + Guid.NewGuid().ToString("N"));

        public TempDirectory()
        {
            Directory.CreateDirectory(Root);
        }

        public string Combine(params string[] parts)
        {
            string[] all = [Root, .. parts];
            return Path.Combine(all);
        }

        public string WriteFile(string relativeName, string contents)
        {
            string path = Path.Combine(Root, relativeName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, contents);
            return path;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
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

    private static List<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var results = new List<T>();
        CollectVisualChildren(root, results);
        return results;
    }

    private static void CollectVisualChildren<T>(DependencyObject root, List<T> results) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                results.Add(typed);
            }

            CollectVisualChildren(child, results);
        }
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

    private static CheckBox? FindCheckBoxByAutomationName(DependencyObject root, string name)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is CheckBox cb && string.Equals(AutomationProperties.GetName(cb), name, StringComparison.Ordinal))
            {
                return cb;
            }

            CheckBox? nested = FindCheckBoxByAutomationName(child, name);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
