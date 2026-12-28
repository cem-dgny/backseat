using System.Text;
using System.Text.RegularExpressions;

namespace Backseat.Core.Poe2;

/// <summary>
/// Locates the Path of Exile 2 Client.txt log across Steam and standalone
/// install locations, including Steam library folders from libraryfolders.vdf.
/// Mirrors Python discover_poe2_client_log.
/// </summary>
public static partial class ClientLogDiscovery
{
    public static readonly string[] StandardClientLogCandidates =
    [
        @"C:\Program Files (x86)\Steam\steamapps\common\Path of Exile 2\logs\Client.txt",
        @"C:\Program Files\Steam\steamapps\common\Path of Exile 2\logs\Client.txt",
        @"C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2\logs\Client.txt",
        @"C:\Program Files\Grinding Gear Games\Path of Exile 2\logs\Client.txt",
    ];

    public static readonly string[] SteamLibraryFolders =
    [
        @"C:\Program Files (x86)\Steam\steamapps\libraryfolders.vdf",
        @"C:\Program Files\Steam\steamapps\libraryfolders.vdf",
    ];

    [GeneratedRegex(@"^\s*""path""\s+""((?:[^""\\]|\\.)*)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VdfPathRegex();

    [GeneratedRegex(@"\\(.)", RegexOptions.CultureInvariant)]
    private static partial Regex VdfEscapeRegex();

    /// <summary>Locate the PoE2 Client.txt log, or return null if not found.</summary>
    public static string? DiscoverClientLog(
        string explicitPath = "",
        IReadOnlyList<string>? extraCandidates = null,
        IReadOnlyList<string>? standardCandidates = null,
        IReadOnlyList<string>? steamLibraryFolders = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            string candidate = explicitPath.Trim();
            return File.Exists(candidate) ? candidate : null;
        }

        var candidates = new List<string>();
        if (extraCandidates is not null)
        {
            foreach (string candidate in extraCandidates)
            {
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    candidates.Add(candidate);
                }
            }
        }

        candidates.AddRange(standardCandidates ?? StandardClientLogCandidates);

        foreach (string vdfPath in steamLibraryFolders ?? SteamLibraryFolders)
        {
            if (!File.Exists(vdfPath))
            {
                continue;
            }

            foreach (string libraryRoot in LibraryPathsFromVdf(vdfPath))
            {
                candidates.Add(ClientLogInLibrary(libraryRoot));
            }
        }

        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string ClientLogInLibrary(string libraryRoot)
    {
        return System.IO.Path.Combine(
            libraryRoot,
            "steamapps",
            "common",
            "Path of Exile 2",
            "logs",
            "Client.txt");
    }

    internal static List<string> LibraryPathsFromVdf(string vdfPath)
    {
        string text;
        try
        {
            text = File.ReadAllText(vdfPath, Encoding.UTF8);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            return [];
        }

        var paths = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            Match match = VdfPathRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            string unescaped = VdfEscapeRegex().Replace(match.Groups[1].Value, "$1");
            if (unescaped.Length > 0)
            {
                paths.Add(unescaped);
            }
        }

        return paths;
    }

    private static bool IsFileAccessException(Exception ex)
    {
        return ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;
    }
}
