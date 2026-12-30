using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class ZonosSettingsViewStaTests
{
    private const string SnapshotDirEnvVar = "BACKSEAT_ZONOS_SNAPSHOT_DIR";

    private static readonly string[] ForbiddenPlaybackTerms =
    [
        "Sidecar needed",
        "Build engine",
        "powershell",
        "build-zonos3-server.ps1",
    ];

    [Fact]
    public void SettingsView_renders_zonos_sidecar_missing_and_active_gpu_states_in_both_themes_without_binding_errors()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                try
                {
                    foreach (string themeKey in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                    {
                        ThemePaletteService.ApplyTheme(themeKey);

                        var zonosManager = new FakeZonosModelManager
                        {
                            AreWeightsInstalled = true,
                            IsServerBinaryInstalled = false,
                            Status = new TtsEngineDownloadStatus(
                                TtsEngineDownloadState.Ready,
                                true,
                                FakeZonosModelManager.TotalCoreBytes,
                                FakeZonosModelManager.TotalCoreBytes,
                                1.0,
                                ["savannah"]),
                        };
                        ConfigView initialView = SettingsHarness.CreateConfig();
                        initialView.Tts.Engine = TtsEngineCatalog.Zonos;
                        var config = new PocketTtsFakeConfigService(initialView);
                        config.Config.Tts.Engine = TtsEngineCatalog.Zonos;
                        var devices = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
                        using ToastService toasts = SettingsHarness.CreateToasts();
                        using var vm = new SettingsViewModel(
                            new ImmediateUiDispatcher(),
                            toasts,
                            config,
                            devices,
                            voicePreview: new FakeVoicePreviewService(),
                            voiceCatalog: new FakeVoiceCatalog(),
                            autoSaveDebounceDelay: TimeSpan.Zero,
                            zonosModelManager: zonosManager,
                            copyToClipboard: _ => { });
                        vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                        vm.OpenSection(SettingsSection.VoiceAndAudio);

                        var view = new SettingsView { DataContext = vm };
                        var window = new Window
                        {
                            Content = view,
                            Width = 1280,
                            Height = 820,
                            WindowStyle = WindowStyle.None,
                            ShowActivated = false,
                            ShowInTaskbar = false,
                            Background = Application.Current.TryFindResource("BgCanvasBrush") as Brush,
                        };
                        TestWindowPlacement.PositionOnSecondaryMonitor(window);
                        window.Show();
                        try
                        {
                            var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                            var optionsCard = Assert.IsType<StackPanel>(view.FindName("ZonosOptionsCard"));
                            var ttsDeviceRow = Assert.IsType<Backseat.App.Controls.Settings.SettingRowControl>(view.FindName("TtsDeviceRow"));
                            Assert.Null(view.FindName("AdvancedExpander"));
                            Assert.Null(view.FindName("ZonosBuildHintStrip"));
                            var rowsControl = Assert.IsType<ItemsControl>(view.FindName("VoiceEngineRowsItemsControl"));
                            FrameworkElement zonosRowEl = FindEngineRowContainer(rowsControl, TtsEngineCatalog.Zonos);
                            var zonosRowBorder = FindNamedChild<Border>(zonosRowEl, "EngineRowBorder");
                            var setupToggle = FindNamedChild<Button>(zonosRowEl, "EngineSetupStepsToggleButton");
                            var setupPanel = FindNamedChild<Border>(zonosRowEl, "EngineSetupStepsPanel");
                            var setupCommandText = FindNamedChild<TextBlock>(zonosRowEl, "EngineSetupCommandTextBlock");
                            var sidecarText = FindNamedChild<TextBlock>(zonosRowEl, "EngineSidecarMissingText");

                            foreach ((int width, int height) in new[] { (1280, 820), (760, 800) })
                            {
                                window.Width = width;
                                window.Height = height;
                                view.UpdateLayout();
                                FlushDispatcher(view);
                                scroll.ScrollToVerticalOffset(width < 800 ? 310 : 250);
                                FlushDispatcher(view);
                                view.UpdateLayout();

                                Assert.Equal(4, rowsControl.Items.Count);
                                Assert.Equal(Visibility.Visible, optionsCard.Visibility);
                                Assert.Equal(Visibility.Collapsed, ttsDeviceRow.Visibility);
                                Assert.Equal("Extra setup required", sidecarText.Text);
                                Assert.Equal(Visibility.Visible, sidecarText.Visibility);
                                Assert.Equal("Setup steps", setupToggle.Content);
                                Assert.Equal(Visibility.Visible, setupToggle.Visibility);
                                Assert.Equal(Visibility.Collapsed, setupPanel.Visibility);
                                AssertNoHorizontalOverflow(view, width);
                                AssertNoChildClipping(zonosRowBorder, $"zonos-sidecar-missing-{themeKey}-{width}x{height}");
                                MaybeSaveWindowPng(window, $"zonos-sidecar-missing-{themeKey}-{width}x{height}.png");
                            }

                            // On-demand setup steps open and close cleanly at both widths.
                            foreach ((int width, int height) in new[] { (1280, 820), (760, 800) })
                            {
                                window.Width = width;
                                window.Height = height;
                                view.UpdateLayout();
                                FlushDispatcher(view);
                                scroll.ScrollToVerticalOffset(width < 800 ? 310 : 250);
                                FlushDispatcher(view);
                                view.UpdateLayout();

                                Assert.True(setupToggle.IsEnabled);
                                Assert.Same(vm.GetTtsEngineRow(TtsEngineCatalog.Zonos).ToggleSetupStepsCommand, setupToggle.Command);
                                ClickButton(setupToggle);
                                FlushDispatcher(view);
                                view.UpdateLayout();

                                Assert.True(vm.GetTtsEngineRow(TtsEngineCatalog.Zonos).IsSetupStepsExpanded);
                                Assert.Equal("Hide setup steps", setupToggle.Content);
                                Assert.Equal(Visibility.Visible, setupPanel.Visibility);
                                Assert.True(setupPanel.IsVisible);
                                Assert.Equal(Visibility.Visible, setupCommandText.Visibility);
                                Assert.Equal(TtsEngineCatalog.ZonosBuildCommand, setupCommandText.Text);
                                AssertNoHorizontalOverflow(view, width);
                                AssertNoChildClipping(zonosRowBorder, $"zonos-setup-open-{themeKey}-{width}x{height}");
                                AssertButtonContentUnclipped(setupToggle, $"zonos-setup-toggle-{themeKey}-{width}x{height}");
                                MaybeSaveWindowPng(window, $"zonos-setup-steps-open-{themeKey}-{width}x{height}.png");

                                ClickButton(setupToggle);
                                FlushDispatcher(view);
                                view.UpdateLayout();

                                Assert.False(vm.GetTtsEngineRow(TtsEngineCatalog.Zonos).IsSetupStepsExpanded);
                                Assert.Equal("Setup steps", setupToggle.Content);
                                Assert.Equal(Visibility.Collapsed, setupPanel.Visibility);
                                AssertNoHorizontalOverflow(view, width);
                            }

                            // Ready + active with GPU enabled
                            zonosManager.IsServerBinaryInstalled = true;
                            vm.RefreshZonosModelStatus();
                            vm.ZonosUseGpu = true;
                            PumpUntilCompleted(view, vm.FlushPendingSaveAsync());
                            Assert.True(vm.GetTtsEngineRow(TtsEngineCatalog.Zonos).ShowInUseBadge);
                            Assert.True(vm.ZonosUseGpu);
                            Assert.Equal(27, vm.VoiceOptions.Count);

                            foreach ((int width, int height) in new[] { (1280, 820), (760, 800) })
                            {
                                window.Width = width;
                                window.Height = height;
                                view.UpdateLayout();
                                FlushDispatcher(view);
                                scroll.ScrollToVerticalOffset(width < 800 ? 310 : 250);
                                FlushDispatcher(view);

                                Assert.Equal(Visibility.Collapsed, setupPanel.Visibility);
                                Assert.Equal(Visibility.Collapsed, setupToggle.Visibility);
                                Assert.Equal(Visibility.Collapsed, sidecarText.Visibility);
                                Assert.Equal(Visibility.Visible, optionsCard.Visibility);
                                Assert.Equal(Visibility.Collapsed, ttsDeviceRow.Visibility);
                                AssertNoHorizontalOverflow(view, width);
                                MaybeSaveWindowPng(window, $"zonos-ready-cuda-{themeKey}-{width}x{height}.png");
                            }

                            // Switch to Kokoro-82M while ZONOS weights remain installed: ZONOS card hides, Kokoro device shows
                            vm.TtsEngine = TtsEngineCatalog.Kokoro;
                            PumpUntilCompleted(view, vm.FlushPendingSaveAsync());
                            foreach ((int width, int height) in new[] { (1280, 820), (760, 800) })
                            {
                                window.Width = width;
                                window.Height = height;
                                view.UpdateLayout();
                                FlushDispatcher(view);
                                scroll.ScrollToTop();
                                FlushDispatcher(view);

                                Assert.Equal(Visibility.Collapsed, optionsCard.Visibility);
                                Assert.Equal(Visibility.Visible, ttsDeviceRow.Visibility);
                                AssertNoHorizontalOverflow(view, width);
                                MaybeSaveWindowPng(window, $"voice-kokoro-top-{themeKey}-{width}x{height}.png");

                                scroll.ScrollToBottom();
                                FlushDispatcher(view);
                                AssertNoHorizontalOverflow(view, width);
                                MaybeSaveWindowPng(window, $"voice-kokoro-tts-{themeKey}-{width}x{height}.png");
                            }

                            // Path of Exile 2 section showing F10 item-guard toggle
                            vm.OpenSection(SettingsSection.GamesAndProfiles);
                            var requireF10Row = Assert.IsType<Backseat.App.Controls.Settings.SettingRowControl>(
                                view.FindName("RequirePoe2ItemOnF10Row"));
                            foreach ((int width, int height) in new[] { (1280, 820), (760, 800) })
                            {
                                window.Width = width;
                                window.Height = height;
                                view.UpdateLayout();
                                FlushDispatcher(view);
                                requireF10Row.BringIntoView();
                                FlushDispatcher(view);

                                Assert.Equal(Visibility.Visible, requireF10Row.Visibility);
                                AssertNoHorizontalOverflow(view, width);
                                MaybeSaveWindowPng(window, $"poe2-f10-guard-{themeKey}-{width}x{height}.png");
                            }
                        }
                        finally
                        {
                            window.Close();
                        }
                    }
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(ThemeCatalog.DefaultTheme);
                }
            });
        });
    }

    [Fact]
    public void SettingsView_kokoro_active_with_zonos_weights_missing_sidecar_hides_technical_setup_from_playback_until_requested()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                try
                {
                    foreach (string themeKey in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                    {
                        ThemePaletteService.ApplyTheme(themeKey);

                        var zonosManager = new FakeZonosModelManager
                        {
                            AreWeightsInstalled = true,
                            IsServerBinaryInstalled = false,
                            Status = new TtsEngineDownloadStatus(
                                TtsEngineDownloadState.Ready,
                                true,
                                FakeZonosModelManager.TotalCoreBytes,
                                FakeZonosModelManager.TotalCoreBytes,
                                1.0,
                                ["savannah"]),
                        };
                        ConfigView initialView = SettingsHarness.CreateConfig();
                        initialView.Tts.Engine = TtsEngineCatalog.Kokoro;
                        var config = new PocketTtsFakeConfigService(initialView);
                        config.Config.Tts.Engine = TtsEngineCatalog.Kokoro;
                        var devices = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
                        using ToastService toasts = SettingsHarness.CreateToasts();
                        using var vm = new SettingsViewModel(
                            new ImmediateUiDispatcher(),
                            toasts,
                            config,
                            devices,
                            voicePreview: new FakeVoicePreviewService(),
                            voiceCatalog: new FakeVoiceCatalog(),
                            autoSaveDebounceDelay: TimeSpan.Zero,
                            zonosModelManager: zonosManager,
                            copyToClipboard: _ => { });
                        vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                        vm.OpenSection(SettingsSection.VoiceAndAudio);

                        var view = new SettingsView { DataContext = vm };
                        var window = new Window
                        {
                            Content = view,
                            Width = 1280,
                            Height = 820,
                            WindowStyle = WindowStyle.None,
                            ShowActivated = false,
                            ShowInTaskbar = false,
                            Background = Application.Current.TryFindResource("BgCanvasBrush") as Brush,
                        };
                        TestWindowPlacement.PositionOnSecondaryMonitor(window);
                        window.Show();
                        try
                        {
                            var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                            var rowsControl = Assert.IsType<ItemsControl>(view.FindName("VoiceEngineRowsItemsControl"));
                            var optionsCard = Assert.IsType<StackPanel>(view.FindName("ZonosOptionsCard"));
                            var ttsVoiceRow = Assert.IsType<Grid>(view.FindName("TtsVoiceRow"));
                            var testVoiceButton = Assert.IsType<Button>(view.FindName("TestVoiceButton"));
                            var volumeSlider = Assert.IsType<Slider>(view.FindName("TtsVolumeSlider"));
                            Assert.Null(view.FindName("AdvancedExpander"));
                            Assert.Null(view.FindName("ZonosBuildHintStrip"));

                            FrameworkElement zonosRowEl = FindEngineRowContainer(rowsControl, TtsEngineCatalog.Zonos);
                            var zonosRowBorder = FindNamedChild<Border>(zonosRowEl, "EngineRowBorder");
                            var setupToggle = FindNamedChild<Button>(zonosRowEl, "EngineSetupStepsToggleButton");
                            var setupPanel = FindNamedChild<Border>(zonosRowEl, "EngineSetupStepsPanel");
                            var setupCommandText = FindNamedChild<TextBlock>(zonosRowEl, "EngineSetupCommandTextBlock");
                            var sidecarText = FindNamedChild<TextBlock>(zonosRowEl, "EngineSidecarMissingText");

                            foreach ((int width, int height) in new[] { (1280, 820), (760, 800) })
                            {
                                window.Width = width;
                                window.Height = height;
                                view.UpdateLayout();
                                FlushDispatcher(view);
                                scroll.ScrollToVerticalOffset(width < 800 ? 310 : 250);
                                FlushDispatcher(view);
                                view.UpdateLayout();

                                Assert.True(vm.IsKokoroTtsSelected);
                                Assert.False(vm.IsZonosSelected);
                                Assert.False(vm.ShowZonosOptionsCard);
                                Assert.Equal(Visibility.Collapsed, optionsCard.Visibility);
                                Assert.Equal(Visibility.Visible, ttsVoiceRow.Visibility);
                                Assert.Equal("Test voice", testVoiceButton.Content);
                                Assert.Equal(Visibility.Visible, testVoiceButton.Visibility);
                                Assert.Equal(Visibility.Visible, volumeSlider.Visibility);
                                Assert.Equal(0, volumeSlider.Minimum, 9);
                                Assert.Equal(200, volumeSlider.Maximum, 9);

                                TtsEngineRowViewModel zonosRow = vm.GetTtsEngineRow(TtsEngineCatalog.Zonos);
                                Assert.True(zonosRow.IsSidecarMissing);
                                Assert.Equal("Extra setup required", sidecarText.Text);
                                Assert.Equal(Visibility.Visible, sidecarText.Visibility);
                                Assert.Equal("Setup steps", setupToggle.Content);
                                Assert.Equal(Visibility.Visible, setupToggle.Visibility);
                                Assert.Equal(Visibility.Collapsed, setupPanel.Visibility);
                                Assert.False(setupPanel.IsVisible);

                                AssertNoForbiddenVisibleCopy(view, $"kokoro-collapsed-{themeKey}-{width}x{height}");
                                AssertNoHorizontalOverflow(view, width);
                                AssertNoChildClipping(zonosRowBorder, $"kokoro-extra-setup-{themeKey}-{width}x{height}");
                                AssertButtonContentUnclipped(setupToggle, $"kokoro-setup-toggle-{themeKey}-{width}x{height}");
                                AssertNoOverlapBetween(sidecarText, setupPanel, $"kokoro-collapsed-stack-{themeKey}-{width}x{height}");
                                MaybeSaveWindowPng(window, $"kokoro-zonos-extra-setup-collapsed-{themeKey}-{width}x{height}.png");

                                // Clicking the on-demand toggle reveals the technical steps cleanly.
                                Assert.True(setupToggle.IsEnabled);
                                Assert.Same(zonosRow.ToggleSetupStepsCommand, setupToggle.Command);
                                ClickButton(setupToggle);
                                FlushDispatcher(view);
                                view.UpdateLayout();

                                Assert.True(zonosRow.IsSetupStepsExpanded);
                                Assert.Equal("Hide setup steps", setupToggle.Content);
                                Assert.Equal(Visibility.Visible, setupPanel.Visibility);
                                Assert.True(setupPanel.IsVisible);
                                Assert.Equal(TtsEngineCatalog.ZonosBuildCommand, setupCommandText.Text);
                                Assert.Equal(Visibility.Visible, setupCommandText.Visibility);
                                AssertNoHorizontalOverflow(view, width);
                                AssertNoChildClipping(zonosRowBorder, $"kokoro-setup-open-{themeKey}-{width}x{height}");
                                AssertButtonContentUnclipped(setupToggle, $"kokoro-setup-toggle-open-{themeKey}-{width}x{height}");
                                AssertNoOverlapBetween(sidecarText, setupPanel, $"kokoro-open-stack-{themeKey}-{width}x{height}");
                                MaybeSaveWindowPng(window, $"kokoro-zonos-setup-steps-expanded-{themeKey}-{width}x{height}.png");

                                // Clicking again collapses the technical steps cleanly.
                                ClickButton(setupToggle);
                                FlushDispatcher(view);
                                view.UpdateLayout();

                                Assert.False(zonosRow.IsSetupStepsExpanded);
                                Assert.Equal("Setup steps", setupToggle.Content);
                                Assert.Equal(Visibility.Collapsed, setupPanel.Visibility);
                                Assert.False(setupPanel.IsVisible);
                                AssertNoForbiddenVisibleCopy(view, $"kokoro-collapsed-again-{themeKey}-{width}x{height}");
                                AssertNoHorizontalOverflow(view, width);
                            }

                            // Playback controls at the top of the normal Voice replies section also stay clean.
                            scroll.ScrollToTop();
                            FlushDispatcher(view);
                            view.UpdateLayout();
                            AssertNoForbiddenVisibleCopy(view, $"kokoro-top-{themeKey}");
                            AssertNoHorizontalOverflow(view, 760);
                        }
                        finally
                        {
                            window.Close();
                        }
                    }
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(ThemeCatalog.DefaultTheme);
                }
            });
        });
    }

    private static void AssertNoForbiddenVisibleCopy(DependencyObject root, string context)
    {
        foreach (TextBlock textBlock in FindVisualChildren<TextBlock>(root))
        {
            if (!IsEffectivelyVisible(textBlock))
            {
                continue;
            }

            AssertNoForbiddenTerm(textBlock.Text ?? string.Empty, $"{context} TextBlock '{textBlock.Name}'");
        }

        foreach (Button button in FindVisualChildren<Button>(root))
        {
            if (!IsEffectivelyVisible(button) || button.Content is not string content)
            {
                continue;
            }

            AssertNoForbiddenTerm(content, $"{context} Button '{button.Name}'");
        }
    }

    private static void ClickButton(Button button)
    {
        Assert.True(button.IsEnabled, $"Button '{button.Name}' is disabled.");
        var peer = new ButtonAutomationPeer(button);
        var invoke = Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke));
        invoke.Invoke();
    }

    private static void AssertNoForbiddenTerm(string text, string context)
    {
        foreach (string term in ForbiddenPlaybackTerms)
        {
            Assert.False(
                text.Contains(term, StringComparison.OrdinalIgnoreCase),
                $"{context} exposed forbidden copy '{term}': {text}");
        }
    }

    private static void AssertNoChildClipping(FrameworkElement container, string context)
    {
        var violations = new List<string>();
        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(container))
        {
            if (ReferenceEquals(element, container)
                || !IsEffectivelyVisible(element)
                || element.ActualWidth <= 0
                || element.ActualHeight <= 0)
            {
                continue;
            }

            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(container)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            if (bounds.Left < -0.5
                || bounds.Top < -0.5
                || bounds.Right > container.ActualWidth + 0.5
                || bounds.Bottom > container.ActualHeight + 0.5)
            {
                violations.Add(
                    $"{element.GetType().Name} '{element.Name}' bounds=({bounds.Left:0.##},{bounds.Top:0.##}..{bounds.Right:0.##},{bounds.Bottom:0.##}) container=({container.ActualWidth:0.##}x{container.ActualHeight:0.##})");
            }
        }

        Assert.True(
            violations.Count == 0,
            $"{context}: child clipping detected:\n" + string.Join("\n", violations.Take(12)));
    }

    private static void AssertButtonContentUnclipped(Button button, string context)
    {
        if (!IsEffectivelyVisible(button) || button.ActualWidth <= 0 || button.ActualHeight <= 0)
        {
            return;
        }

        foreach (TextBlock textBlock in FindVisualChildren<TextBlock>(button))
        {
            if (!IsEffectivelyVisible(textBlock) || textBlock.ActualWidth <= 0 || textBlock.ActualHeight <= 0)
            {
                continue;
            }

            Rect bounds = textBlock.TransformToAncestor(button)
                .TransformBounds(new Rect(0, 0, textBlock.ActualWidth, textBlock.ActualHeight));
            Assert.True(
                bounds.Left >= -0.5 && bounds.Right <= button.ActualWidth + 0.5,
                $"{context}: button text clipped ({bounds.Left:0.##}..{bounds.Right:0.##}) in {button.ActualWidth:0.##}px.");
        }
    }

    private static void AssertNoOverlapBetween(FrameworkElement upper, FrameworkElement lower, string context)
    {
        if (!IsEffectivelyVisible(upper) || !IsEffectivelyVisible(lower))
        {
            return;
        }

        FrameworkElement root = FindCommonAncestor(upper, lower);
        Rect upperBounds = upper.TransformToAncestor(root)
            .TransformBounds(new Rect(0, 0, upper.ActualWidth, upper.ActualHeight));
        Rect lowerBounds = lower.TransformToAncestor(root)
            .TransformBounds(new Rect(0, 0, lower.ActualWidth, lower.ActualHeight));
        Assert.True(
            upperBounds.Bottom <= lowerBounds.Top + 0.5,
            $"{context}: {upper.Name} overlapped {lower.Name} ({upperBounds.Bottom:0.##} > {lowerBounds.Top:0.##}).");
    }

    private static FrameworkElement FindCommonAncestor(DependencyObject first, DependencyObject second)
    {
        var ancestors = new HashSet<DependencyObject>();
        for (DependencyObject? current = first; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            ancestors.Add(current);
        }

        for (DependencyObject? current = second; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ancestors.Contains(current) && current is FrameworkElement element)
            {
                return element;
            }
        }

        throw new InvalidOperationException("No common visual ancestor found.");
    }

    private static FrameworkElement FindEngineRowContainer(ItemsControl rowsControl, string engineKey)
    {
        for (int index = 0; index < rowsControl.Items.Count; index++)
        {
            if (rowsControl.Items[index] is TtsEngineRowViewModel row
                && string.Equals(row.EngineKey, engineKey, StringComparison.Ordinal))
            {
                return Assert.IsAssignableFrom<FrameworkElement>(
                    rowsControl.ItemContainerGenerator.ContainerFromIndex(index));
            }
        }

        throw new InvalidOperationException($"Engine row container not found for '{engineKey}'.");
    }

    private static T FindNamedChild<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        return FindVisualChildren<T>(root)
            .First(element => string.Equals(element.Name, name, StringComparison.Ordinal));
    }

    private static bool IsEffectivelyVisible(FrameworkElement element) =>
        element.IsVisible
        && element.Visibility == Visibility.Visible
        && element.ActualWidth > 0
        && element.ActualHeight > 0;

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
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

    private static void AssertNoHorizontalOverflow(SettingsView view, int width)
    {
        var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
        Assert.True(
            scroll.ExtentWidth <= scroll.ViewportWidth + 1.5,
            $"Horizontal overflow at width {width}: extent={scroll.ExtentWidth:0.##}, viewport={scroll.ViewportWidth:0.##}");

        if (view.FindName("VoiceAudioSubPage") is not FrameworkElement voiceScope || !voiceScope.IsVisible)
        {
            return;
        }

        foreach (FrameworkElement child in FindVisualChildren<FrameworkElement>(voiceScope))
        {
            if (!IsEffectivelyVisible(child)
                || child is not (TextBlock or Button or ComboBox or Slider or ProgressBar))
            {
                continue;
            }

            Rect bounds = child.TransformToAncestor(voiceScope).TransformBounds(
                new Rect(0, 0, child.ActualWidth, child.ActualHeight));
            Assert.True(
                bounds.Right <= voiceScope.ActualWidth + 1.0,
                $"Width {width}: element {child.GetType().Name} ('{child.Name}') overflowed right edge ({bounds.Right:0.0} > {voiceScope.ActualWidth:0.0}).");
        }
    }

    private static void MaybeSaveWindowPng(Window window, string fileName)
    {
        string? dir = Environment.GetEnvironmentVariable(SnapshotDirEnvVar);
        if (string.IsNullOrWhiteSpace(dir))
        {
            return;
        }

        Directory.CreateDirectory(dir);
        if (window.Content is not FrameworkElement element)
        {
            return;
        }

        int width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        int height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(Path.Combine(dir, fileName));
        encoder.Save(stream);
    }

    private static void FlushDispatcher(DispatcherObject target)
    {
        target.Dispatcher.Invoke(static () => { }, DispatcherPriority.Render);
        target.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void PumpUntilCompleted(DispatcherObject target, Task task)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            FlushDispatcher(target);
            Thread.Sleep(5);
        }

        Assert.True(task.IsCompleted, "Timed out waiting for async task on STA thread.");
        task.GetAwaiter().GetResult();
        FlushDispatcher(target);
    }

    private static void RunWithBindingTrace(Action action)
    {
        var listener = new BindingTraceCapture();
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        SourceLevels previousLevel = PresentationTraceSources.DataBindingSource.Switch.Level;
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        try
        {
            action();
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Switch.Level = previousLevel;
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
        }

        Assert.Empty(listener.Errors);
    }

    private sealed class BindingTraceCapture : TraceListener
    {
        public List<string> Errors { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message)
                && message.Contains("BindingExpression path error", StringComparison.OrdinalIgnoreCase))
            {
                Errors.Add(message);
            }
        }

        public override void WriteLine(string? message) => Write(message);
    }

    private sealed class FakeZonosModelManager : IZonosModelManager
    {
        public const long TotalCoreBytes = 1_115_922_128L;

        public string EngineKey => TtsEngineCatalog.Zonos;

        public bool IsServerBinaryInstalled { get; set; }

        public bool AreWeightsInstalled { get; set; }

        public string ServerExecutablePath => @"C:\temp\zonos3-server.exe";

        public string ModelsDirectory => @"C:\temp\zonos3-mini";

        public TtsEngineDownloadStatus Status { get; set; } = new(
            TtsEngineDownloadState.NotDownloaded,
            false,
            0,
            TotalCoreBytes,
            0.0,
            []);

        public TtsEngineDownloadStatus GetStatus() => Status;

        public Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default) => Task.FromResult(Status);

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default) => Task.FromResult(@"C:\temp\voice.safetensors");

        public void CancelActiveDownload() { }
    }
}
