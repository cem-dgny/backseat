using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class ThemeSwitcherTests
{
    private static readonly Uri TokensUri =
        new("pack://application:,,,/Backseat.App;component/Themes/Tokens.xaml", UriKind.Absolute);

    [Fact]
    public void ApplyTheme_mutates_existing_brushes_in_place_and_roundtrips()
    {
        StaTestApplication.RunOnSta(() =>
        {
            string previousTheme = ThemePaletteService.CurrentThemeKey;
            try
            {
                var tokens = new ResourceDictionary { Source = TokensUri };
                var hostResources = new ResourceDictionary();
                hostResources.MergedDictionaries.Add(tokens);

                // Every theme brush in Tokens.xaml must start unfrozen so in-place Color mutation works.
                IReadOnlyDictionary<string, Color> carbon = ThemePaletteService.GetPaletteColors(ThemeCatalog.CarbonCobalt);
                IReadOnlyDictionary<string, Color> obsidian = ThemePaletteService.GetPaletteColors(ThemeCatalog.ObsidianAzure);
                Assert.Equal(carbon.Count, obsidian.Count);
                Assert.True(carbon.Count >= 40);

                var brushRefs = new Dictionary<string, SolidColorBrush>(StringComparer.Ordinal);
                foreach (string colorKey in carbon.Keys)
                {
                    string brushKey = colorKey + "Brush";
                    SolidColorBrush brush = Assert.IsType<SolidColorBrush>(tokens[brushKey]);
                    Assert.False(brush.IsFrozen, $"Brush '{brushKey}' must not be frozen for live switching.");
                    Assert.Equal(carbon[colorKey], brush.Color);
                    brushRefs[brushKey] = brush;
                }

                // Bind a live Border directly to the brush resource (simulating {StaticResource BgCanvasBrush}).
                var liveBorder = new Border
                {
                    Background = brushRefs["BgCanvasBrush"],
                };
                Assert.Equal(carbon["BgCanvas"], Assert.IsType<SolidColorBrush>(liveBorder.Background).Color);

                // Switch to Obsidian Azure.
                string applied = ThemePaletteService.ApplyTheme(ThemeCatalog.ObsidianAzure, hostResources);
                Assert.Equal(ThemeCatalog.ObsidianAzure, applied);
                Assert.Equal(ThemeCatalog.ObsidianAzure, ThemePaletteService.CurrentThemeKey);

                foreach ((string colorKey, Color expectedColor) in obsidian)
                {
                    Assert.Equal(expectedColor, Assert.IsType<Color>(tokens[colorKey]));
                    SolidColorBrush updatedBrush = Assert.IsType<SolidColorBrush>(tokens[colorKey + "Brush"]);
                    Assert.Same(brushRefs[colorKey + "Brush"], updatedBrush);
                    Assert.Equal(expectedColor, updatedBrush.Color);
                }

                // Live Border sees the updated color immediately without re-binding.
                Assert.Same(brushRefs["BgCanvasBrush"], liveBorder.Background);
                Assert.Equal(obsidian["BgCanvas"], Assert.IsType<SolidColorBrush>(liveBorder.Background).Color);

                // Unrelated root dictionary should not receive duplicated keys.
                Assert.Empty(hostResources.Keys);

                // Round-trip back to Carbon & Cobalt.
                string restored = ThemePaletteService.ApplyTheme(ThemeCatalog.CarbonCobalt, hostResources);
                Assert.Equal(ThemeCatalog.CarbonCobalt, restored);
                Assert.Equal(ThemeCatalog.CarbonCobalt, ThemePaletteService.CurrentThemeKey);

                foreach ((string colorKey, Color expectedColor) in carbon)
                {
                    Assert.Equal(expectedColor, Assert.IsType<Color>(tokens[colorKey]));
                    SolidColorBrush restoredBrush = Assert.IsType<SolidColorBrush>(tokens[colorKey + "Brush"]);
                    Assert.Same(brushRefs[colorKey + "Brush"], restoredBrush);
                    Assert.Equal(expectedColor, restoredBrush.Color);
                }

                Assert.Equal(carbon["BgCanvas"], Assert.IsType<SolidColorBrush>(liveBorder.Background).Color);
            }
            finally
            {
                ThemePaletteService.ApplyTheme(previousTheme);
            }
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("unknown_theme")]
    public void ApplyTheme_unknown_or_blank_falls_back_to_carbon_cobalt(string? rawKey)
    {
        StaTestApplication.RunOnSta(() =>
        {
            string previousTheme = ThemePaletteService.CurrentThemeKey;
            try
            {
                var tokens = new ResourceDictionary { Source = TokensUri };
                var hostResources = new ResourceDictionary();
                hostResources.MergedDictionaries.Add(tokens);

                ThemePaletteService.ApplyTheme(ThemeCatalog.ObsidianAzure, hostResources);
                string applied = ThemePaletteService.ApplyTheme(rawKey, hostResources);
                Assert.Equal(ThemeCatalog.CarbonCobalt, applied);
                Assert.Equal(ThemeCatalog.CarbonCobalt, ThemePaletteService.CurrentThemeKey);

                IReadOnlyDictionary<string, Color> carbon = ThemePaletteService.GetPaletteColors(ThemeCatalog.CarbonCobalt);
                Assert.Equal(carbon["BgCanvas"], Assert.IsType<Color>(tokens["BgCanvas"]));
            }
            finally
            {
                ThemePaletteService.ApplyTheme(previousTheme);
            }
        });
    }

    [Theory]
    [InlineData(ThemeCatalog.CarbonCobalt)]
    [InlineData(ThemeCatalog.ObsidianAzure)]
    public void Both_themes_meet_wcag_aa_contrast_ratios(string themeKey)
    {
        IReadOnlyDictionary<string, Color> palette = ThemePaletteService.GetPaletteColors(themeKey);

        (string Label, string ForegroundKey, string BackgroundKey, double MinimumRatio)[] pairs =
        [
            ("Primary text on canvas", "TextPrimary", "BgCanvas", 12.0),
            ("Primary text on card", "TextPrimary", "BgCard", 12.0),
            ("Primary text on composer", "TextPrimary", "BgComposer", 12.0),
            ("Primary text on user bubble", "TextPrimary", "BgUserBubble", 12.0),
            ("Secondary text on canvas", "TextSecondary", "BgCanvas", 7.0),
            ("Secondary text on card", "TextSecondary", "BgCard", 7.0),
            ("Muted text on canvas", "TextMuted", "BgCanvas", 4.5),
            ("Muted text on card", "TextMuted", "BgCard", 4.5),
            ("Muted text on composer", "TextMuted", "BgComposer", 4.5),
            ("White ink on CTA", "AccentCtaFg", "AccentCta", 4.5),
            ("White ink on CTA hover", "AccentCtaFg", "AccentCtaHover", 4.5),
            ("White ink on CTA pressed", "AccentCtaFg", "AccentCtaPressed", 4.5),
            ("Accent ink on canvas", "AccentInk", "BgCanvas", 4.5),
            ("Accent ink on card", "AccentInk", "BgCard", 4.5),
            ("Accent ink on sidebar", "AccentInk", "BgSidebar", 4.5),
            ("AccentFg on Accent", "AccentFg", "Accent", 4.5),
            ("Ready state on canvas", "StateReady", "BgCanvas", 4.5),
            ("Ready state on card", "StateReady", "BgCard", 4.5),
            ("Listening state on canvas", "StateListening", "BgCanvas", 4.5),
            ("Thinking state on canvas", "StateThinking", "BgCanvas", 4.5),
            ("Speaking state on canvas", "StateSpeaking", "BgCanvas", 4.5),
            ("Starting state on canvas", "StateStarting", "BgCanvas", 4.5),
            ("Error state on canvas", "StateError", "BgCanvas", 4.5),
            ("Error state on error surface", "StateError", "StateErrorBg", 4.5),
            ("Error state on error hover surface", "StateError", "StateErrorHoverBg", 4.5),
            ("Error state on card", "StateError", "BgCard", 4.5),
            ("Keycap ink on sidebar", "KeyFg", "BgSidebar", 4.5),
            ("Rarity normal on card", "RarityNormal", "BgCard", 4.5),
            ("Rarity magic on card", "RarityMagic", "BgCard", 4.5),
            ("Rarity rare on card", "RarityRare", "BgCard", 4.5),
            ("Rarity unique on card", "RarityUnique", "BgCard", 4.5),
        ];

        foreach ((string label, string fgKey, string bgKey, double minimum) in pairs)
        {
            double ratio = ComputeContrastRatio(palette[fgKey], palette[bgKey]);
            Assert.True(
                ratio >= minimum,
                $"[{themeKey}] {label} ({fgKey} on {bgKey}) contrast ratio {ratio:F2}:1 is below {minimum:F1}:1.");
        }
    }

    [Fact]
    public void SettingsViewModel_select_theme_persists_zero_restart_and_reset_restores_carbon_cobalt()
    {
        StaTestApplication.RunOnSta(() =>
        {
            try
            {
                (SettingsViewModel vm, ThemeFakeConfigService configService, ToastService toasts) = CreateLoaded();
                using (vm)
                using (toasts)
                {
                    Assert.Equal(2, vm.ThemeOptions.Count);
                    Assert.Equal(ThemeCatalog.CarbonCobalt, vm.SelectedThemeKey);
                    Assert.True(vm.ThemeOptions.Single(o => o.Key == ThemeCatalog.CarbonCobalt).IsSelected);
                    Assert.False(vm.ThemeOptions.Single(o => o.Key == ThemeCatalog.ObsidianAzure).IsSelected);
                    Assert.False(vm.CanResetSystemAndHealth);

                    // Select Obsidian Azure via the option card command.
                    ThemeOptionViewModel obsidianOption = vm.ThemeOptions.Single(o => o.Key == ThemeCatalog.ObsidianAzure);
                    obsidianOption.SelectCommand.Execute(null);

                    Assert.Equal(ThemeCatalog.ObsidianAzure, vm.SelectedThemeKey);
                    Assert.True(obsidianOption.IsSelected);
                    Assert.False(vm.ThemeOptions.Single(o => o.Key == ThemeCatalog.CarbonCobalt).IsSelected);
                    Assert.Equal(ThemeCatalog.ObsidianAzure, ThemePaletteService.CurrentThemeKey);
                    Assert.Equal(
                        ThemePaletteService.GetPaletteColors(ThemeCatalog.ObsidianAzure)["BgCanvas"],
                        Assert.IsType<Color>(Application.Current!.FindResource("BgCanvas")));

                    Assert.Single(configService.Patches);
                    ConfigPatch patch = configService.Patches[0];
                    Assert.NotNull(patch.Ui);
                    Assert.Equal(ThemeCatalog.ObsidianAzure, patch.Ui!.Theme);
                    Assert.Empty(vm.RestartRequired);
                    Assert.False(vm.HasRestartRequired);
                    Assert.True(vm.CanResetSystemAndHealth);

                    // System & Health Reset to defaults restores carbon_cobalt AND applies it live.
                    vm.ResetSystemAndHealthCommand.Execute(null);

                    Assert.Equal(ThemeCatalog.CarbonCobalt, vm.SelectedThemeKey);
                    Assert.True(vm.ThemeOptions.Single(o => o.Key == ThemeCatalog.CarbonCobalt).IsSelected);
                    Assert.False(obsidianOption.IsSelected);
                    Assert.Equal(ThemeCatalog.CarbonCobalt, ThemePaletteService.CurrentThemeKey);
                    Assert.Equal(
                        ThemePaletteService.GetPaletteColors(ThemeCatalog.CarbonCobalt)["BgCanvas"],
                        Assert.IsType<Color>(Application.Current.FindResource("BgCanvas")));
                    Assert.False(vm.CanResetSystemAndHealth);
                    Assert.Equal(ThemeCatalog.CarbonCobalt, configService.Patches[^1].Ui?.Theme);
                }
            }
            finally
            {
                ThemePaletteService.ApplyTheme(ThemeCatalog.DefaultTheme);
            }
        });
    }

    [Fact]
    public async Task SettingsServiceAdapter_notifies_theme_callback_on_patch()
    {
        var inner = new ThemeFakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
        string? observedTheme = null;
        using var adapter = new SettingsServiceAdapter(
            inner,
            onThemeChanged: theme => observedTheme = theme);

        await adapter.PatchAsync(new ConfigPatch
        {
            Ui = new UiConfigPatch { Theme = ThemeCatalog.ObsidianAzure },
        });

        Assert.Equal(ThemeCatalog.ObsidianAzure, observedTheme);

        // No-op patch with same theme should not fire callback again.
        observedTheme = null;
        await adapter.PatchAsync(new ConfigPatch
        {
            Ui = new UiConfigPatch { MinimizeToTray = true },
        });
        Assert.Null(observedTheme);
    }

    [Fact]
    public void Settings_theme_picker_renders_cleanly_in_both_themes_and_widths()
    {
        StaTestApplication.RunOnSta(() =>
        {
            string? dumpDir = Environment.GetEnvironmentVariable("BACKSEAT_THEME_QA_DIR");
            if (!string.IsNullOrWhiteSpace(dumpDir))
            {
                Directory.CreateDirectory(dumpDir);
            }

            try
            {
                RunWithBindingTrace(() =>
                {
                    (SettingsViewModel vm, _, ToastService toasts) = CreateLoaded();
                    using (vm)
                    using (toasts)
                    {
                        vm.Update(SettingsHarness.CreateSnapshot());
                        vm.OpenSection(SettingsSection.SystemAndHealth);
                        var view = new SettingsView { DataContext = vm };

                        foreach (string themeKey in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                        {
                            vm.SelectedThemeKey = themeKey;
                            foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                            {
                                byte[] png = VisualFixture.RenderPng(view, width, height);
                                Assert.NotEmpty(png);

                                // Verify the live rendered SettingsView background actually reflects the active theme.
                                Color expectedCanvas = ThemePaletteService.GetPaletteColors(themeKey)["BgCanvas"];
                                Assert.Equal(expectedCanvas, Assert.IsType<SolidColorBrush>(view.Background).Color);
                                Assert.False(Assert.IsType<SolidColorBrush>(view.Background).IsFrozen);

                                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                                Assert.True(
                                    scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                                    $"{themeKey} at {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");

                                var picker = FindVisualChildren<ItemsControl>(view)
                                    .Single(ic => string.Equals(AutomationProperties.GetName(ic), "Theme picker", StringComparison.Ordinal));
                                Assert.Equal(2, picker.Items.Count);
                                Assert.Equal(Visibility.Visible, picker.Visibility);
                                Assert.True(picker.ActualWidth > 0 && picker.ActualHeight > 0);

                                Rect pickerBounds = picker.TransformToAncestor(view)
                                    .TransformBounds(new Rect(0, 0, picker.ActualWidth, picker.ActualHeight));
                                Assert.True(
                                    pickerBounds.Left >= -0.5 && pickerBounds.Right <= width + 0.5,
                                    $"{themeKey} at {width}: theme picker clipped horizontally ({pickerBounds.Left}..{pickerBounds.Right}).");

                                if (!string.IsNullOrWhiteSpace(dumpDir))
                                {
                                    string fileName = $"settings-{themeKey}-{width}x{height}.png";
                                    File.WriteAllBytes(Path.Combine(dumpDir, fileName), png);
                                }
                            }
                        }
                    }
                });
            }
            finally
            {
                ThemePaletteService.ApplyTheme(ThemeCatalog.DefaultTheme);
            }
        });
    }

    private static (SettingsViewModel ViewModel, ThemeFakeConfigService Config, ToastService Toasts) CreateLoaded()
    {
        var configService = new ThemeFakeConfigService(ConfigDefaultsCatalog.CreateDefaultView());
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        var toasts = SettingsHarness.CreateToasts();
        var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            autoSaveDebounceDelay: TimeSpan.Zero);
        vm.EnsureLoadedAsync().GetAwaiter().GetResult();
        return (vm, configService, toasts);
    }

    private static void RunWithBindingTrace(Action action)
    {
        var listener = new BindingTraceListener();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        try
        {
            action();
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
        }

        Assert.Empty(listener.Messages);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (T descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static double ComputeContrastRatio(Color foreground, Color background)
    {
        double l1 = RelativeLuminance(foreground);
        double l2 = RelativeLuminance(background);
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(Color color)
    {
        static double Linearize(byte channel)
        {
            double srgb = channel / 255.0;
            return srgb <= 0.03928
                ? srgb / 12.92
                : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linearize(color.R))
            + (0.7152 * Linearize(color.G))
            + (0.0722 * Linearize(color.B));
    }

    private sealed class ThemeFakeConfigService : IConfigService
    {
        public ThemeFakeConfigService(ConfigView view)
        {
            View = view;
            Config = new AppConfig();
        }

        public AppConfig Config { get; }

        public ConfigView View { get; }

        public List<ConfigPatch> Patches { get; } = [];

        public ConfigView GetView() => View;

        public Task<ConfigPatchResult> PatchAsync(ConfigPatch patch)
        {
            Patches.Add(patch);
            if (patch.Ui is { } ui)
            {
                if (ui.Theme is not null)
                {
                    string normalized = ThemeCatalog.NormalizeTheme(ui.Theme);
                    View.Ui.Theme = normalized;
                    Config.Ui.Theme = normalized;
                }

                if (ui.MinimizeToTray is bool min)
                {
                    View.Ui.MinimizeToTray = min;
                    Config.Ui.MinimizeToTray = min;
                }

                if (ui.CloseToTray is bool close)
                {
                    View.Ui.CloseToTray = close;
                    Config.Ui.CloseToTray = close;
                }

                if (ui.SpeakTypedReplies is bool speak)
                {
                    View.Ui.SpeakTypedReplies = speak;
                    Config.Ui.SpeakTypedReplies = speak;
                }
            }

            return Task.FromResult(new ConfigPatchResult
            {
                Config = View,
                RestartRequired = [],
            });
        }
    }

    private sealed class BindingTraceListener : TraceListener
    {
        private readonly StringBuilder _buffer = new();

        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                _buffer.Append(message);
            }
        }

        public override void WriteLine(string? message)
        {
            Write(message);
            string line = _buffer.ToString();
            _buffer.Clear();
            if (!string.IsNullOrWhiteSpace(line))
            {
                Messages.Add(line);
            }
        }

        public override void Fail(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }
    }
}
