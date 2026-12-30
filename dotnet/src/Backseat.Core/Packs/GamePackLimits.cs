using System.Text.RegularExpressions;

namespace Backseat.Core.Packs;

/// <summary>
/// Hard safety caps and allowlists for declarative Game Packs (pack.json v1).
/// Every value is enforced by <see cref="GamePackValidator"/>,
/// <see cref="GamePackImporter"/>, and <see cref="SafePackPathResolver"/>.
/// </summary>
public static class GamePackLimits
{
    public const int SupportedSchemaVersion = 1;

    public const int MaxArchiveEntries = 16;

    public const int MaxManifestBytes = 64 * 1024;

    public const int MaxPromptBytes = 64 * 1024;

    public const int MaxAuxDocBytes = 32 * 1024;

    public const int MaxTotalUncompressedBytes = 256 * 1024;

    public const int MaxRegexPatternLength = 256;

    public const int MaxRegexCaptureGroups = 6;

    public const int MaxLogRules = 24;

    public const int MaxClipboardRules = 12;

    public const int MaxCandidatePaths = 8;

    public const int MaxCompanionCards = 4;

    public const int MaxCompanionCardItems = 8;

    public const int MaxTrustedSites = 12;

    public const int MaxStarterPrompts = 4;

    public const int MaxCoachingFocusOptions = 8;

    public const int MaxCoachingFocusOptionChars = 32;

    public const int MaxClipboardBytes = 16 * 1024;

    public static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromMilliseconds(100);

    public const string DefaultBackseatVersion = "0.1.0";

    public const string DefaultIconKey = "IconSpark";

    public const string DefaultPromptFile = "prompt.md";

    public const string ManifestFileName = "pack.json";

    public const string InstalledMetadataFileName = ".installed.json";

    public const string StagingFolderName = ".staging";

    // Manifest text limits.
    public const int MaxNameChars = 60;

    public const int MaxAuthorChars = 60;

    public const int MaxDescriptionChars = 280;

    public const int MaxVersionChars = 32;

    public const int MaxLicenseChars = 32;

    public const int MaxWhisperPromptChars = 600;

    public const int MaxBuildGuideHintChars = 200;

    public const int MaxTags = 8;

    public const int MaxTagChars = 24;

    public const int MaxGameAliases = 10;

    public const int MaxGameAliasChars = 60;

    public const int MinStarterPromptChars = 4;

    public const int MaxStarterPromptChars = 120;

    public const int MaxTrustedSiteLabelChars = 120;

    public const int MaxUrlChars = 256;

    public const int MaxPromptFileChars = 128;

    public const int MaxRegistryFieldChars = 256;

    // Log watcher limits.
    public const int MinTailBytes = 1024;

    public const int MaxTailBytes = 1024 * 1024;

    public const double MinPollIntervalSeconds = 0.25;

    public const double MaxPollIntervalSeconds = 60.0;

    public const int MaxStateFields = 24;

    public const int MaxStateKeyChars = 32;

    public const int MaxStateLabelChars = 40;

    public const int MaxContextSummaryFields = 8;

    public const int MaxContextHeaderChars = 60;

    public const int MaxRuleIdChars = 48;

    public const int MaxLogTemplateChars = 200;

    // Clipboard matcher limits.
    public const int MaxClipboardRuleIdChars = 40;

    public const int MaxClipboardKindChars = 32;

    public const int MaxClipboardStartsWithChars = 64;

    public const int MaxClipboardContainsAll = 6;

    public const int MaxClipboardFilterChars = 64;

    public const int MaxClipboardTemplateChars = 120;

    public const int MaxClipboardLlmPrefixChars = 80;

    // Companion card limits.
    public const int MaxCompanionCardIdChars = 40;

    public const int MaxCompanionTitleChars = 60;

    public const int MaxCompanionTemplateChars = 200;

    public const int MaxCompanionEmptyTextChars = 200;

    public const int MaxCompanionRowLabelChars = 40;

    public const int MaxCompanionFallbackChars = 80;

    public const int MaxCompanionItemChars = 200;

    // Path limits.
    public const int MaxCandidatePathChars = 512;

    public const int MaxPackRelativePathChars = 240;

    public const int MaxPackPathSegmentChars = 128;

    public const int MaxMetadataBytes = 16 * 1024;

    public static readonly IReadOnlyList<string> AllowedPackFileExtensions =
        [".json", ".md", ".txt"];

    public static readonly IReadOnlyList<string> AllowedLogExtensions =
        [".log", ".txt", ".json", ".jsonl", ".csv"];

    public static readonly IReadOnlyList<string> AllowedIconKeys =
    [
        "IconActivity",
        "IconBook",
        "IconClipboard",
        "IconCpu",
        "IconGamepad",
        "IconInfo",
        "IconLayers",
        "IconPin",
        "IconShield",
        "IconSpark",
        "IconSwords",
    ];

    public static readonly IReadOnlyList<string> AllowedTones =
    [
        "default",
        "muted",
        "accent",
        "ready",
        "warning",
        "error",
    ];

    public static readonly IReadOnlyList<string> AllowedCompanionLayouts =
    [
        "statusRow",
        "keyValueGrid",
        "bulletList",
    ];

    public static readonly IReadOnlyList<string> AllowedStateFieldTypes =
    [
        "string",
        "int",
        "bool",
        "counter",
        "recentList",
    ];

    public static readonly IReadOnlyList<string> AllowedBindings =
    [
        "state.connected",
        "clipboard.lastLabel",
        "clipboard.lastDetail",
        "clipboard.stagedCount",
        "pack.name",
        "pack.version",
        "profile.displayName",
    ];

