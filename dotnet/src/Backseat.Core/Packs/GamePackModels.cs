using System.Text.Json;
using System.Text.Json.Serialization;

namespace Backseat.Core.Packs;

public static class GamePackSourceKinds
{
    public const string Zip = "zip";

    public const string Folder = "folder";
}

public static class GamePackValidationCodes
{
    public const string InvalidJson = "invalid_json";

    public const string InvalidManifest = "invalid_manifest";

    public const string ScriptsNotSupported = "scripts_not_supported";

    public const string UnsupportedSchemaVersion = "unsupported_schema_version";

    public const string UnknownProperty = "unknown_property";

    public const string InvalidField = "invalid_field";

    public const string ReservedId = "reserved_id";

    public const string CapabilityMismatch = "capability_mismatch";

    public const string UnsafeRegex = "unsafe_regex";

    public const string UnsafePath = "unsafe_path";

    public const string UnsafeUrl = "unsafe_url";

    public const string PromptHygiene = "prompt_hygiene";

    public const string UnsupportedAppVersion = "unsupported_app_version";

    public const string DuplicateProperty = "duplicate_property";

    public const string DisallowedFile = "disallowed_file";

    public const string MissingManifest = "missing_manifest";

    public const string MissingPrompt = "missing_prompt";

    public const string FileTooLarge = "file_too_large";

    public const string PackTooLarge = "pack_too_large";

    public const string InvalidEncoding = "invalid_encoding";

    public const string UnsafeArchivePath = "unsafe_archive_path";

    public const string InvalidArchive = "invalid_archive";

    public const string TooManyFiles = "too_many_files";

    public const string SourceNotFound = "source_not_found";

    public const string IoError = "io_error";
}

public static class GamePackJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

/// <summary>
/// Declarative Game Pack manifest (pack.json schemaVersion 1). Every user-facing
/// field is validated by <see cref="GamePackValidator"/> before a pack may be
/// previewed or installed.
/// </summary>
public sealed class GamePackManifest
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = GamePackLimits.SupportedSchemaVersion;

    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("version")]
    public string Version { get; set; } = "";

    [JsonPropertyName("author")]
    public string Author { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    [JsonPropertyName("tags")]
    public IReadOnlyList<string> Tags { get; set; } = [];

    [JsonPropertyName("gameAliases")]
    public IReadOnlyList<string> GameAliases { get; set; } = [];

    [JsonPropertyName("minBackseatVersion")]
    public string MinBackseatVersion { get; set; } = GamePackLimits.DefaultBackseatVersion;

    [JsonPropertyName("repository")]
    public string Repository { get; set; } = "";

    [JsonPropertyName("homepage")]
    public string Homepage { get; set; } = "";

    [JsonPropertyName("license")]
    public string License { get; set; } = "";

    [JsonPropertyName("icon")]
    public string Icon { get; set; } = GamePackLimits.DefaultIconKey;

    [JsonPropertyName("promptFile")]
    public string PromptFile { get; set; } = GamePackLimits.DefaultPromptFile;

    [JsonPropertyName("whisperPrompt")]
    public string WhisperPrompt { get; set; } = "";

    [JsonPropertyName("starterPrompts")]
    public IReadOnlyList<string> StarterPrompts { get; set; } = [];

    [JsonPropertyName("coachingFocusOptions")]
    public IReadOnlyList<string> CoachingFocusOptions { get; set; } = [];

    [JsonPropertyName("trustedSites")]
    public IReadOnlyList<PackTrustedSite> TrustedSites { get; set; } = [];

    [JsonPropertyName("buildGuideHint")]
    public string BuildGuideHint { get; set; } = "";

    [JsonPropertyName("capabilities")]
    public PackCapabilities Capabilities { get; set; } = new();

    [JsonPropertyName("logWatcher")]
    public LogWatcherSpec? LogWatcher { get; set; }

    [JsonPropertyName("clipboardMatcher")]
    public ClipboardMatcherSpec? ClipboardMatcher { get; set; }

    [JsonPropertyName("companionCards")]
    public IReadOnlyList<CompanionCardSpec> CompanionCards { get; set; } = [];

    [JsonPropertyName("registry")]
    public PackRegistryMeta? Registry { get; set; }
}

public sealed class PackTrustedSite
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = "";

    [JsonPropertyName("label")]
    public string Label { get; set; } = "";
}

public sealed class PackCapabilities
{
    [JsonPropertyName("readsGameLog")]
    public bool ReadsGameLog { get; set; }

    [JsonPropertyName("watchesClipboard")]
    public bool WatchesClipboard { get; set; }
}

public sealed class LogWatcherSpec
{
    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = "";

