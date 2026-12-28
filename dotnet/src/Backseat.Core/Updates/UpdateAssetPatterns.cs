using System.Text.RegularExpressions;

namespace Backseat.Core.Updates;

/// <summary>
/// Strict bare-filename validation for release assets.
/// </summary>
internal static partial class UpdateAssetPatterns
{
    [GeneratedRegex(
        @"\ABackseat-v[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?-Setup\.exe\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SetupInstallerRegex();

    [GeneratedRegex(
        @"\ABackseat-v[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?-win-x64\.zip\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PortableZipRegex();

    public static bool IsValidSetupAssetFileName(string? fileName) =>
        IsValidBareFileName(fileName) && SetupInstallerRegex().IsMatch(fileName!);

    public static bool IsValidPortableZipAssetFileName(string? fileName) =>
        IsValidBareFileName(fileName) && PortableZipRegex().IsMatch(fileName!);

    private static bool IsValidBareFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        if (fileName.Length > 260 || fileName.Trim().Length != fileName.Length)
        {
            return false;
        }

        if (fileName.Contains('/', StringComparison.Ordinal)
            || fileName.Contains('\\', StringComparison.Ordinal)
            || fileName.Contains(':', StringComparison.Ordinal)
            || fileName.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in fileName)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        return true;
    }
}
