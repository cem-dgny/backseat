using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Cli;
using Backseat.Core.Contracts;
using Backseat.Core.Diagnostics;
using Backseat.Core.Updates;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class SettingsFeedbackUiTests
{
    private const char EmDash = (char)0x2014;
    private const string FeedbackExplainer =
        "Spot a bug or have an idea? Copy safe system info first (no API keys, chat logs, or personal paths), then open a report.";

    [Fact]
    public void Copy_debug_info_copies_sanitized_text_updates_status_preview_and_handles_clipboard_failure()
    {
        string? copied = null;
        bool throwClipboard = false;
        string personalName = "do" + "gan";
        var updateService = new FakeAppUpdateService
        {
            InstallMode = UpdateInstallMode.InnoSetupPerUser,
        };
        (SettingsViewModel vm, ToastService toasts) = CreateLoaded(
            copy: text =>
            {
                if (throwClipboard)
                {
                    throw new InvalidOperationException("Clipboard is busy.");
                }

                copied = text;
            },
            updateService: updateService,
            configure: view =>
            {
                view.ActiveProfile = "poe2";
                view.Llm.Provider = "local";
                view.Llm.Model = "llama3.2";
                view.Llm.ApiBaseUrl = "http://apiuser:apipass@localhost:11434/v1";
                view.Stt.Model = "large-v3-turbo";
                view.Tts.Engine = "kokoro";
                view.Tts.Voice = "af_heart";
                view.Ui.Theme = "obsidian_azure";
                view.Llm.AutoCompact = false;
                view.Poe2.ClientLogPath = $@"C:\Users\{personalName}\Documents\Path of Exile 2\logs\Client.txt";
            });

        using (toasts)
        using (vm)
        {
            Assert.True(vm.HasFeedbackDebugInfoPreview);
            Assert.Null(copied);

            vm.CopyFeedbackDebugInfoCommand.Execute(null);

            Assert.NotNull(copied);
            string copiedText = copied!;
            Assert.Contains($"Version: {CliParser.ResolveVersion()}", copiedText, StringComparison.Ordinal);
            Assert.Contains("Install mode: Installer", copiedText, StringComparison.Ordinal);
            Assert.Contains("Game: Path of Exile 2 (poe2)", copiedText, StringComparison.Ordinal);
            Assert.Contains("AI provider: local (loopback)", copiedText, StringComparison.Ordinal);
            Assert.Contains("Model: llama3.2", copiedText, StringComparison.Ordinal);
            Assert.Contains("STT model: large-v3-turbo", copiedText, StringComparison.Ordinal);
            Assert.Contains("TTS engine: Kokoro-82M", copiedText, StringComparison.Ordinal);
            Assert.Contains("TTS voice: af_heart", copiedText, StringComparison.Ordinal);
            Assert.Contains("Theme: Obsidian Azure", copiedText, StringComparison.Ordinal);
            Assert.Contains("Auto-compact: Off", copiedText, StringComparison.Ordinal);
            Assert.DoesNotContain("localhost", copiedText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("11434", copiedText, StringComparison.Ordinal);
            Assert.DoesNotContain("apipass", copiedText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(personalName, copiedText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Client.txt", copiedText, StringComparison.Ordinal);
            Assert.DoesNotContain(EmDash, copiedText);
            Assert.Equal(copiedText, vm.FeedbackDebugInfoPreview);
            Assert.Equal("Copied safe debug info to clipboard.", vm.FeedbackStatusText);
            Assert.False(vm.FeedbackStatusIsError);
            Assert.True(vm.HasFeedbackStatus);

            throwClipboard = true;
            vm.CopyFeedbackDebugInfoCommand.Execute(null);

            Assert.Equal("Could not copy debug info. Please try again.", vm.FeedbackStatusText);
            Assert.True(vm.FeedbackStatusIsError);
            Assert.Equal(copiedText, vm.FeedbackDebugInfoPreview);
        }
    }

    [Fact]
    public void Open_github_issues_uses_open_external_uri_with_exact_url()
    {
        var opened = new List<Uri>();
        (SettingsViewModel vm, ToastService toasts) = CreateLoaded(open: opened.Add);

        using (toasts)
        using (vm)
        {
            Assert.True(vm.OpenFeedbackGitHubCommand.CanExecute(null));
            vm.OpenFeedbackGitHubCommand.Execute(null);

            Uri uri = Assert.Single(opened);
            Assert.Equal(
                "https://github.com/cem-dgny/backseat/issues/new/choose",
                uri.AbsoluteUri);
        }
    }

    [Fact]
    public void Web_form_and_discord_are_hidden_by_default_and_refuse_null_or_invalid_links()
    {
        var opened = new List<Uri>();
        (SettingsViewModel defaultVm, ToastService defaultToasts) = CreateLoaded(open: opened.Add);

        using (defaultToasts)
        using (defaultVm)
        {
            Assert.False(defaultVm.HasWebFormUrl);
            Assert.False(defaultVm.HasDiscordInviteUrl);
            Assert.False(defaultVm.OpenFeedbackWebFormCommand.CanExecute(null));
            Assert.False(defaultVm.OpenFeedbackDiscordCommand.CanExecute(null));

            defaultVm.OpenFeedbackWebFormCommand.Execute(null);
            defaultVm.OpenFeedbackDiscordCommand.Execute(null);

            Assert.Empty(opened);
            Assert.True(defaultVm.FeedbackStatusIsError);
            Assert.Contains("not a valid HTTPS address", defaultVm.FeedbackStatusText, StringComparison.Ordinal);
        }

        var invalid = new FeedbackLinkOptions(
            FeedbackLinks.GitHubNewIssueUrl,
            "http://example.com/form",
            "file:///C:/secret.txt");
        (SettingsViewModel invalidVm, ToastService invalidToasts) = CreateLoaded(
            open: opened.Add,
            links: invalid);

        using (invalidToasts)
        using (invalidVm)
        {
            Assert.False(invalidVm.HasWebFormUrl);
            Assert.False(invalidVm.HasDiscordInviteUrl);
            Assert.False(invalidVm.OpenFeedbackWebFormCommand.CanExecute(null));
            Assert.False(invalidVm.OpenFeedbackDiscordCommand.CanExecute(null));

            invalidVm.OpenFeedbackWebFormCommand.Execute(null);
            invalidVm.OpenFeedbackDiscordCommand.Execute(null);

            Assert.Empty(opened);
        }
    }

    [Fact]
    public void Configured_web_form_and_discord_links_open_exact_https_uris()
    {
        var opened = new List<Uri>();
        var links = new FeedbackLinkOptions(
            FeedbackLinks.GitHubNewIssueUrl,
            "https://tally.so/r/abc123",
            "https://discord.gg/backseat");
        (SettingsViewModel vm, ToastService toasts) = CreateLoaded(
            open: opened.Add,
            links: links);

        using (toasts)
        using (vm)
        {
            Assert.True(vm.HasWebFormUrl);
            Assert.True(vm.HasDiscordInviteUrl);
            Assert.True(vm.OpenFeedbackWebFormCommand.CanExecute(null));
            Assert.True(vm.OpenFeedbackDiscordCommand.CanExecute(null));

            vm.OpenFeedbackWebFormCommand.Execute(null);
            vm.OpenFeedbackDiscordCommand.Execute(null);

            Assert.Equal(2, opened.Count);
            Assert.Equal("https://tally.so/r/abc123", opened[0].AbsoluteUri);
            Assert.Equal("https://discord.gg/backseat", opened[1].AbsoluteUri);
        }
    }

    [Fact]
    public void SettingsView_feedback_section_renders_binds_preview_and_hides_optional_buttons()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                string? copied = null;
                (SettingsViewModel vm, ToastService toasts) = CreateLoaded(
                    copy: text => copied = text,
                    configure: view => view.Ui.Theme = "carbon_cobalt");

                using (toasts)
                using (vm)
                {
                    vm.OpenSection(SettingsSection.SystemAndHealth);
                    var view = new SettingsView { DataContext = vm };

                    foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                    {
                        byte[] png = VisualFixture.RenderPng(view, width, height);
                        Assert.NotEmpty(png);
                        AssertFeedbackButton(view, "FeedbackCopyDebugInfoButton", expectedVisible: true);
                        AssertFeedbackButton(view, "FeedbackReportOnGitHubButton", expectedVisible: true);
                        AssertFeedbackButton(view, "FeedbackWebFormButton", expectedVisible: false);
                        AssertFeedbackButton(view, "FeedbackDiscordButton", expectedVisible: false);

                        var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                        Assert.True(
                            scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                            $"Width {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                        AssertNoEmDash(view);
                    }

                    var explainer = FindByAutomationId<TextBlock>(view, "FeedbackExplainerText");
                    Assert.Equal(FeedbackExplainer, explainer.Text);

                    var expander = FindByAutomationId<Expander>(view, "FeedbackPreviewExpander");
                    Assert.False(expander.IsExpanded);
                    Assert.False(vm.IsFeedbackPreviewOpen);
                    Assert.Equal("Preview debug info", vm.FeedbackPreviewToggleLabel);

                    expander.IsExpanded = true;
                    view.UpdateLayout();

                    Assert.True(vm.IsFeedbackPreviewOpen);
                    Assert.Equal("Hide debug info", vm.FeedbackPreviewToggleLabel);
                    var preview = FindByAutomationId<TextBox>(view, "FeedbackDebugInfoPreviewText");
                    Assert.Equal(vm.FeedbackDebugInfoPreview, preview.Text);
                    Assert.Contains($"Version: {CliParser.ResolveVersion()}", preview.Text, StringComparison.Ordinal);
                    Assert.Contains("Path of Exile 2", preview.Text, StringComparison.Ordinal);
                    Assert.Contains("Theme: Carbon & Cobalt", preview.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain(EmDash, preview.Text);

                    vm.CopyFeedbackDebugInfoCommand.Execute(null);
                    view.UpdateLayout();

                    Assert.NotNull(copied);
                    Assert.Equal(copied, preview.Text);
                    var status = FindByAutomationId<TextBlock>(view, "FeedbackStatusText");
                    Assert.Equal(Visibility.Visible, status.Visibility);
                    Assert.Equal("Copied safe debug info to clipboard.", status.Text);
                }
            });
        });
    }

    [Fact]
    public void SettingsView_shows_web_form_and_discord_buttons_only_when_configured()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var opened = new List<Uri>();
                var links = new FeedbackLinkOptions(
                    FeedbackLinks.GitHubNewIssueUrl,
                    "https://tally.so/r/abc123",
                    "https://discord.gg/backseat");
                (SettingsViewModel vm, ToastService toasts) = CreateLoaded(
                    open: opened.Add,
                    links: links);

                using (toasts)
                using (vm)
                {
                    vm.OpenSection(SettingsSection.SystemAndHealth);
                    var view = new SettingsView { DataContext = vm };
                    byte[] png = VisualFixture.RenderPng(view, 1280, 800);
                    Assert.NotEmpty(png);

                    Button web = AssertFeedbackButton(view, "FeedbackWebFormButton", expectedVisible: true);
                    Button discord = AssertFeedbackButton(view, "FeedbackDiscordButton", expectedVisible: true);
                    Assert.Equal(Visibility.Visible, web.Visibility);
                    Assert.Equal(Visibility.Visible, discord.Visibility);
                    Assert.Equal("Web feedback form", web.Content);
                    Assert.Equal("Join Discord", discord.Content);
                    AssertNoEmDash(view);
                }
            });
        });
    }

    [Fact]
    public void Preview_refreshes_when_draft_settings_change_while_expanded()
    {
        StaTestApplication.RunOnSta(() =>
        {
            string previousTheme = ThemePaletteService.CurrentThemeKey;
            try
            {
                RunWithBindingTrace(() =>
                {
                    ConfigView viewConfig = SettingsHarness.CreateConfig();
                    var configService = new FakeConfigService(viewConfig);
                    configService.PatchHandler = patch =>
                    {
                        FakeConfigService.ApplyPatch(configService.View, patch);
                        if (patch.Tts?.Engine is not null)
                        {
                            configService.View.Tts.Engine = patch.Tts.Engine;
                        }

                        if (patch.Tts?.PocketVoice is not null)
                        {
                            configService.View.Tts.PocketVoice = patch.Tts.PocketVoice;
                        }

                        if (patch.Ui?.Theme is not null)
                        {
                            configService.View.Ui.Theme = patch.Ui.Theme;
                        }

                        return Task.FromResult(new ConfigPatchResult
                        {
                            Config = configService.View,
                            RestartRequired = [],
                        });
                    };
                    var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
                    ToastService toasts = SettingsHarness.CreateToasts();
                    var vm = new SettingsViewModel(
                        new ImmediateUiDispatcher(),
                        toasts,
                        configService,
                        deviceService,
                        autoSaveDebounceDelay: TimeSpan.Zero);
                    vm.EnsureLoadedAsync().GetAwaiter().GetResult();

                    using (toasts)
                    using (vm)
                    {
                        vm.OpenSection(SettingsSection.SystemAndHealth);
                        var view = new SettingsView { DataContext = vm };
                        VisualFixture.RenderPng(view, 1280, 800);
                        var expander = FindByAutomationId<Expander>(view, "FeedbackPreviewExpander");
                        expander.IsExpanded = true;
                        view.UpdateLayout();
                        var preview = FindByAutomationId<TextBox>(view, "FeedbackDebugInfoPreviewText");

                        Assert.Contains("AI provider: agy", preview.Text, StringComparison.Ordinal);
                        Assert.Contains("Model: gemini-4-neon-low", preview.Text, StringComparison.Ordinal);
                        Assert.Contains("TTS engine: Kokoro-82M", preview.Text, StringComparison.Ordinal);
                        Assert.Contains("TTS voice: af_heart", preview.Text, StringComparison.Ordinal);
                        Assert.Contains("Theme: Carbon & Cobalt", preview.Text, StringComparison.Ordinal);
                        Assert.Contains("Auto-compact: On", preview.Text, StringComparison.Ordinal);

                        vm.Provider = "gemini";
                        view.UpdateLayout();
                        Assert.Contains("AI provider: gemini", preview.Text, StringComparison.Ordinal);

                        vm.Model = "gemini-2.5-pro";
                        view.UpdateLayout();
                        Assert.Contains("Model: gemini-2.5-pro", preview.Text, StringComparison.Ordinal);

                        vm.TtsEngine = TtsEngineCatalog.PocketTts;
                        vm.PocketTtsVoice = "marius";
                        view.UpdateLayout();
                        Assert.Contains("TTS engine: Kyutai Pocket TTS", preview.Text, StringComparison.Ordinal);
                        Assert.Contains("TTS voice: marius", preview.Text, StringComparison.Ordinal);

                        vm.SelectedThemeKey = ThemeCatalog.ObsidianAzure;
                        vm.AutoCompact = false;
                        view.UpdateLayout();
                        Assert.Contains("Theme: Obsidian Azure", preview.Text, StringComparison.Ordinal);
                        Assert.Contains("Auto-compact: Off", preview.Text, StringComparison.Ordinal);
                        Assert.Equal(vm.FeedbackDebugInfoPreview, preview.Text);
                    }
                });
            }
            finally
            {
                ThemePaletteService.ApplyTheme(previousTheme);
            }
        });
    }

    private static (SettingsViewModel Vm, ToastService Toasts) CreateLoaded(
        Action<string>? copy = null,
        Action<Uri>? open = null,
        FeedbackLinkOptions? links = null,
        IAppUpdateService? updateService = null,
        IInstallModeDetector? installModeDetector = null,
        Action<ConfigView>? configure = null)
    {
        ConfigView view = SettingsHarness.CreateConfig(configure);
        var configService = new FakeConfigService(view);
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        ToastService toasts = SettingsHarness.CreateToasts();
        var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            updateService: updateService,
            copyToClipboard: copy,
            openExternalUri: open,
            feedbackLinks: links,
            installModeDetector: installModeDetector);
        vm.EnsureLoadedAsync().GetAwaiter().GetResult();
        return (vm, toasts);
    }

    private static Button AssertFeedbackButton(
        SettingsView view,
        string name,
        bool expectedVisible)
    {
        Button button = FindByAutomationId<Button>(view, name);
        Assert.Equal(
            expectedVisible ? Visibility.Visible : Visibility.Collapsed,
            button.Visibility);
        if (expectedVisible)
        {
            Assert.True(button.ActualWidth > 0 && button.ActualHeight > 0, $"{name} has zero size.");
        }

        return button;
    }

    private static T FindByAutomationId<T>(DependencyObject root, string automationId)
        where T : FrameworkElement
    {
        T? match = FindVisualDescendant<T>(
            root,
            element => string.Equals(
                AutomationProperties.GetAutomationId(element),
                automationId,
                StringComparison.Ordinal));
        return match ?? throw new Xunit.Sdk.XunitException(
            $"Element with AutomationId '{automationId}' was not found.");
    }

    private static T? FindVisualDescendant<T>(DependencyObject root, Func<T, bool> predicate)
        where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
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

    private static void AssertNoEmDash(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is TextBlock block
                && block.Visibility == Visibility.Visible
                && !string.IsNullOrEmpty(block.Text))
            {
                Assert.DoesNotContain(EmDash, block.Text);
            }
            else if (child is Button { Content: string text } button
                && button.Visibility == Visibility.Visible
                && !string.IsNullOrEmpty(text))
            {
                Assert.DoesNotContain(EmDash, text);
            }

            AssertNoEmDash(child);
        }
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
