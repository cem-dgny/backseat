using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Packs;
using Backseat.Core.Sessions;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Memory;

public sealed record TrustedResourceLinksDocument(
    string ProfileKey,
    string Path,
    string Content,
    long LastWriteTicks,
    long SizeBytes,
    bool Exists,
    bool IsDefault,
    bool HasShippedDefaults);

/// <summary>
/// Owner-controlled per-game RESOURCES.md storage confined beneath
/// &lt;memoryRoot&gt;/&lt;safe-key&gt;/RESOURCES.md. Ships default URL lists for
/// built-in game families while keeping General Gaming stateless.
/// </summary>
public sealed class TrustedResourceLinksStore
{
    public const string FileName = "RESOURCES.md";
    public const int MaxBytes = 8 * 1024;

    private const string Poe2Template =
        """
        # Trusted Resource Links (Path of Exile 2)
        # One link per line. Backseat prefers these sources when checking mechanics, builds, or items online.
        - https://www.poe2wiki.net/wiki/Path_of_Exile_2_Wiki - Path of Exile 2 Community Wiki (mechanics, uniques, gems, passive tree)
        - https://poe.ninja/poe2 - poe.ninja PoE2 (meta builds, economy overview, item prices)
        - https://poe.ninja/poe2/economy/conquerorsofwraeclast/currency - poe.ninja PoE2 Economy (current league currency exchange and prices)
        - https://mobalytics.gg/poe-2 - Mobalytics PoE2 (build guides, leveling, tier lists)
        - https://maxroll.gg/poe2 - Maxroll PoE2 (builds, crafting, endgame guides)
        - https://poe2db.tw/ - PoE2DB (item bases, affixes, uniques, gems)
        """
        + "\n";

    private const string SoulsTemplate =
        """
        # Trusted Resource Links (Souls / Action)
        # One link per line. Backseat prefers these sources when checking bosses, weapons, or quest steps online.
        - https://fextralife.com/ - Wikis for boss strategies, weapons, and questlines
        """
        + "\n";

    private const string CrpgTemplate =
        """
        # Trusted Resource Links (CRPG / Strategy)
        # One link per line. Backseat prefers these sources when checking quests, companions, or builds online.
        - https://bg3.wiki/ - Baldur's Gate 3 Community Wiki (quests, companions, builds, mechanics)
        """
        + "\n";

    private const string CoopTemplate =
        """
        # Trusted Resource Links (Co-op / Shooter)
        # One link per line. Backseat prefers these sources when checking loadouts, missions, or patch notes online.
        """
        + "\n";

    private const string CustomTemplate =
        """
        # Trusted Resource Links
        # Add one wiki or build guide URL per line, for example:
        # - https://example.wiki.gg/ - Game wiki
        """
        + "\n";

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly object _lock = new();
    private readonly IAtomicFileStore _fileStore;
    private readonly ILogger _logger;
    private readonly string _memoryRoot;
    private readonly Func<string, string?>? _customDefaultTemplateProvider;

    public TrustedResourceLinksStore(
        string memoryRoot,
        IAtomicFileStore? fileStore = null,
        ILogger? logger = null,
        Func<string, string?>? customDefaultTemplateProvider = null)
    {
        if (string.IsNullOrWhiteSpace(memoryRoot))
        {
            throw new ArgumentException("Memory root is required.", nameof(memoryRoot));
        }

        _memoryRoot = Path.GetFullPath(memoryRoot);
        _fileStore = fileStore ?? new AtomicFileStore();
        _logger = logger ?? NullLogger.Instance;
        _customDefaultTemplateProvider = customDefaultTemplateProvider;
    }

    public event Action<TrustedResourceLinksDocument>? ResourceLinksChanged;

    public string GetPath(string profileKey)
    {
        string safeKey = ChatSessionPath.SafeProfileKey(profileKey);
        string profileDirectory = Path.GetFullPath(Path.Combine(_memoryRoot, safeKey));
        string candidate = Path.GetFullPath(Path.Combine(profileDirectory, FileName));
        EnsureNoReparsePoint(profileDirectory, safeKey);
        string prefix = _memoryRoot
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!candidate.StartsWith(prefix, comparison))
        {
            throw Normalization.ValidationError(
                "profileKey",
                $"RESOURCES.md path escapes the memory root: {safeKey}");
        }

