using System.Windows;
using Backseat.App.Views.Diagnostics;
using Backseat.Windows.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.App.Services;

/// <summary>
/// Opens the modeless dark hotkey diagnostics window as a single instance and
/// focuses it when requested again. Owns the window lifetime so shutdown can
/// close it cleanly.
/// </summary>
public sealed class HotkeyDiagnosticsLauncher : IHotkeyDiagnosticsLauncher, IDisposable
{
    private readonly ILogger _logger;
    private HotkeyDiagnosticsWindow? _window;

    public HotkeyDiagnosticsLauncher(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
    }

    internal Action<HotkeyDiagnosticsWindow>? ConfigureWindow { get; init; }

    public void Show()
    {
        if (_window is { IsLoaded: true })
        {
            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }

            _window.Activate();
            _window.Focus();
            return;
        }

        var diagnostics = new HotkeyDiagnostics(logger: _logger);
        var window = new HotkeyDiagnosticsWindow(
            diagnostics,
            TimeSpan.FromSeconds(AppCliArgs.DefaultTestHotkeysSeconds),
            _logger);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, window))
            {
                _window = null;
            }
        };
        _window = window;
        try
        {
            ConfigureWindow?.Invoke(window);
            window.Show();
        }
        catch
        {
            if (ReferenceEquals(_window, window))
            {
                _window = null;
            }

            throw;
        }
    }

    public void Dispose()
    {
        HotkeyDiagnosticsWindow? window = _window;
        _window = null;
        if (window is null)
        {
            return;
        }

        try
        {
            if (window.Dispatcher.HasShutdownStarted || window.Dispatcher.HasShutdownFinished)
            {
                return;
            }

            void CloseWindow()
            {
                try
                {
                    window.Close();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to close hotkey diagnostics window");
                }
            }

            if (window.Dispatcher.CheckAccess())
            {
                CloseWindow();
            }
            else
            {
                window.Dispatcher.BeginInvoke(CloseWindow);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to close hotkey diagnostics window");
        }
    }
}
