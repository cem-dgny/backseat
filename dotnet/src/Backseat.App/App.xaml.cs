using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Backseat.App.Services;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.App.Views.Diagnostics;
using Backseat.Core.Contracts;
using Backseat.Core.Storage;
using Backseat.Windows.Audio;
using Backseat.Windows.Capture;
using Backseat.Windows.Input;
using Backseat.Windows.Interop;

namespace Backseat.App;

public partial class App : Application
{
    public static readonly TimeSpan HostShutdownTimeout = TimeSpan.FromSeconds(15);

    private RotatingFileLogger? _logger;
    private AppHost? _host;
    private Views.MainWindow? _mainWindow;
    private bool _shutdownInvoked;
    private bool _shutdownCompleted;
    private bool _exitRequested;
    private Task? _shutdownTask;

    public App()
    {
        InitializeComponent();

        // App.xaml is shared with the test host and declares StartupUri. The
        // real startup path builds MainWindow through CompositionRoot, so clear
        // the implicit startup URI to avoid creating a second blank window.
        FieldInfo? startupUri = typeof(Application).GetField(
            "_startupUri",
            BindingFlags.Instance | BindingFlags.NonPublic);
        startupUri?.SetValue(this, null);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (ShutdownMode == ShutdownMode.OnExplicitShutdown)
        {
            // Test harness (StaTestApplication) owns the Application lifetime
            // without launching the real backend host.
            return;
        }

        _ = DpiHelper.TryEnablePerMonitorV2();
        RotatingFileLogger? createdLogger = RotatingFileLogger.TryCreate(AppPaths.LogsDirectory, out Exception? logError);
        if (createdLogger is null)
        {
            ShowError(
                "Backseat cannot start",
                $"Could not create the log directory at {AppPaths.LogsDirectory}: {logError?.Message ?? "access denied"}. Check folder permissions and free disk space.");
            Shutdown(2);
            return;
        }

        _logger = createdLogger;
        _logger.AttachGlobalHandlers(this);

        AppCliArgs cli;
        try
        {
            cli = AppCliArgs.Parse(e.Args);
        }
        catch (Exception ex)
        {
            _logger.Error("startup", "Invalid command line arguments", ex);
            string message = AppCliArgs.CleanErrorMessage(ex.Message);
            if (ConsoleHelper.TryAttachParentConsole())
            {
                ConsoleHelper.WriteError("Invalid arguments: " + message);
            }
            else
            {
                ShowError("Invalid arguments", message);
            }

            Shutdown(2);
            return;
        }

        if (cli.ShowHelp)
        {
            if (ConsoleHelper.TryAttachParentConsole())
            {
                ConsoleHelper.WriteOut(AppCliArgs.UsageText);
            }
            else
            {
                MessageBox.Show(
                    AppCliArgs.UsageText,
                    "Backseat",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }

            Shutdown(0);
            return;
        }

        if (cli.ShowVersion)
        {
            string version = AppCliArgs.VersionText();
            if (ConsoleHelper.TryAttachParentConsole())
            {
                ConsoleHelper.WriteOut(version);
            }
            else
            {
                MessageBox.Show(version, "Backseat", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            Shutdown(0);
            return;
        }

        if (cli.TestHotkeys)
        {
            RunHotkeyDiagnostics(cli);
            Shutdown(0);
            return;
        }

        if (cli.ListDevices)
        {
            ListAudioDevices();
            Shutdown(0);
            return;
        }

        var options = new StartupOptions
        {
            ConfigPath = cli.ConfigPath,
            Profile = cli.Profile,
            TestHotkeys = cli.TestHotkeys,
            TestHotkeysSeconds = cli.TestHotkeysSeconds,
            ListDevices = cli.ListDevices,
            FreshOnboarding = cli.FreshOnboarding,
            LogDirectory = AppPaths.LogsDirectory,
        };

        try
        {
            _host = CompositionRoot.Create(
                options,
                new AppHostDependencies
                {
                    Logger = _logger,
                });
        }
        catch (RepoRootNotFoundException ex)
        {
            string message = Services.RepoRootLocator.BuildErrorMessage(ex);
            _logger.Error("startup", message);
            ShowError(ex.Title, message);
            Shutdown(ex.ExitCode);
            return;
        }
        catch (Exception ex)
        {
            _logger.Error("startup", $"Backseat failed to start: {ex.Message}", ex);
            ShowError("Cannot start Backseat", ex.Message);
            Shutdown(2);
            return;
        }

        var window = new MainWindow(_host.Shell, _host.WindowStateStore, () => new MonitorLocator().ListWorkAreas());
        _mainWindow = window;
        window.ExitRequested += () =>
        {
            _exitRequested = true;
            window.Close();
        };
        MainWindow = window;
        window.Closing += OnMainWindowClosing;
        window.Show();

        _ = StartHostAsync(_host);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _mainWindow?.FlushWindowState();
        }
        catch (Exception ex)
        {
            _logger?.Warn("shutdown", "Window state flush failed during exit", ex);
        }

        try
        {
            _mainWindow?.DisposeTray();
        }
        catch (Exception ex)
        {
            _logger?.Warn("shutdown", "Tray icon disposal failed during exit", ex);
        }

        if (!_shutdownCompleted)
        {
            ShutdownHost();
        }

        _logger?.Dispose();
        _logger = null;
        base.OnExit(e);
    }

    private async Task StartHostAsync(AppHost host)
    {
        try
        {
            await host.StartAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.Error("startup", "Backend startup task faulted", ex);
        }
    }

    private async void OnMainWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_shutdownCompleted)
        {
            return;
        }

        if (!_exitRequested
            && _host?.Shell.CloseToTray == true
            && sender is Window hiddenTarget)
        {
            e.Cancel = true;
            if (hiddenTarget.IsVisible)
            {
                hiddenTarget.Hide();
            }

            return;
        }

        // First close request: cancel, shut the host down asynchronously on the
        // UI context (never block the dispatcher while UI disposal needs it),
        // then close the window for real once shutdown has completed.
        e.Cancel = true;
        if (_shutdownInvoked)
        {
            return;
        }

        if (sender is Window window)
        {
            window.IsEnabled = false;
        }

        try
        {
            await ShutdownHostAsync();
        }
        catch (Exception ex)
        {
            _logger?.Warn("shutdown", "Application shutdown failed", ex);
        }
        finally
        {
            _shutdownCompleted = true;
            if (sender is Window target)
            {
                // Defer the real close until after this Closing callback
                // returns its Cancel so a synchronously completed shutdown
                // cannot close reentrantly.
                _ = target.Dispatcher.BeginInvoke(new Action(target.Close));
            }
            else
            {
                Shutdown();
            }
        }
    }

