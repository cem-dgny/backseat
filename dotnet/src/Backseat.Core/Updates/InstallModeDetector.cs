using Microsoft.Win32;

namespace Backseat.Core.Updates;

public interface IInstallModeDetector
{
    UpdateInstallMode Detect();
}

/// <summary>
/// Detects whether the running app is the per-user Inno Setup installation by
/// comparing its base directory with the uninstall registry entry written by
/// <c>installer/Backseat.iss</c>.
/// </summary>
public sealed class InstallModeDetector : IInstallModeDetector
{
    public const string InnoAppId = "{7B6E8C4A-9D1F-4E2B-8A53-2C1D9F4E6B80}";

    public const string UninstallRegistrySubKey =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + InnoAppId + "_is1";

    private static readonly string[] UninstallRegistrySubKeys =
    [
        UninstallRegistrySubKey,
        // Defensive fallback for hand-created or third-party uninstall entries.
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\7B6E8C4A-9D1F-4E2B-8A53-2C1D9F4E6B80_is1",
    ];

    private readonly Func<string?> _getInnoInstallLocation;
    private readonly Func<string> _getAppBaseDirectory;

    public InstallModeDetector(
        Func<string?>? getInnoInstallLocation = null,
        Func<string>? getAppBaseDirectory = null)
    {
        _getInnoInstallLocation = getInnoInstallLocation ?? ReadInnoInstallLocationFromRegistry;
        _getAppBaseDirectory = getAppBaseDirectory ?? (() => AppContext.BaseDirectory);
    }

    public UpdateInstallMode Detect()
    {
        string? rawInstallLocation;
        string? rawAppBaseDirectory;
        try
        {
            rawInstallLocation = _getInnoInstallLocation();
            rawAppBaseDirectory = _getAppBaseDirectory();
        }
        catch (Exception ex) when (IsDetectionException(ex))
        {
            return UpdateInstallMode.PortableOrDev;
        }

        string? installLocation = CanonicalizeDirectory(rawInstallLocation);
        string? appBaseDirectory = CanonicalizeDirectory(rawAppBaseDirectory);
        if (installLocation is null || appBaseDirectory is null)
        {
            return UpdateInstallMode.PortableOrDev;
        }

        if (!UpdatePathSafety.IsReparsePointChainSafe(installLocation)
            || !UpdatePathSafety.IsReparsePointChainSafe(appBaseDirectory))
        {
            return UpdateInstallMode.PortableOrDev;
        }

        return string.Equals(installLocation, appBaseDirectory, StringComparison.OrdinalIgnoreCase)
            ? UpdateInstallMode.InnoSetupPerUser
            : UpdateInstallMode.PortableOrDev;
    }

    private static string? ReadInnoInstallLocationFromRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            foreach (string subKeyPath in UninstallRegistrySubKeys)
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(subKeyPath, writable: false);
                if (key is null)
                {
                    continue;
                }

                if (key.GetValue("InstallLocation") is string { Length: > 0 } location)
                {
                    return location;
                }
            }

            return null;
        }
        catch (Exception ex) when (IsDetectionException(ex))
        {
            return null;
        }
    }

    private static string? CanonicalizeDirectory(string? path)
    {
        if (!UpdatePathSafety.TryNormalizeLocalPath(path, out string fullPath))
        {
            return null;
        }

        return Path.TrimEndingDirectorySeparator(fullPath);
    }

    private static bool IsDetectionException(Exception ex) =>
        ex is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException
            or PlatformNotSupportedException
            or InvalidOperationException;
}
