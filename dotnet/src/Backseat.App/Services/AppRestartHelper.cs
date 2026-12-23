using System.Diagnostics;
using System.Reflection;
using System.Windows;

namespace Backseat.App.Services;

/// <summary>
/// Relaunches the current executable after the Settings view flushes pending
/// auto-saves. Disposes the running host first so audio devices and hotkeys
/// are released before the replacement process starts.
/// </summary>
public static class AppRestartHelper
{
    public static void Restart()
    {
        Application? application = Application.Current;
        AppHost? host = TryGetHost(application);
        if (host is not null)
        {
            try
            {
                host.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"AppHost dispose during restart failed: {ex}");
            }
        }

        try
        {
            ProcessStartInfo startInfo = BuildStartInfo(
                Environment.ProcessPath,
                Environment.GetCommandLineArgs().Skip(1));
            Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError($"Could not relaunch Backseat: {ex}");
        }

        application?.Shutdown();
    }

    internal static ProcessStartInfo BuildStartInfo(string? processPath, IEnumerable<string> args)
    {
        if (string.IsNullOrWhiteSpace(processPath))
        {
            throw new InvalidOperationException("Could not resolve the Backseat executable path.");
        }

        var startInfo = new ProcessStartInfo(processPath)
        {
            UseShellExecute = false,
        };
        foreach (string arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        return startInfo;
    }

    private static AppHost? TryGetHost(Application? application)
    {
        if (application is null)
        {
            return null;
        }

        FieldInfo? field = application.GetType().GetField(
            "_host",
            BindingFlags.Instance | BindingFlags.NonPublic);
        return field?.GetValue(application) as AppHost;
    }
}
