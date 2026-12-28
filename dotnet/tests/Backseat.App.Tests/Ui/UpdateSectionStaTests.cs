using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Updates;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class UpdateSectionStaTests
{
    private static readonly DateTimeOffset BaseNow = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(ThemeCatalog.CarbonCobalt)]
    [InlineData(ThemeCatalog.ObsidianAzure)]
    public void UpdateSectionControl_renders_all_states_with_zero_binding_errors_in_both_themes(string themeKey)
    {
        StaTestApplication.RunOnSta(() =>
        {
            string previousTheme = ThemePaletteService.CurrentThemeKey;
            RunWithBindingTrace(() =>
            {
                try
                {
                    ThemePaletteService.ApplyTheme(themeKey);

                    // 1. UpToDate
                    var upToDateService = new FakeAppUpdateService
                    {
                        InstallMode = UpdateInstallMode.InnoSetupPerUser,
                        CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                            IsUpdateAvailable: false,
                            CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                            InstallMode: UpdateInstallMode.InnoSetupPerUser,
                            LatestRelease: UpdateViewModelTests.CreateRelease("0.1.0-alpha.1", withInstaller: true),
                            FromCache: false,
                            CheckedAtUtc: BaseNow)),
                    };
                    using var upToDateVm = new UpdateViewModel(upToDateService, new ImmediateUiDispatcher());
                    upToDateVm.CheckForUpdatesAsync().GetAwaiter().GetResult();
                    var upToDateControl = new UpdateSectionControl { DataContext = upToDateVm };
                    Assert.NotEmpty(VisualFixture.RenderPng(upToDateControl, 732, 340));
                    Assert.Equal(Visibility.Visible, FindByAutomationId<Border>(upToDateControl, "UpdatesUpToDateBanner").Visibility);
                    Assert.Equal(Visibility.Collapsed, FindByAutomationId<Border>(upToDateControl, "UpdatesAvailableCard").Visibility);

                    // 2. UpdateAvailable (Installer)
                    var installerService = new FakeAppUpdateService
                    {
                        InstallMode = UpdateInstallMode.InnoSetupPerUser,
                        CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                            IsUpdateAvailable: true,
                            CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                            InstallMode: UpdateInstallMode.InnoSetupPerUser,
                            LatestRelease: UpdateViewModelTests.CreateRelease(
                                "0.1.0-alpha.2",
                                withInstaller: true,
                                body: "- Added verified in-app updater\n- Improved dark theme contrast\n- Fixed hotkey edge case"),
                            FromCache: false,
                            CheckedAtUtc: BaseNow)),
                    };
                    using var installerVm = new UpdateViewModel(installerService, new ImmediateUiDispatcher());
                    installerVm.CheckForUpdatesAsync().GetAwaiter().GetResult();
                    var installerControl = new UpdateSectionControl { DataContext = installerVm };
                    Assert.NotEmpty(VisualFixture.RenderPng(installerControl, 732, 460));
                    Assert.Equal(Visibility.Visible, FindByAutomationId<Border>(installerControl, "UpdatesAvailableCard").Visibility);
                    Assert.Equal(Visibility.Visible, FindByAutomationId<Button>(installerControl, "UpdatesDownloadInstallButton").Visibility);
                    Assert.Equal(Visibility.Visible, FindByAutomationId<Button>(installerControl, "UpdatesReleasePageButton").Visibility);
                    Assert.Equal(Visibility.Collapsed, FindByAutomationId<Button>(installerControl, "UpdatesPortableOpenReleaseButton").Visibility);

                    // 3. UpdateAvailable (Portable / Dev)
                    var portableService = new FakeAppUpdateService
                    {
                        InstallMode = UpdateInstallMode.PortableOrDev,
                        CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                            IsUpdateAvailable: true,
                            CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                            InstallMode: UpdateInstallMode.PortableOrDev,
                            LatestRelease: UpdateViewModelTests.CreateRelease("0.1.0-alpha.2", withInstaller: true),
                            FromCache: false,
                            CheckedAtUtc: BaseNow)),
                    };
                    using var portableVm = new UpdateViewModel(portableService, new ImmediateUiDispatcher());
                    portableVm.CheckForUpdatesAsync().GetAwaiter().GetResult();
                    var portableControl = new UpdateSectionControl { DataContext = portableVm };
                    Assert.NotEmpty(VisualFixture.RenderPng(portableControl, 732, 460));
                    Assert.Equal(Visibility.Visible, FindByAutomationId<TextBlock>(portableControl, "UpdatesPortableHintText").Visibility);
                    Assert.Equal(Visibility.Visible, FindByAutomationId<Button>(portableControl, "UpdatesPortableOpenReleaseButton").Visibility);
                    Assert.Equal(Visibility.Collapsed, FindByAutomationId<Button>(portableControl, "UpdatesDownloadInstallButton").Visibility);

                    // 4. Downloading
                    var wpfDispatcher = new WpfUiDispatcher(StaTestApplication.Dispatcher);
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var downloadingService = new FakeAppUpdateService
                    {
                        InstallMode = UpdateInstallMode.InnoSetupPerUser,
                        CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                            IsUpdateAvailable: true,
                            CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                            InstallMode: UpdateInstallMode.InnoSetupPerUser,
                            LatestRelease: UpdateViewModelTests.CreateRelease(
                                "0.1.0-alpha.2",
                                withInstaller: true,
                                body: "- Added verified in-app updater\n- Improved dark theme contrast"),
                            FromCache: false,
                            CheckedAtUtc: BaseNow)),
                        DownloadHandler = async (_, progress, ct) =>
                        {
                            long total = 391L * 1024 * 1024;
                            long current = 266L * 1024 * 1024;
                            progress?.Report(new UpdateDownloadProgress(current, total, (double)current / total));
                            started.TrySetResult();
                            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                            throw new InvalidOperationException("unreachable");
                        },
                    };
                    using var downloadingVm = new UpdateViewModel(downloadingService, wpfDispatcher);
                    WaitForCompleted(downloadingVm.CheckForUpdatesAsync());
                    Task dlTask = downloadingVm.DownloadAndInstallAsync();
                    WaitForCompleted(started.Task);
                    StaTestApplication.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    var downloadingControl = new UpdateSectionControl { DataContext = downloadingVm };
                    Assert.NotEmpty(VisualFixture.RenderPng(downloadingControl, 732, 460));
                    Assert.Equal(Visibility.Visible, FindByAutomationId<StackPanel>(downloadingControl, "UpdatesProgressArea").Visibility);
                    Assert.Equal(Visibility.Visible, FindByAutomationId<Button>(downloadingControl, "UpdatesCancelDownloadButton").Visibility);
                    Assert.Equal("266 / 391 MB (68%)", FindByAutomationId<TextBlock>(downloadingControl, "UpdatesProgressText").Text);
                    downloadingVm.CancelDownloadCommand.Execute(null);
                    WaitForCompleted(dlTask);
                    StaTestApplication.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);

                    // 5. Error
                    var errorService = new FakeAppUpdateService
                    {
                        InstallMode = UpdateInstallMode.InnoSetupPerUser,
                        CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                            IsUpdateAvailable: false,
                            CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                            InstallMode: UpdateInstallMode.InnoSetupPerUser,
                            LatestRelease: null,
                            FromCache: false,
                            CheckedAtUtc: BaseNow,
                            ErrorMessage: "Could not reach GitHub. Check your internet connection.")),
                    };
                    using var errorVm = new UpdateViewModel(errorService, new ImmediateUiDispatcher());
                    errorVm.CheckForUpdatesAsync().GetAwaiter().GetResult();
                    var errorControl = new UpdateSectionControl { DataContext = errorVm };
                    Assert.NotEmpty(VisualFixture.RenderPng(errorControl, 732, 360));
                    Assert.Equal(Visibility.Visible, FindByAutomationId<FrameworkElement>(errorControl, "UpdatesErrorBanner").Visibility);
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(previousTheme);
                }
            });
        });
    }

    [Fact]
    public void MainWindow_settings_nav_badge_tracks_update_availability_live()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var updateService = new FakeAppUpdateService
                {
                    CurrentVersion = SemVer.Parse("0.1.0-alpha.1"),
                    InstallMode = UpdateInstallMode.InnoSetupPerUser,
                    ShouldRunStartup = true,
                    CheckHandler = (_, _, _) => Task.FromResult(new UpdateCheckResult(
                        IsUpdateAvailable: true,
                        CurrentVersion: SemVer.Parse("0.1.0-alpha.1"),
                        InstallMode: UpdateInstallMode.InnoSetupPerUser,
                        LatestRelease: UpdateViewModelTests.CreateRelease("0.1.0-alpha.2", withInstaller: true),
                        FromCache: false,
                        CheckedAtUtc: BaseNow)),
                };

                var dispatcher = new ImmediateUiDispatcher();
                var toasts = new ToastService(dispatcher);
                var config = new FakeConfigService(ConfigService.ToView(new AppConfig()));
                var bus = new UiEventBus(new UiSnapshot { ActiveProfile = "poe2" });
                var audioDevices = new AppTestAudioDeviceService();
                var clipboard = new AppTestClipboard();
                var profiles = new AppTestProfileDocumentService();
                var guides = new AppTestGuideService();
                var orchestrator = new AppTestOrchestrator();
                var settingsVm = new SettingsViewModel(
                    dispatcher,
                    toasts,
                    config,
                    audioDevices,
                    updateService: updateService);
                var liveVm = new LiveViewModel(dispatcher, toasts, orchestrator, null, clipboard);
                var characterVm = new CharacterViewModel(dispatcher, toasts, orchestrator, null, clipboard, bus);
                var guidesVm = new GuidesViewModel(dispatcher, toasts, profiles, guides);
                using var shell = new ShellViewModel(
                    dispatcher,
                    toasts,
                    orchestrator,
                    config,
                    profiles,
                    guides,
                    audioDevices,
                    clipboard,
                    null,
                    liveVm,
                    characterVm,
                    guidesVm,
                    settingsVm,
                    bus);

                var window = new MainWindow(shell);
                try
                {
                    window.Width = 1280;
                    window.Height = 800;
                    TestWindowPlacement.PositionOnSecondaryMonitor(window);
                    window.Show();
                    window.UpdateLayout();

                    Ellipse dot = FindNamed<Ellipse>(window, "SettingsUpdateBadgeDot");
                    Assert.False(shell.HasAvailableUpdate);
                    Assert.Equal(Visibility.Collapsed, dot.Visibility);
                    Assert.Equal("Settings", shell.SettingsNavToolTip);

                    settingsVm.Updates.RunStartupCheckIfDueAsync().GetAwaiter().GetResult();
                    window.UpdateLayout();

                    Assert.True(shell.HasAvailableUpdate);
                    Assert.Equal(Visibility.Visible, dot.Visibility);
                    Assert.Equal("Settings (Update available)", shell.SettingsNavToolTip);
                    Assert.Contains("Update available", settingsVm.SystemHealthOverviewText, StringComparison.Ordinal);

                    // Verify collapsed narrow icon-rail state keeps the badge visible with zero errors
                    shell.UpdateWidth(760);
                    window.UpdateLayout();
                    Assert.Equal(Visibility.Visible, dot.Visibility);
                }
                finally
                {
                    window.Close();
                    characterVm.Dispose();
                    toasts.Dispose();
                }
            });
        });
    }

    private static void WaitForCompleted(Task task)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            StaTestApplication.Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        Assert.True(task.IsCompleted, "Timed out waiting for async task on STA thread.");
        task.GetAwaiter().GetResult();
    }

    private static T FindNamed<T>(FrameworkElement root, string name) where T : FrameworkElement
    {
        object? found = root.FindName(name);
        return Assert.IsType<T>(found);
    }

    private static T FindByAutomationId<T>(DependencyObject root, string automationId) where T : FrameworkElement
    {
        T? match = FindVisualDescendant<T>(root, element =>
            string.Equals(AutomationProperties.GetAutomationId(element), automationId, StringComparison.Ordinal));
        return match ?? throw new Xunit.Sdk.XunitException($"Element with AutomationId '{automationId}' not found.");
    }

    private static T? FindVisualDescendant<T>(DependencyObject root, Func<T, bool> predicate) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed && predicate(typed))
            {
                return typed;
            }

            T? nested = FindVisualDescendant(child, predicate);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static void RunWithBindingTrace(Action action)
    {
        var listener = new BindingTraceListener();
        SourceLevels previousLevel = PresentationTraceSources.DataBindingSource.Switch.Level;
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error | SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        try
        {
            action();
            Assert.True(
                listener.Messages.Count == 0,
                "WPF binding errors/warnings detected:\n" + string.Join("\n", listener.Messages));
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
            PresentationTraceSources.DataBindingSource.Switch.Level = previousLevel;
        }
    }

    private sealed class BindingTraceListener : TraceListener
    {
        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }
    }
}
