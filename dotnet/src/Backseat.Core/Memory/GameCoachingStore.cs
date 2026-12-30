using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Profiles;
using Backseat.Core.Sessions;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Memory;

/// <summary>
/// Per-game coaching preferences stored in each profile's coaching.md:
/// Spoiler guard, selected Coaching focus tags, and standing Custom
/// instructions. Global Tone and Reply length stay in SOUL.md.
/// </summary>
public sealed record GameCoachingState(
    SoulSpoilerGuard SpoilerGuard,
    IReadOnlyList<string> FocusAreas,
    string CustomInstructions)
{
    public static GameCoachingState Default { get; } = new(
        SoulSpoilerGuard.LightHints,
        Array.Empty<string>(),
        "");
}

public sealed record GameCoachingDocument(
    string ProfileKey,
    string Path,
    string Content,
    GameCoachingState State,
    long LastWriteTicks,
    long SizeBytes,
    bool Exists,
    bool IsDefault,
    bool UsedLegacyFallback);

public sealed record GameCoachingSnapshot(bool Exists, string? Content);

public static class GameCoachingCodec
{
    public const string BaseDocument = "# Coaching Settings\n\n## Spoilers & Coaching Style\n";

    private static readonly Lazy<string> DefaultTemplateLazy = new(
        () => Normalize(Apply(BaseDocument, GameCoachingState.Default)));

    public static string DefaultTemplate => DefaultTemplateLazy.Value;

    public static GameCoachingState Parse(string? markdown)
    {
        SoulStyleState parsed = SoulStyleCodec.Parse(markdown);
        return new GameCoachingState(
            parsed.SpoilerGuard,
            parsed.FocusAreas,
            parsed.CustomInstructions);
    }

    public static string Apply(string? existingMarkdown, GameCoachingState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        string source = string.IsNullOrWhiteSpace(existingMarkdown)
            ? BaseDocument
            : existingMarkdown!;
        var soulState = new SoulStyleState(
            SoulTone.Custom,
            SoulReplyLength.Custom,
            state.SpoilerGuard,
            state.FocusAreas,
            state.CustomInstructions);
        return SoulStyleCodec.Apply(source, soulState, writeImplicitDefaultSpoiler: true);
    }

    public static string Normalize(string content) =>
        content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    public static string SpoilerGuardLabel(SoulSpoilerGuard guard) => guard switch
    {
        SoulSpoilerGuard.NoSpoilers => "No spoilers",
        SoulSpoilerGuard.LightHints => "Light hints",
        SoulSpoilerGuard.FullInfo => "Full info",
        _ => "Custom spoilers",
    };

    public static string SpoilerGuardDescription(SoulSpoilerGuard guard) => guard switch
    {
        SoulSpoilerGuard.NoSpoilers => "never reveal upcoming story, quests, zones, or boss mechanics unless explicitly asked",
        SoulSpoilerGuard.LightHints => "give gentle nudges without spoiling major story beats or boss surprises",
        SoulSpoilerGuard.FullInfo => "share complete mechanic, quest, boss, and progression details freely",
        _ => "follow the player's custom spoiler preference",
    };

    public static string FormatSummary(GameCoachingState state, bool hasUnsavedChanges = false)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (hasUnsavedChanges)
        {
            return "Unsaved changes";
        }