    private Task ShutdownHostAsync()
    {
        if (_shutdownTask is not null)
        {
            return _shutdownTask;
        }

        _shutdownInvoked = true;
        AppHost? host = _host;
        if (host is null)
        {
            _shutdownCompleted = true;
            return Task.CompletedTask;
        }

        _shutdownTask = ShutdownHostCoreAsync(host);
        return _shutdownTask;
    }

    private async Task ShutdownHostCoreAsync(AppHost host)
    {
        try
        {
            await host.ShutdownAsync().WaitAsync(HostShutdownTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.Warn("shutdown", "Application shutdown failed or timed out", ex);
        }
        finally
        {
            _shutdownCompleted = true;
        }
    }

    private void ShutdownHost()
    {
        if (_shutdownCompleted)
        {
            return;
        }

        // Dispose UI-affine resources on the UI thread first so background host
        // teardown never waits on a dispatcher blocked inside OnExit.
        try
        {
            _host?.Shell.Dispose();
        }
        catch (Exception ex)
        {
            _logger?.Warn("shutdown", "Shell disposal failed during exit", ex);
        }

        try
        {
            if (_host?.HotkeyDiagnostics is IDisposable diagnostics)
            {
                diagnostics.Dispose();
            }
        }
        catch (Exception ex)
        {
            _logger?.Warn("shutdown", "Hotkey diagnostics disposal failed during exit", ex);
        }

        Task shutdown = ShutdownHostAsync();
        if (shutdown.IsCompleted)
        {
            return;
        }

        WaitForShutdownOnUiThread(shutdown);
    }

    private void WaitForShutdownOnUiThread(Task shutdown)
    {
        DateTime deadline = DateTime.UtcNow + HostShutdownTimeout;
        while (!shutdown.IsCompleted && DateTime.UtcNow < deadline)
        {
            if (!Dispatcher.CheckAccess()
                || Dispatcher.HasShutdownStarted
                || Dispatcher.HasShutdownFinished)
            {
                break;
            }

            try
            {
                var frame = new DispatcherFrame();
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
            }
            catch (InvalidOperationException)
            {
                break;
            }

            if (!shutdown.IsCompleted)
            {
                Thread.Sleep(10);
            }
        }

        try
        {
            TimeSpan remaining = deadline - DateTime.UtcNow;
            if (remaining > TimeSpan.Zero && !shutdown.IsCompleted)
            {
                shutdown.Wait(remaining);
            }
        }
        catch (Exception ex)
        {
            _logger?.Warn("shutdown", "Application shutdown failed or timed out", ex);
        }
    }

    private void RunHotkeyDiagnostics(AppCliArgs cli)
    {
        try
        {
            var diagnostics = new HotkeyDiagnostics(logger: _logger);
            var window = new HotkeyDiagnosticsWindow(
                diagnostics,
                TimeSpan.FromSeconds(cli.TestHotkeysSeconds),
                _logger);
            window.ShowDialog();
            _logger?.Info("startup", "Hotkey diagnostics window closed");
        }
        catch (Exception ex)
        {
            _logger?.Error("startup", "Hotkey diagnostics failed", ex);
            ShowError("Hotkey Diagnostics", ex.Message);
        }
    }

    private void ListAudioDevices()
    {
        try
        {
            var service = new WasapiDeviceService(_logger);
            DevicesResponse devices = service.GetDevices();
            var lines = new List<string>();
            lines.Add("Input devices:");
            if (devices.Inputs.Count == 0)
            {
                lines.Add("  (none)");
            }
            else
            {
                foreach (AudioDeviceInfo device in devices.Inputs)
                {
                    string line = $"  [{device.Index}] {device.Name}{(device.IsDefault ? " (default)" : string.Empty)}";
                    lines.Add(line);
                    _logger?.Info("devices", $"Input {line.Trim()}");
                }
            }

            lines.Add(string.Empty);
            lines.Add("Output devices:");
            if (devices.Outputs.Count == 0)
            {
                lines.Add("  (none)");
            }
            else
            {
                foreach (AudioDeviceInfo device in devices.Outputs)
                {
                    string line = $"  [{device.Index}] {device.Name}{(device.IsDefault ? " (default)" : string.Empty)}";
                    lines.Add(line);
                    _logger?.Info("devices", $"Output {line.Trim()}");
                }
            }

            string text = string.Join(Environment.NewLine, lines);
            if (ConsoleHelper.TryAttachParentConsole())
            {
                ConsoleHelper.WriteOut(text);
            }
            else
            {
                MessageBox.Show(
                    text,
                    "Audio Devices",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            _logger?.Error("startup", "Audio device enumeration failed", ex);
            if (ConsoleHelper.TryAttachParentConsole())
            {
                ConsoleHelper.WriteError(ex.Message);
            }
            else
            {
                ShowError("Audio Devices", ex.Message);
            }
        }
    }

    private static void ShowError(string title, string message)
    {
        MessageBox.Show(
            message ?? string.Empty,
            title ?? "Backseat",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }
}