        EnsureNoReparsePoint(candidate, safeKey);
        return candidate;
    }

    public static string GetDefaultTemplate(string profileKey, string? displayName = null)
    {
        _ = displayName;
        string key = (profileKey ?? string.Empty).Trim();
        if (string.Equals(key, "poe2", StringComparison.OrdinalIgnoreCase))
        {
            return NormalizeLineEndings(Poe2Template);
        }

        if (string.Equals(key, "souls", StringComparison.OrdinalIgnoreCase))
        {
            return NormalizeLineEndings(SoulsTemplate);
        }

        if (string.Equals(key, "crpg", StringComparison.OrdinalIgnoreCase))
        {
            return NormalizeLineEndings(CrpgTemplate);
        }

        if (string.Equals(key, "coop", StringComparison.OrdinalIgnoreCase))
        {
            return NormalizeLineEndings(CoopTemplate);
        }

        if (ProfilePolicies.IsStateless(key))
        {
            return string.Empty;
        }

        return NormalizeLineEndings(CustomTemplate);
    }

    public static bool HasShippedDefaultLinks(string profileKey) =>
        ExtractActiveLines(GetDefaultTemplate(profileKey)).Count > 0;

    /// <summary>
    /// Formats a pack's trusted sites using the same heading and active-line
    /// grammar parsed by <see cref="ExtractActiveLines"/>.
    /// </summary>
    public static string FormatPackTrustedSitesMarkdown(
        string packName,
        IReadOnlyList<PackTrustedSite>? sites)
    {
        string name = SanitizeSingleLine(packName);
        if (name.Length == 0)
        {
            name = "Game Pack";
        }

        var lines = new List<string>
        {
            $"# Trusted Resource Links ({name})",
            "# One link per line. Backseat prefers these sources when checking mechanics, builds, or items online.",
        };

        if (sites is not null)
        {
            foreach (PackTrustedSite site in sites)
            {
                if (site is null)
                {
                    continue;
                }

                string url = SanitizeSingleLine(site.Url);
                if (url.Length == 0)
                {
                    continue;
                }

                string label = SanitizeSingleLine(site.Label);
                lines.Add(label.Length > 0 ? $"- {url} - {label}" : $"- {url}");
            }
        }

        return NormalizeLineEndings(string.Join("\n", lines) + "\n");
    }

    public static IReadOnlyList<string> ExtractActiveLines(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        var active = new List<string>();
        foreach (string rawLine in NormalizeLineEndings(content).Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            active.Add(line);
        }

        return active;
    }

    public bool EnsureSeeded(string profileKey, string? displayName = null)
    {
        if (ProfilePolicies.IsStateless(profileKey))
        {
            return false;
        }

        string path = GetPath(profileKey);
        lock (_lock)
        {
            if (File.Exists(path))
            {
                return false;
            }

            string template = GetEffectiveDefaultTemplate(profileKey, displayName);
            if (template.Length == 0)
            {
                return false;
            }

            try
            {
                _fileStore.WriteText(path, template);
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not seed {FileName}: {ex.Message}");
            }

            return true;
        }
    }

    public TrustedResourceLinksDocument Read(string profileKey, string? displayName = null)
    {
        string path = GetPath(profileKey);
        if (ProfilePolicies.IsStateless(profileKey))
        {
            return new TrustedResourceLinksDocument(
                profileKey,
                path,
                string.Empty,
                0,
                0,
                Exists: false,
                IsDefault: true,
                HasShippedDefaults: false);
        }

        lock (_lock)
        {
            if (!File.Exists(path))
            {
                string template = GetEffectiveDefaultTemplate(profileKey, displayName);
                return BuildDocument(profileKey, path, template, exists: false, displayName);
            }

            string content;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                content = StrictUtf8.GetString(bytes);
                if (content.Length > 0 && content[0] == '\uFEFF')
                {
                    content = content[1..];
                }
            }
            catch (Exception ex) when (IsFileAccessException(ex) || ex is DecoderFallbackException)
            {
                _logger.LogWarning("Could not read {FileName}: {Reason}", FileName, ex.Message);
                string template = GetEffectiveDefaultTemplate(profileKey, displayName);
                return BuildDocument(profileKey, path, template, exists: false, displayName);
            }

            return BuildDocument(
                profileKey,
                path,
                NormalizeLineEndings(content),
                exists: true,
                displayName);
        }
    }

    public TrustedResourceLinksDocument Save(
        string profileKey,
        string content,
        string? displayName = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (ProfilePolicies.IsStateless(profileKey))
        {
            throw new InvalidOperationException(
                "General Gaming is stateless and does not store trusted resource links.");
        }

        string normalized = NormalizeLineEndings(content);
        int byteCount = Encoding.UTF8.GetByteCount(normalized);
        if (byteCount > MaxBytes)
        {
            throw new ArgumentException(
                $"{FileName} must be at most {MaxBytes} bytes.",
                nameof(content));
        }

        string path = GetPath(profileKey);
        TrustedResourceLinksDocument document;
        lock (_lock)
        {
            try
            {
                _fileStore.WriteText(path, normalized);
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not write {FileName}: {ex.Message}");
            }

            document = BuildDocument(
                profileKey,
                path,
                normalized,
                exists: true,
                displayName);
        }

        ResourceLinksChanged?.Invoke(document);
        return document;
    }

    public TrustedResourceLinksDocument ResetToDefault(
        string profileKey,
        string? displayName = null)
    {
        return Save(profileKey, GetEffectiveDefaultTemplate(profileKey, displayName), displayName);
    }

    private TrustedResourceLinksDocument BuildDocument(
        string profileKey,
        string path,
        string normalizedContent,
        bool exists,
        string? displayName)
    {
        (long MtimeTicks, long Size)? stat = exists ? FileStat(path) : null;
        long lastWriteTicks = stat?.MtimeTicks ?? 0;
        long sizeBytes = stat?.Size ?? Encoding.UTF8.GetByteCount(normalizedContent);
        string template = NormalizeLineEndings(GetEffectiveDefaultTemplate(profileKey, displayName));
        bool isDefault = string.Equals(
            normalizedContent.Trim(),
            template.Trim(),
            StringComparison.Ordinal);
        return new TrustedResourceLinksDocument(
            profileKey,
            path,
            normalizedContent,
            lastWriteTicks,
            sizeBytes,
            exists,
            isDefault,
            HasEffectiveShippedDefaults(profileKey, template));
    }

    private string GetEffectiveDefaultTemplate(string profileKey, string? displayName = null)
    {
        if (_customDefaultTemplateProvider is not null)
        {
            try
            {
                string? custom = _customDefaultTemplateProvider(profileKey);
                if (!string.IsNullOrWhiteSpace(custom))
                {
                    return NormalizeLineEndings(custom);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Custom RESOURCES.md default template provider failed");
            }
        }

        return GetDefaultTemplate(profileKey, displayName);
    }

    private static bool HasEffectiveShippedDefaults(string? profileKey, string template)
    {
        if (ExtractActiveLines(template).Count > 0)
        {
            return true;
        }

        return HasShippedDefaultTemplate(profileKey);
    }

    private static bool HasShippedDefaultTemplate(string? profileKey)
    {
        string key = (profileKey ?? string.Empty).Trim();
        return string.Equals(key, "poe2", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "souls", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "crpg", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "coop", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeLineEndings(string content) =>
        content.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

    private static string SanitizeSingleLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        foreach (char ch in value)
        {
            builder.Append(char.IsControl(ch) ? ' ' : ch);
        }

        return string.Join(
            ' ',
            builder.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    private static (long MtimeTicks, long Size)? FileStat(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            return (info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            return null;
        }
    }

    private static void EnsureNoReparsePoint(string path, string target)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            throw Normalization.ValidationError(
                "profileKey",
                $"could not verify RESOURCES.md path is not a reparse point: {target}");
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw Normalization.ValidationError(
                "profileKey",
                $"RESOURCES.md path must not traverse symlinks or reparse points: {target}");
        }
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