    [JsonPropertyName("encoding")]
    public string Encoding { get; set; } = "utf-8";

    [JsonPropertyName("tailBytes")]
    public int TailBytes { get; set; } = 262144;

    [JsonPropertyName("pollIntervalSeconds")]
    public double PollIntervalSeconds { get; set; } = 2.0;

    [JsonPropertyName("candidatePaths")]
    public IReadOnlyList<string> CandidatePaths { get; set; } = [];

    [JsonPropertyName("stateSchema")]
    public Dictionary<string, LogStateFieldSpec> StateSchema { get; set; } = new(StringComparer.Ordinal);

    [JsonPropertyName("rules")]
    public IReadOnlyList<LogRuleSpec> Rules { get; set; } = [];

    [JsonPropertyName("contextSummary")]
    public LogContextSummarySpec? ContextSummary { get; set; }
}

public sealed class LogStateFieldSpec
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "";

    [JsonPropertyName("label")]
    public string Label { get; set; } = "";
}

public sealed class LogRuleSpec
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("pattern")]
    public string Pattern { get; set; } = "";

    [JsonPropertyName("ignoreCase")]
    public bool IgnoreCase { get; set; }

    [JsonPropertyName("reset")]
    public bool Reset { get; set; }

    [JsonPropertyName("sets")]
    public Dictionary<string, string> Sets { get; set; } = new(StringComparer.Ordinal);
}

public sealed class LogContextSummarySpec
{
    [JsonPropertyName("header")]
    public string Header { get; set; } = "";

    [JsonPropertyName("fields")]
    public IReadOnlyList<LogContextFieldSpec> Fields { get; set; } = [];
}

public sealed class LogContextFieldSpec
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = "";

    [JsonPropertyName("label")]
    public string Label { get; set; } = "";
}

public sealed class ClipboardMatcherSpec
{
    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = "";

    [JsonPropertyName("maxBytes")]
    public int MaxBytes { get; set; } = GamePackLimits.MaxClipboardBytes;

    [JsonPropertyName("rules")]
    public IReadOnlyList<ClipboardRuleSpec> Rules { get; set; } = [];
}

public sealed class ClipboardRuleSpec
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    [JsonPropertyName("startsWith")]
    public string StartsWith { get; set; } = "";

    [JsonPropertyName("containsAll")]
    public IReadOnlyList<string> ContainsAll { get; set; } = [];

    [JsonPropertyName("pattern")]
    public string Pattern { get; set; } = "";

    [JsonPropertyName("minLength")]
    public int? MinLength { get; set; }

    [JsonPropertyName("maxLength")]
    public int? MaxLength { get; set; }

    [JsonPropertyName("labelTemplate")]
    public string LabelTemplate { get; set; } = "";

    [JsonPropertyName("detailTemplate")]
    public string DetailTemplate { get; set; } = "";

    [JsonPropertyName("llmPrefix")]
    public string LlmPrefix { get; set; } = "";
}

public sealed class CompanionCardSpec
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("icon")]
    public string Icon { get; set; } = GamePackLimits.DefaultIconKey;

    [JsonPropertyName("layout")]
    public string Layout { get; set; } = "";

    [JsonPropertyName("showInOverview")]
    public bool ShowInOverview { get; set; }

    [JsonPropertyName("overviewSubtitleTemplate")]
    public string OverviewSubtitleTemplate { get; set; } = "";

    [JsonPropertyName("emptyText")]
    public string EmptyText { get; set; } = "";

    [JsonPropertyName("rows")]
    public IReadOnlyList<CompanionCardRowSpec> Rows { get; set; } = [];

    [JsonPropertyName("items")]
    public IReadOnlyList<string> Items { get; set; } = [];
}

public sealed class CompanionCardRowSpec
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("bind")]
    public string Bind { get; set; } = "";

    [JsonPropertyName("fallback")]
    public string Fallback { get; set; } = "";

    [JsonPropertyName("tone")]
    public string Tone { get; set; } = "default";
}

/// <summary>
/// Reserved Phase 2 gallery metadata embedded in a pack manifest. Validated for
/// shape only and ignored at runtime in Phase 1.
/// </summary>
public sealed class PackRegistryMeta
{
    [JsonPropertyName("registryId")]
    public string RegistryId { get; set; } = "";

    [JsonPropertyName("downloadUrl")]
    public string DownloadUrl { get; set; } = "";

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = "";
}

/// <summary>Local install metadata stored in profiles/packs/&lt;id&gt;/.installed.json.</summary>
public sealed record PackInstallMetadata
{
    [JsonPropertyName("installedAtUtc")]
    public DateTimeOffset InstalledAtUtc { get; init; }