    public static readonly IReadOnlyList<string> ReservedProfileKeys =
        ["poe2", "general", "souls", "crpg", "coop"];

    public static readonly IReadOnlyList<string> LogicalRootTokens =
    [
        "%LOCALAPPDATA%",
        "%APPDATA%",
        "%USERPROFILE%",
        "%DOCUMENTS%",
        "%SAVEDGAMES%",
        "%PROGRAMDATA%",
        "{STEAM_COMMON}",
    ];

    public static readonly IReadOnlyList<string> ReservedPromptTagPrefixes =
    [
        "[GAME PACK RULES",
        "[/GAME PACK RULES",
        "<<<",
        ">>>",
    ];

    private static readonly HashSet<string> IconKeySet = new(AllowedIconKeys, StringComparer.Ordinal);

    private static readonly HashSet<string> ToneSet = new(AllowedTones, StringComparer.Ordinal);

    private static readonly HashSet<string> LayoutSet =
        new(AllowedCompanionLayouts, StringComparer.Ordinal);

    private static readonly HashSet<string> StateTypeSet =
        new(AllowedStateFieldTypes, StringComparer.Ordinal);

    private static readonly HashSet<string> BindingSet =
        new(AllowedBindings, StringComparer.Ordinal);

    private static readonly HashSet<string> ReservedProfileKeySet =
        new(ReservedProfileKeys, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> PackExtensionSet =
        new(AllowedPackFileExtensions, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> LogExtensionSet =
        new(AllowedLogExtensions, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON",
        "PRN",
        "AUX",
        "NUL",
        "COM1",
        "COM2",
        "COM3",
        "COM4",
        "COM5",
        "COM6",
        "COM7",
        "COM8",
        "COM9",
        "LPT1",
        "LPT2",
        "LPT3",
        "LPT4",
        "LPT5",
        "LPT6",
        "LPT7",
        "LPT8",
        "LPT9",
    };

    private static readonly Regex PackSlugRegex = new(
        @"\A[a-z0-9][a-z0-9_-]{1,31}\z",
        RegexOptions.CultureInvariant);

    private static readonly Regex TagRegex = new(
        @"\A[a-z0-9-]{1,24}\z",
        RegexOptions.CultureInvariant);

    private static readonly Regex SemVerRegex = new(
        @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z",
        RegexOptions.CultureInvariant);

    private static readonly Regex StateKeyRegex = new(
        @"\A[A-Za-z][A-Za-z0-9_]{0,31}\z",
        RegexOptions.CultureInvariant);

    private static readonly Regex RuleIdRegex = new(
        @"\A[a-z0-9][a-z0-9_-]{0,47}\z",
        RegexOptions.CultureInvariant);

    private static readonly Regex CardIdRegex = new(
        @"\A[a-z0-9][a-z0-9_-]{0,39}\z",
        RegexOptions.CultureInvariant);

    private static readonly Regex ClipboardKindRegex = new(
        @"\A[a-z0-9][a-z0-9_-]{0,31}\z",
        RegexOptions.CultureInvariant);

    public static bool IsValidPackSlug(string? value) =>
        value is not null && PackSlugRegex.IsMatch(value);

    public static bool IsReservedProfileKey(string? value) =>
        value is not null && ReservedProfileKeySet.Contains(value);

    public static bool IsValidPackId(string? value)
    {
        if (!IsValidPackSlug(value))
        {
            return false;
        }

        return !IsReservedProfileKey(value) && !IsWindowsReservedName(value);
    }

    public static bool IsValidTag(string? value) =>
        value is not null && TagRegex.IsMatch(value);

    public static bool IsValidSemVer(string? value) =>
        value is not null && SemVerRegex.IsMatch(value);

    public static bool IsValidStateKey(string? value) =>
        value is not null && StateKeyRegex.IsMatch(value);

    public static bool IsValidRuleId(string? value) =>
        value is not null && RuleIdRegex.IsMatch(value);

    public static bool IsValidCompanionCardId(string? value) =>
        value is not null && CardIdRegex.IsMatch(value);

    public static bool IsValidClipboardKind(string? value) =>
        value is not null && ClipboardKindRegex.IsMatch(value);

    public static bool IsAllowedPackExtension(string? extension) =>
        !string.IsNullOrEmpty(extension) && PackExtensionSet.Contains(extension);

    public static bool IsAllowedLogExtension(string? extension) =>
        !string.IsNullOrEmpty(extension) && LogExtensionSet.Contains(extension);

    public static bool IsAllowedIconKey(string? key) =>
        key is not null && IconKeySet.Contains(key);

    public static bool IsAllowedTone(string? tone) =>
        tone is not null && ToneSet.Contains(tone);

    public static bool IsAllowedCompanionLayout(string? layout) =>
        layout is not null && LayoutSet.Contains(layout);

    public static bool IsAllowedStateFieldType(string? type) =>
        type is not null && StateTypeSet.Contains(type);

    public static bool IsFixedBinding(string? binding) =>
        binding is not null && BindingSet.Contains(binding);

    public static bool IsWindowsReservedName(string? segment)
    {
        if (string.IsNullOrEmpty(segment))
        {
            return false;
        }

        string name = segment;
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        if (dot >= 0)
        {
            name = name[..dot];
        }

        name = name.TrimEnd(' ', '.');
        if (name.Length == 0)
        {
            return false;
        }

        return ReservedDeviceNames.Contains(name);
    }
}