        IReadOnlyList<string> focus = FilterFocusAreas(
            state.FocusAreas,
            state.FocusAreas);
        string focusLabel = focus.Count == 0 ? "No focus selected" : string.Join(", ", focus);
        return $"{SpoilerGuardLabel(state.SpoilerGuard)} \u00B7 {focusLabel}";
    }

    public static IReadOnlyList<string> NormalizeFocusAreasForProfile(
        IReadOnlyList<string>? areas,
        IReadOnlyList<string> allowedOptions,
        string fieldName = "focus_areas")
    {
        var result = new List<string>();
        if (areas is null || areas.Count == 0)
        {
            return result;
        }

        foreach (string area in areas)
        {
            if (string.IsNullOrWhiteSpace(area))
            {
                if (allowedOptions.Count == 0)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        $"{fieldName}: this game does not define coaching focus options");
                }

                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"{fieldName}: focus area must be non-empty; allowed: {string.Join(", ", allowedOptions)}");
            }

            string? matched = MatchOption(area.Trim(), allowedOptions);
            if (matched is null)
            {
                if (allowedOptions.Count == 0)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        $"{fieldName}: this game does not define coaching focus options");
                }

                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"{fieldName}: unknown focus area '{area.Trim()}'; allowed: {string.Join(", ", allowedOptions)}");
            }

            if (!ContainsIgnoreCase(result, matched))
            {
                result.Add(matched);
            }
        }

        return result;
    }

    public static IReadOnlyList<string> FilterFocusAreas(
        IReadOnlyList<string>? areas,
        IReadOnlyList<string> allowedOptions)
    {
        var result = new List<string>();
        if (areas is null || areas.Count == 0 || allowedOptions.Count == 0)
        {
            return result;
        }

        foreach (string area in areas)
        {
            if (string.IsNullOrWhiteSpace(area))
            {
                continue;
            }

            string? matched = MatchOption(area.Trim(), allowedOptions);
            if (matched is not null && !ContainsIgnoreCase(result, matched))
            {
                result.Add(matched);
            }
        }

        return result;
    }

    private static string? MatchOption(string value, IReadOnlyList<string> allowedOptions)
    {
        foreach (string option in allowedOptions)
        {
            if (string.Equals(option, value, StringComparison.OrdinalIgnoreCase))
            {
                return option;
            }
        }

        string? canonical = CanonicalKnownFocusArea(value);
        if (canonical is not null)
        {
            foreach (string option in allowedOptions)
            {
                if (string.Equals(option, canonical, StringComparison.OrdinalIgnoreCase))
                {
                    return option;
                }
            }
        }

        return null;
    }

    private static string? CanonicalKnownFocusArea(string value)
    {
        foreach (string known in SoulStyleCodec.KnownFocusAreas)
        {
            if (string.Equals(known, value, StringComparison.OrdinalIgnoreCase))
            {
                return known;
            }
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "builds_and_gear" or "builds and gear" => "Builds & Gear",
            "boss_mechanics" or "boss mechanics" => "Boss Mechanics",
            "economy_and_crafting" or "economy and crafting" => "Economy & Crafting",
            "story_and_quests" or "story and quests" => "Story & Quests",
            _ => null,
        };
    }

    private static bool ContainsIgnoreCase(List<string> items, string value)
    {
        foreach (string item in items)
        {
            if (string.Equals(item, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Owner-controlled per-profile coaching.md storage confined beneath
/// &lt;memoryRoot&gt;/&lt;safe-key&gt;/coaching.md. Reads fall back cleanly to
/// legacy global SOUL.md coaching fields when a profile has no coaching file;
/// every save writes strictly to that profile's file.
/// </summary>
public sealed class GameCoachingStore
{
    public const string FileName = "coaching.md";
    public const int MaxBytes = 16 * 1024;

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly object _lock = new();
    private readonly IAtomicFileStore _fileStore;
    private readonly ILogger _logger;
    private readonly string _memoryRoot;
    private readonly SoulStore? _legacySoulStore;
    private readonly Func<string, string?, IReadOnlyList<string>>? _focusOptionsProvider;
    private readonly Func<string, FileAttributes> _getAttributes;

    public GameCoachingStore(
        string memoryRoot,
        IAtomicFileStore? fileStore = null,
        ILogger? logger = null,
        SoulStore? legacySoulStore = null,
        Func<string, string?, IReadOnlyList<string>>? focusOptionsProvider = null,
        Func<string, FileAttributes>? getAttributes = null)
    {
        if (string.IsNullOrWhiteSpace(memoryRoot))
        {
            throw new ArgumentException("Memory root is required.", nameof(memoryRoot));
        }

        _memoryRoot = Path.GetFullPath(memoryRoot);
        _fileStore = fileStore ?? new AtomicFileStore();
        _logger = logger ?? NullLogger.Instance;
        _legacySoulStore = legacySoulStore;
        _focusOptionsProvider = focusOptionsProvider;
        _getAttributes = getAttributes ?? File.GetAttributes;
    }

    public string MemoryRoot => _memoryRoot;

    public event Action<GameCoachingDocument>? CoachingChanged;

    public string GetPath(string profileKey)
    {
        string safeKey = ChatSessionPath.SafeProfileKey(profileKey);
        string profileDirectory = Path.GetFullPath(Path.Combine(_memoryRoot, safeKey));
        string candidate = Path.GetFullPath(Path.Combine(profileDirectory, FileName));
        string prefix = _memoryRoot
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(prefix, PathComparison))
        {
            throw Normalization.ValidationError(
                "profileKey",
                $"{FileName} path escapes the memory root: {safeKey}");
        }

        EnsureSafePathChain(candidate);
        return candidate;
    }

    public IReadOnlyList<string> GetFocusOptions(
        string profileKey,
        string? displayName = null,
        string? memorySchema = null)
    {
        if (_focusOptionsProvider is not null)
        {
            try
            {
                IReadOnlyList<string>? provided = _focusOptionsProvider(profileKey, displayName);
                if (provided is not null)
                {
                    return NormalizeOptions(provided);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(
                    ex,
                    "Could not resolve coaching focus options for profile '{ProfileKey}'",
                    profileKey);
            }
        }

        return GameCoachingFocusCatalog.Resolve(profileKey, displayName, memorySchema);
    }

    public GameCoachingDocument Read(
        string profileKey,
        string? displayName = null,
        string? memorySchema = null,
        IReadOnlyList<string>? focusOptions = null)
    {
        return ReadCore(profileKey, displayName, memorySchema, focusOptions, legacySoulContent: null);
    }

    public GameCoachingState ReadState(
        string profileKey,
        string? displayName = null,
        string? memorySchema = null,
        IReadOnlyList<string>? focusOptions = null,
        string? legacySoulContent = null)
    {
        return ReadCore(
            profileKey,
            displayName,
            memorySchema,
            focusOptions,
            legacySoulContent).State;
    }

    public GameCoachingDocument SaveState(
        string profileKey,
        GameCoachingState state,
        string? displayName = null,
        string? memorySchema = null,
        IReadOnlyList<string>? focusOptions = null,
        bool notify = true)
    {
        ArgumentNullException.ThrowIfNull(state);
        IReadOnlyList<string> allowed = ResolveFocusOptions(
            profileKey,
            displayName,
            memorySchema,
            focusOptions);
        GameCoachingState normalized = NormalizeState(state, allowed);
        GameCoachingDocument document = SaveStateCore(profileKey, normalized, allowed);
        if (notify)
        {
            CoachingChanged?.Invoke(document);
        }

        return document;
    }

    public GameCoachingDocument SaveContent(
        string profileKey,
        string content,
        string? displayName = null,
        string? memorySchema = null,
        IReadOnlyList<string>? focusOptions = null,
        bool notify = true)
    {
        ArgumentNullException.ThrowIfNull(content);
        ValidateRawContent(content);
        IReadOnlyList<string> allowed = ResolveFocusOptions(
            profileKey,
            displayName,
            memorySchema,
            focusOptions);
        GameCoachingState parsed = GameCoachingCodec.Parse(content);
        string custom = NormalizeCustomInstructions(parsed.CustomInstructions);
        IReadOnlyList<string> focus = GameCoachingCodec.NormalizeFocusAreasForProfile(
            parsed.FocusAreas,
            allowed,
            "coaching_focus");
        var normalized = new GameCoachingState(
            parsed.SpoilerGuard,
            focus,
            custom);
        string path = GetPath(profileKey);
        GameCoachingDocument document;
        lock (_lock)
        {
            WriteContentLocked(path, content);
            document = BuildDocument(profileKey, path, content, normalized, exists: true);
        }

        if (notify)
        {
            CoachingChanged?.Invoke(document);
        }

        return document;
    }

    public GameCoachingDocument ResetToDefault(
        string profileKey,
        string? displayName = null,
        string? memorySchema = null,
        IReadOnlyList<string>? focusOptions = null,
        bool notify = true)
    {
        return SaveContent(
            profileKey,
            GameCoachingCodec.DefaultTemplate,
            displayName,
            memorySchema,
            focusOptions,
            notify);
    }

    public GameCoachingSnapshot CaptureSnapshot(string profileKey)
    {
        string path = GetPath(profileKey);
        lock (_lock)
        {
            if (!File.Exists(path))
            {
                return new GameCoachingSnapshot(Exists: false, Content: null);
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                string content = StrictUtf8.GetString(bytes);
                if (content.Length > 0 && content[0] == '\uFEFF')
                {
                    content = content[1..];
                }

                return new GameCoachingSnapshot(Exists: true, Content: content);
            }
            catch (Exception ex) when (IsFileAccessException(ex) || ex is DecoderFallbackException)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not read {FileName}: {ex.Message}");
            }
        }
    }

    public void RestoreSnapshot(string profileKey, bool existed, string? content)
    {
        string path = GetPath(profileKey);
        lock (_lock)
        {
            try
            {
                if (existed)
                {
                    if (content is null)
                    {
                        throw new MemoryOpError(
                            MemoryErrorCodes.IoError,
                            $"Could not restore {FileName}: missing snapshot content");
                    }

                    WriteContentLocked(path, content);
                }
                else if (File.Exists(path))
                {
                    EnsureSafePathChain(path);
                    File.Delete(path);
                }
            }
            catch (MemoryOpError)
            {
                throw;
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not restore {FileName}: {ex.Message}");
            }
        }
    }

    internal GameCoachingDocument SaveStateCore(
        string profileKey,
        GameCoachingState state,
        IReadOnlyList<string> allowedFocusOptions)
    {
        string custom = NormalizeCustomInstructions(state.CustomInstructions);
        IReadOnlyList<string> focus = GameCoachingCodec.NormalizeFocusAreasForProfile(
            state.FocusAreas,
            allowedFocusOptions,
            "coaching_focus");
        var normalized = new GameCoachingState(
            state.SpoilerGuard,
            focus,
            custom);
        string path = GetPath(profileKey);
        GameCoachingDocument document;
        lock (_lock)
        {
            string? existingContent = ReadExistingContentStrictForSave(path);
            string content = GameCoachingCodec.Apply(existingContent, normalized);
            ValidateRawContent(content);
            WriteContentLocked(path, content);
            document = BuildDocument(profileKey, path, content, normalized, exists: true);
        }

        return document;
    }

    private GameCoachingDocument ReadCore(
        string profileKey,
        string? displayName,
        string? memorySchema,
        IReadOnlyList<string>? focusOptions,
        string? legacySoulContent)
    {
        string path = GetPath(profileKey);
        IReadOnlyList<string> allowed = ResolveFocusOptions(
            profileKey,
            displayName,
            memorySchema,
            focusOptions);
        string? fileContent = null;
        bool exists = false;
        lock (_lock)
        {
            if (File.Exists(path))
            {
                fileContent = TryReadExistingContentValue(path);
                exists = fileContent is not null;
            }
        }

        if (exists && fileContent is not null)
        {
            GameCoachingState parsed = GameCoachingCodec.Parse(fileContent);
            IReadOnlyList<string> focus = GameCoachingCodec.FilterFocusAreas(
                parsed.FocusAreas,
                allowed);
            var state = new GameCoachingState(
                parsed.SpoilerGuard,
                focus,
                parsed.CustomInstructions);
            bool isDefault = string.Equals(
                GameCoachingCodec.Normalize(fileContent).Trim(),
                GameCoachingCodec.DefaultTemplate.Trim(),
                StringComparison.Ordinal);
            return BuildDocument(profileKey, path, fileContent, state, exists: true, isDefault);
        }

        string? legacy = legacySoulContent;
        if (legacy is null && _legacySoulStore is not null)
        {
            try
            {
                legacy = _legacySoulStore.Read().Content;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(
                    ex,
                    "Could not read legacy SOUL.md for profile '{ProfileKey}'",
                    profileKey);
            }
        }

        bool hasLegacyFields = HasExplicitLegacyCoachingFields(legacy);
        GameCoachingState legacyState = hasLegacyFields
            ? GameCoachingCodec.Parse(legacy)
            : GameCoachingState.Default;
        IReadOnlyList<string> legacyFocus = GameCoachingCodec.FilterFocusAreas(
            legacyState.FocusAreas,
            allowed);
        var fallbackState = new GameCoachingState(
            legacyState.SpoilerGuard,
            legacyFocus,
            legacyState.CustomInstructions);
        string content = hasLegacyFields
            ? GameCoachingCodec.Normalize(GameCoachingCodec.Apply(GameCoachingCodec.BaseDocument, fallbackState))
            : GameCoachingCodec.DefaultTemplate;
        return BuildDocument(
            profileKey,
            path,
            content,
            fallbackState,
            exists: false,
            isDefault: !hasLegacyFields,
            usedLegacyFallback: hasLegacyFields);
    }

    private GameCoachingState NormalizeState(
        GameCoachingState state,
        IReadOnlyList<string> allowedOptions)
    {
        string custom = NormalizeCustomInstructions(state.CustomInstructions);
        IReadOnlyList<string> focus = GameCoachingCodec.NormalizeFocusAreasForProfile(
            state.FocusAreas,
            allowedOptions,
            "coaching_focus");
        return new GameCoachingState(
            state.SpoilerGuard,
            focus,
            custom);
    }

    private static string NormalizeCustomInstructions(string? raw)
    {
        return MemoryGuardrails.ValidateCustomInstructionsText(
            raw ?? "",
            "custom_instructions",
            SoulStore.MaxCustomInstructionsTotalChars);
    }

    private IReadOnlyList<string> ResolveFocusOptions(
        string profileKey,
        string? displayName,
        string? memorySchema,
        IReadOnlyList<string>? focusOptions)
    {
        return focusOptions is not null
            ? NormalizeOptions(focusOptions)
            : GetFocusOptions(profileKey, displayName, memorySchema);
    }

    private static IReadOnlyList<string> NormalizeOptions(IEnumerable<string> options)
    {
        var result = new List<string>();
        foreach (string raw in options)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string value = raw.Trim();
            bool duplicate = false;
            foreach (string existing in result)
            {
                if (string.Equals(existing, value, StringComparison.OrdinalIgnoreCase))
                {
                    duplicate = true;
                    break;
                }
            }

            if (!duplicate)
            {
                result.Add(value);
            }
        }

        return result;
    }

    private static bool HasExplicitLegacyCoachingFields(string? soulMarkdown)
    {
        if (string.IsNullOrWhiteSpace(soulMarkdown))
        {
            return false;
        }

        string text = soulMarkdown!;
        return text.Contains("- Spoiler guard:", StringComparison.OrdinalIgnoreCase)
            || text.Contains("- Coaching focus:", StringComparison.OrdinalIgnoreCase)
            || text.Contains("- Focus areas:", StringComparison.OrdinalIgnoreCase)
            || text.Contains("- Focus area:", StringComparison.OrdinalIgnoreCase)
            || text.Contains("- Focus:", StringComparison.OrdinalIgnoreCase)
            || text.Contains("## Custom Instructions", StringComparison.OrdinalIgnoreCase);
    }

    private static void ValidateRawContent(string content)
    {
        if (content.Contains('\0', StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{FileName} must not contain null bytes");
        }

        if (content.Contains('\u2014', StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{FileName} must not contain em dashes");
        }

        int bytes = Encoding.UTF8.GetByteCount(content);
        if (bytes > MaxBytes)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{FileName} must be at most {MaxBytes} bytes");
        }
    }

    private void WriteContentLocked(string path, string content)
    {
        EnsureSafePathChain(path);
        try
        {
            if (_fileStore is AtomicFileStore atomic)
            {
                atomic.WriteText(
                    path,
                    content,
                    verifyTempPath: tempPath =>
                    {
                        EnsureSafePathChain(tempPath);
                        EnsureSafePathChain(path);
                    });
            }
            else
            {
                _fileStore.WriteText(path, content);
            }
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Could not write {FileName}: {ex.Message}");
        }
    }

    private string? ReadExistingContentStrictForSave(string path)
    {
        bool exists;
        try
        {
            exists = File.Exists(path);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Could not verify existing {FileName}: {ex.Message}");
        }

        if (!exists)
        {
            return null;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            string content = StrictUtf8.GetString(bytes);
            if (content.Length > 0 && content[0] == '\uFEFF')
            {
                content = content[1..];
            }

            return content;
        }
        catch (Exception ex) when (IsFileAccessException(ex) || ex is DecoderFallbackException)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Could not read existing {FileName} before saving: {ex.Message}");
        }
    }

    private string? TryReadExistingContentValue(string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            string content = StrictUtf8.GetString(bytes);
            if (content.Length > 0 && content[0] == '\uFEFF')
            {
                content = content[1..];
            }

            return content;
        }
        catch (Exception ex) when (IsFileAccessException(ex) || ex is DecoderFallbackException)
        {
            _logger.LogWarning("Could not read {FileName}: {Reason}", FileName, ex.Message);
            return null;
        }
    }

    private static GameCoachingDocument BuildDocument(
        string profileKey,
        string path,
        string content,
        GameCoachingState state,
        bool exists,
        bool isDefault = false,
        bool usedLegacyFallback = false)
    {
        (long MtimeTicks, long Size)? stat = exists ? FileStat(path) : null;
        long lastWriteTicks = stat?.MtimeTicks ?? 0;
        long sizeBytes = stat?.Size ?? Encoding.UTF8.GetByteCount(content);
        return new GameCoachingDocument(
            profileKey,
            path,
            content,
            state,
            lastWriteTicks,
            sizeBytes,
            exists,
            isDefault,
            usedLegacyFallback);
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

    private void EnsureSafePathChain(string path)
    {
        string normalized = Path.GetFullPath(path);
        string current = Path.TrimEndingDirectorySeparator(normalized);
        while (!string.IsNullOrEmpty(current))
        {
            try
            {
                FileAttributes attributes = _getAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw Normalization.ValidationError(
                        "profileKey",
                        $"{FileName} path must not traverse symlinks or reparse points: {current}");
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Missing entries are safe; keep checking every ancestor.
            }
            catch (MemoryOpError)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw Normalization.ValidationError(
                    "profileKey",
                    $"could not verify {FileName} path is not a reparse point: {current}");
            }

            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent)
                || string.Equals(parent, current, StringComparison.Ordinal))
            {
                break;
            }

            current = Path.TrimEndingDirectorySeparator(parent);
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