    [JsonPropertyName("sourceKind")]
    public string SourceKind { get; init; } = "";

    [JsonPropertyName("sha256")]
    public string Sha256 { get; init; } = "";

    [JsonPropertyName("clipboardAutoStageEnabled")]
    public bool ClipboardAutoStageEnabled { get; init; }

    [JsonPropertyName("manualLogPath")]
    public string ManualLogPath { get; init; } = "";
}

public sealed record InstalledGamePack
{
    public string PackId { get; init; } = "";

    public string InstallDirectory { get; init; } = "";

    public GamePackManifest Manifest { get; init; } = new();

    public PackInstallMetadata Metadata { get; init; } = new();
}

public sealed record GamePackInstallPreview
{
    public GamePackManifest Manifest { get; init; } = new();

    public string PromptText { get; init; } = "";

    public string SourceKind { get; init; } = "";

    public string Sha256 { get; init; } = "";

    public string ExistingInstalledVersion { get; init; } = "";

    public bool IsUpdate { get; init; }

    public bool IsDowngrade { get; init; }

    public IReadOnlyList<string> CapabilitiesSummary { get; init; } = [];

    public IReadOnlyList<string> ResolvedLogCandidates { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record GamePackValidationError
{
    public GamePackValidationError()
    {
    }

    public GamePackValidationError(string code, string field, string message)
    {
        Code = code ?? "";
        Field = field ?? "";
        Message = message ?? "";
    }

    public string Code { get; init; } = "";

    public string Field { get; init; } = "";

    public string Message { get; init; } = "";
}

public sealed record GamePackValidationResult
{
    public IReadOnlyList<GamePackValidationError> Errors { get; init; } = [];

    public GamePackManifest? Manifest { get; init; }

    public bool IsValid => Errors.Count == 0;

    public static GamePackValidationResult Success(GamePackManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return new GamePackValidationResult { Manifest = manifest };
    }

    public static GamePackValidationResult Failure(IEnumerable<GamePackValidationError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return new GamePackValidationResult { Errors = [.. errors] };
    }

    public static GamePackValidationResult Failure(string code, string field, string message) =>
        new() { Errors = [new GamePackValidationError(code, field, message)] };
}

public sealed record GamePackImportResult
{
    public GamePackInstallPreview? Preview { get; init; }

    public InstalledGamePack? Installed { get; init; }

    public IReadOnlyList<GamePackValidationError> Errors { get; init; } = [];

    public bool IsValid => Errors.Count == 0;
}

public sealed class GamePackImportException : Exception
{
    public GamePackImportException(IReadOnlyList<GamePackValidationError> errors)
        : this(errors, BuildMessage(errors))
    {
    }

    public GamePackImportException(IReadOnlyList<GamePackValidationError> errors, string? message)
        : base(message ?? BuildMessage(errors))
    {
        Errors = errors ?? [];
    }

    public IReadOnlyList<GamePackValidationError> Errors { get; }

    private static string BuildMessage(IReadOnlyList<GamePackValidationError>? errors)
    {
        if (errors is null || errors.Count == 0)
        {
            return "Game pack import failed.";
        }

        return string.Join(
            "; ",
            errors.Select(error => string.IsNullOrEmpty(error.Field)
                ? error.Message
                : $"{error.Field}: {error.Message}"));
    }
}

/// <summary>
/// Live runtime state for a pack-backed profile, published by Wave 2 log and
/// clipboard runtimes and consumed by Wave 3 Companion status cards.
/// </summary>
public sealed record PackLiveState
{
    public string PackId { get; init; } = "";

    public string PackName { get; init; } = "";

    public bool IsLogConnected { get; init; }

    public string ResolvedLogPath { get; init; } = "";

    public string ContextSummary { get; init; } = "";

    public IReadOnlyDictionary<string, string> State { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public string LastClipboardLabel { get; init; } = "";

    public string LastClipboardDetail { get; init; } = "";

    public int ClipboardStagedCount { get; init; }

    public DateTimeOffset UpdatedAtUtc { get; init; }

    public string GetValue(string key, string fallback = "")
    {
        if (string.IsNullOrEmpty(key))
        {
            return fallback;
        }

        return State.TryGetValue(key, out string? value) && value is not null ? value : fallback;
    }
}

/// <summary>Result of matching clipboard text against a pack clipboard rule.</summary>
public sealed record PackClipboardMatch
{
    public string RuleId { get; init; } = "";

    public string Kind { get; init; } = "";

    public string Label { get; init; } = "";

    public string Detail { get; init; } = "";

    public string LlmPrefix { get; init; } = "";

    public string Text { get; init; } = "";
}
