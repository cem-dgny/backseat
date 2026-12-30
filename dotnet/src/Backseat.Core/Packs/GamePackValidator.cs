using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Backseat.Core.Memory;

namespace Backseat.Core.Packs;

/// <summary>
/// Strict validator for declarative Game Pack manifests (pack.json v1) and
/// prompt files. Enforces schema shape, allowlists, capability consistency,
/// anti-ReDoS regex limits, URL safety, and prompt-injection hygiene.
/// </summary>
public sealed class GamePackValidator
{
    public const string ScriptsPhase3Message =
        "This pack uses custom scripts, which requires Jint parser support (coming in Phase 3). "
        + "Only declarative Game Packs are supported in this version of Backseat.";

    private static readonly char[] InvalidFileNameChars = ['<', '>', '"', '|', '?', '*', ':', '\\'];

    private static readonly string[] CapabilitiesProperties = ["readsGameLog", "watchesClipboard"];

    private static readonly string[] LogWatcherProperties =
    [
        "displayName",
        "encoding",
        "tailBytes",
        "pollIntervalSeconds",
        "candidatePaths",
        "stateSchema",
        "rules",
        "contextSummary",
    ];

    private static readonly string[] LogRuleProperties = ["id", "pattern", "ignoreCase", "reset", "sets"];

    private static readonly string[] StateFieldProperties = ["type", "label"];

    private static readonly string[] ContextSummaryProperties = ["header", "fields"];

    private static readonly string[] ContextFieldProperties = ["key", "label"];

    private static readonly string[] ClipboardMatcherProperties = ["displayName", "maxBytes", "rules"];

    private static readonly string[] ClipboardRuleProperties =
    [
        "id",
        "kind",
        "startsWith",
        "containsAll",
        "pattern",
        "minLength",
        "maxLength",
        "labelTemplate",
        "detailTemplate",
        "llmPrefix",
    ];

    private static readonly string[] CompanionCardProperties =
    [
        "id",
        "title",
        "icon",
        "layout",
        "showInOverview",
        "overviewSubtitleTemplate",
        "emptyText",
        "rows",
        "items",
    ];

    private static readonly string[] CompanionRowProperties = ["label", "bind", "fallback", "tone"];

    private static readonly string[] TrustedSiteProperties = ["url", "label"];

    private readonly SafePackPathResolver _pathResolver;
    private readonly string _currentAppVersion;

    public GamePackValidator(
        SafePackPathResolver? pathResolver = null,
        string? currentAppVersion = null)
    {
        _pathResolver = pathResolver ?? new SafePackPathResolver();
        string version = string.IsNullOrWhiteSpace(currentAppVersion)
            ? GamePackLimits.DefaultBackseatVersion
            : currentAppVersion.Trim();
        if (!GamePackLimits.IsValidSemVer(version))
        {
            throw new ArgumentException(
                $"Current app version '{currentAppVersion}' must be a valid SemVer string.",
                nameof(currentAppVersion));
        }

        _currentAppVersion = version;
    }

    public string CurrentAppVersion => _currentAppVersion;

    public SafePackPathResolver PathResolver => _pathResolver;

    public GamePackValidationResult Validate(
        string? packJsonText,
        string? promptText = null,
        string promptFieldName = GamePackLimits.DefaultPromptFile)
    {
        var ctx = new ValidationContext();
        if (packJsonText is null)
        {
            ctx.Add(GamePackValidationCodes.InvalidManifest, GamePackLimits.ManifestFileName, "manifest text is required");
            return GamePackValidationResult.Failure(ctx.Errors);
        }

        if (Encoding.UTF8.GetByteCount(packJsonText) > GamePackLimits.MaxManifestBytes)
        {
            ctx.Add(
                GamePackValidationCodes.FileTooLarge,
                GamePackLimits.ManifestFileName,
                $"must be at most {GamePackLimits.MaxManifestBytes} bytes");
            return GamePackValidationResult.Failure(ctx.Errors);
        }

        string json = packJsonText.Length > 0 && packJsonText[0] == '\uFEFF'
            ? packJsonText[1..]
            : packJsonText;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidJson,
                GamePackLimits.ManifestFileName,
                $"is not valid JSON: {ex.Message}");
            return GamePackValidationResult.Failure(ctx.Errors);
        }

        GamePackManifest manifest;
        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidManifest,
                    GamePackLimits.ManifestFileName,
                    "must be a JSON object");
                return GamePackValidationResult.Failure(ctx.Errors);
            }

            manifest = ReadManifest(root, ctx);
        }

        if (promptText is not null)
        {
            ValidatePromptInto(promptText, promptFieldName, ctx);
        }

        if (ctx.Errors.Count > 0)
        {
            return GamePackValidationResult.Failure(ctx.Errors);
        }

        return GamePackValidationResult.Success(manifest);
    }

    public GamePackValidationResult ValidatePrompt(
        string? promptText,
        string promptFieldName = GamePackLimits.DefaultPromptFile)
    {
        var ctx = new ValidationContext();
        ValidatePromptInto(promptText, promptFieldName, ctx);
        return ctx.Errors.Count == 0
            ? new GamePackValidationResult()
            : GamePackValidationResult.Failure(ctx.Errors);
    }

    public static bool IsValidSemVer(string? value) => GamePackLimits.IsValidSemVer(value);

    public static int CompareSemVer(string left, string right)
    {
        if (!TryParseSemVer(left, out SemVerParts l) || !TryParseSemVer(right, out SemVerParts r))
        {
            throw new FormatException("Both versions must be valid SemVer strings.");
        }

        int compare = CompareNumericStrings(l.Major, r.Major);
        if (compare != 0)
        {
            return compare;
        }

        compare = CompareNumericStrings(l.Minor, r.Minor);
        if (compare != 0)
        {
            return compare;
        }

        compare = CompareNumericStrings(l.Patch, r.Patch);
        if (compare != 0)
        {
            return compare;
        }

        bool leftPre = l.Prerelease.Length > 0;
        bool rightPre = r.Prerelease.Length > 0;
        if (!leftPre && !rightPre)
        {
            return 0;
        }

        if (!leftPre)
        {
            return 1;
        }

        if (!rightPre)
        {
            return -1;
        }

        string[] leftParts = l.Prerelease.Split('.');
        string[] rightParts = r.Prerelease.Split('.');
        int max = Math.Max(leftParts.Length, rightParts.Length);
        for (int i = 0; i < max; i++)
        {
            if (i >= leftParts.Length)
            {
                return -1;
            }

            if (i >= rightParts.Length)
            {
                return 1;
            }

            string a = leftParts[i];
            string b = rightParts[i];
            bool aNumeric = IsNumericIdentifier(a);
            bool bNumeric = IsNumericIdentifier(b);
            if (aNumeric && bNumeric)
            {
                compare = CompareNumericStrings(a, b);
                if (compare != 0)
                {
                    return compare;
                }
            }
            else if (aNumeric)
            {
                return -1;
            }
            else if (bNumeric)
            {
                return 1;
            }
            else
            {
                compare = string.CompareOrdinal(a, b);
                if (compare != 0)
                {
                    return compare;
                }
            }
        }

        return 0;
    }

    public static bool IsValidHttpsUrl(string? url) => IsValidHttpsUrl(url, out _);

    public static bool IsValidHttpsUrl(string? url, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(url))
        {
            error = "must be an absolute https:// URL";
            return false;
        }

        if (url.Length > GamePackLimits.MaxUrlChars)
        {
            error = $"must be at most {GamePackLimits.MaxUrlChars} characters";
            return false;
        }

        if (!string.Equals(url, url.Trim(), StringComparison.Ordinal))
        {
            error = "must not have leading or trailing whitespace";
            return false;
        }

        foreach (char ch in url)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                error = "must not contain whitespace or control characters";
                return false;
            }
        }

        if (url.Contains('\\', StringComparison.Ordinal))
        {
            error = "must not contain backslashes";
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            error = "must be an absolute https:// URL";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = "must use the https:// scheme";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "must not contain embedded credentials or user info";
            return false;
        }

        string host = uri.DnsSafeHost;
        if (host.Length >= 2 && host[0] == '[' && host[^1] == ']')
        {
            host = host[1..^1];
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            error = "must include a host name";
            return false;
        }

        if (host.Contains('%', StringComparison.Ordinal))
        {
            error = "must not include an IPv6 zone identifier";
            return false;
        }

        if (IPAddress.TryParse(host, out IPAddress? address))
        {
            if (!IsPublicAddress(address))
            {
                error = "must not target a loopback, private, link-local, or reserved IP address";
                return false;
            }

            return true;
        }

        host = host.TrimEnd('.');
        if (host.Length == 0)
        {
            error = "must include a host name";
            return false;
        }

        string lowerHost = host.ToLowerInvariant();
        if (lowerHost == "localhost"
            || lowerHost.EndsWith(".localhost", StringComparison.Ordinal)
            || lowerHost.EndsWith(".local", StringComparison.Ordinal)
            || lowerHost.EndsWith(".internal", StringComparison.Ordinal))
        {
            error = "must not target localhost or a private host name";
            return false;
        }

        if (!host.Contains('.', StringComparison.Ordinal))
        {
            error = "must be a public host name";
            return false;
        }

        return true;
    }

    private GamePackManifest ReadManifest(JsonElement root, ValidationContext ctx)
    {
        var manifest = new GamePackManifest();
        CheckDuplicateProperties(root, "", ctx);

        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, "scripts", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Add(
                    GamePackValidationCodes.ScriptsNotSupported,
                    "scripts",
                    ScriptsPhase3Message);
            }
        }

        if (TryGetProperty(root, "extensions", out JsonElement extensions)
            && extensions.ValueKind != JsonValueKind.Object)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, "extensions", "must be an object");
        }

        if (!TryGetProperty(root, "schemaVersion", out JsonElement schemaVersionElement))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, "schemaVersion", "is required");
        }
        else if (schemaVersionElement.ValueKind != JsonValueKind.Number
            || !schemaVersionElement.TryGetInt32(out int schemaVersion))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, "schemaVersion", "must be an integer");
        }
        else
        {
            manifest.SchemaVersion = schemaVersion;
            if (schemaVersion != GamePackLimits.SupportedSchemaVersion)
            {
                ctx.Add(
                    GamePackValidationCodes.UnsupportedSchemaVersion,
                    "schemaVersion",
                    $"must be {GamePackLimits.SupportedSchemaVersion}; found {schemaVersion}");
            }
        }

        string id = ReadRequiredString(root, "id", "", ctx);
        manifest.Id = id;
        if (id.Length > 0)
        {
            if (!GamePackLimits.IsValidPackSlug(id))
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    "id",
                    "must be a lowercase slug of 2 to 32 characters using lowercase letters, digits, hyphens, or underscores");
            }
            else if (GamePackLimits.IsReservedProfileKey(id) || GamePackLimits.IsWindowsReservedName(id))
            {
                ctx.Add(GamePackValidationCodes.ReservedId, "id", $"'{id}' is a reserved pack id");
            }
        }

        string name = ReadRequiredString(root, "name", "", ctx);
        if (name.Length > 0)
        {
            CheckSingleLineText(name, "name", ctx, 1, GamePackLimits.MaxNameChars);
        }

        manifest.Name = name;

        string version = ReadRequiredString(root, "version", "", ctx);
        manifest.Version = version;
        if (version.Length > 0)
        {
            if (version.Length > GamePackLimits.MaxVersionChars)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    "version",
                    $"must be at most {GamePackLimits.MaxVersionChars} characters");
            }

            if (!GamePackLimits.IsValidSemVer(version))
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    "version",
                    "must be strict SemVer MAJOR.MINOR.PATCH with an optional -prerelease suffix");
            }
        }

        string author = ReadRequiredString(root, "author", "", ctx);
        if (author.Length > 0)
        {
            CheckSingleLineText(author, "author", ctx, 1, GamePackLimits.MaxAuthorChars);
        }

        manifest.Author = author;

        string description = ReadRequiredString(root, "description", "", ctx);
        if (description.Length > 0)
        {
            CheckSingleLineText(description, "description", ctx, 1, GamePackLimits.MaxDescriptionChars);
        }

        manifest.Description = description;

        manifest.Tags = ReadTags(root, ctx);
        manifest.GameAliases = ReadGameAliases(root, ctx);
        manifest.MinBackseatVersion = ReadMinBackseatVersion(root, ctx);
        manifest.Repository = ValidateOptionalUrlField(root, "repository", "", ctx);
        manifest.Homepage = ValidateOptionalUrlField(root, "homepage", "", ctx);

        string license = ReadOptionalString(root, "license", "", ctx, out bool licensePresent);
        if (licensePresent && license.Length > 0)
        {
            CheckSingleLineText(license, "license", ctx, 1, GamePackLimits.MaxLicenseChars);
        }

        manifest.License = license;

        string icon = ReadOptionalString(root, "icon", "", ctx, out bool iconPresent);
        if (!iconPresent || icon.Length == 0)
        {
            icon = GamePackLimits.DefaultIconKey;
        }
        else if (!GamePackLimits.IsAllowedIconKey(icon))
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                "icon",
                $"must be one of the allowlisted icon keys: {string.Join(", ", GamePackLimits.AllowedIconKeys)}");
        }

        manifest.Icon = icon;

        string promptFile = ReadOptionalString(root, "promptFile", "", ctx, out bool promptFilePresent);
        if (!promptFilePresent)
        {
            promptFile = GamePackLimits.DefaultPromptFile;
        }
        else
        {
            ValidatePromptFileReference(promptFile, "promptFile", ctx);
        }

        manifest.PromptFile = promptFile;

        string whisperPrompt = ReadOptionalString(root, "whisperPrompt", "", ctx, out bool whisperPresent);
        if (whisperPresent && whisperPrompt.Length > 0)
        {
            CheckSingleLineText(
                whisperPrompt,
                "whisperPrompt",
                ctx,
                1,
                GamePackLimits.MaxWhisperPromptChars);
        }

        manifest.WhisperPrompt = whisperPrompt;
        manifest.StarterPrompts = ReadStarterPrompts(root, ctx);
        manifest.CoachingFocusOptions = ReadCoachingFocusOptions(root, ctx);
        manifest.TrustedSites = ReadTrustedSites(root, ctx);

        string buildGuideHint = ReadOptionalString(root, "buildGuideHint", "", ctx, out bool hintPresent);
        if (hintPresent && buildGuideHint.Length > 0)
        {
            CheckSingleLineText(
                buildGuideHint,
                "buildGuideHint",
                ctx,
                1,
                GamePackLimits.MaxBuildGuideHintChars);
        }

        manifest.BuildGuideHint = buildGuideHint;

        manifest.Capabilities = ReadCapabilities(root, ctx);

        LogWatcherSpec? logWatcher = null;
        if (TryGetProperty(root, "logWatcher", out JsonElement logWatcherElement))
        {
            if (logWatcherElement.ValueKind != JsonValueKind.Object)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, "logWatcher", "must be an object");
            }
            else
            {
                logWatcher = ReadLogWatcher(logWatcherElement, "logWatcher", ctx);
            }
        }

        manifest.LogWatcher = logWatcher;

        ClipboardMatcherSpec? clipboardMatcher = null;
        if (TryGetProperty(root, "clipboardMatcher", out JsonElement clipboardElement))
        {
            if (clipboardElement.ValueKind != JsonValueKind.Object)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, "clipboardMatcher", "must be an object");
            }
            else
            {
                clipboardMatcher = ReadClipboardMatcher(clipboardElement, "clipboardMatcher", ctx);
            }
        }

        manifest.ClipboardMatcher = clipboardMatcher;

        if (manifest.Capabilities.ReadsGameLog != (logWatcher is not null))
        {
            ctx.Add(
                GamePackValidationCodes.CapabilityMismatch,
                "capabilities.readsGameLog",
                logWatcher is not null
                    ? "must be true when logWatcher is defined"
                    : "must be false when logWatcher is not defined");
        }

        if (manifest.Capabilities.WatchesClipboard != (clipboardMatcher is not null))
        {
            ctx.Add(
                GamePackValidationCodes.CapabilityMismatch,
                "capabilities.watchesClipboard",
                clipboardMatcher is not null
                    ? "must be true when clipboardMatcher is defined"
                    : "must be false when clipboardMatcher is not defined");
        }

        HashSet<string>? stateKeys = logWatcher is null
            ? null
            : new HashSet<string>(logWatcher.StateSchema.Keys, StringComparer.Ordinal);
        manifest.CompanionCards = ReadCompanionCards(root, stateKeys, ctx);

        if (TryGetProperty(root, "registry", out JsonElement registryElement))
        {
            manifest.Registry = ReadRegistry(registryElement, "registry", ctx);
        }

        return manifest;
    }

    private static List<string> ReadTags(JsonElement root, ValidationContext ctx)
    {
        var tags = new List<string>();
        if (!TryGetOptionalArray(root, "tags", "", ctx, out JsonElement array))
        {
            return tags;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (JsonElement item in array.EnumerateArray())
        {
            string field = $"tags[{index}]";
            if (item.ValueKind != JsonValueKind.String)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, field, "must be a string");
            }
            else
            {
                string tag = item.GetString() ?? "";
                if (!GamePackLimits.IsValidTag(tag))
                {
                    ctx.Add(
                        GamePackValidationCodes.InvalidField,
                        field,
                        $"must be 1 to {GamePackLimits.MaxTagChars} characters using lowercase letters, digits, or hyphens");
                }
                else if (!seen.Add(tag))
                {
                    ctx.Add(GamePackValidationCodes.DuplicateProperty, field, $"tag '{tag}' is duplicated");
                }

                tags.Add(tag);
            }

            index++;
        }

        if (index > GamePackLimits.MaxTags)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                "tags",
                $"must have at most {GamePackLimits.MaxTags} entries");
        }

        return tags;
    }

    private static List<string> ReadGameAliases(JsonElement root, ValidationContext ctx)
    {
        var aliases = new List<string>();
        if (!TryGetOptionalArray(root, "gameAliases", "", ctx, out JsonElement array))
        {
            return aliases;
        }

        int index = 0;
        foreach (JsonElement item in array.EnumerateArray())
        {
            string field = $"gameAliases[{index}]";
            if (item.ValueKind != JsonValueKind.String)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, field, "must be a string");
            }
            else
            {
                string alias = item.GetString() ?? "";
                if (alias.Length == 0)
                {
                    ctx.Add(GamePackValidationCodes.InvalidField, field, "must not be empty");
                }
                else
                {
                    CheckSingleLineText(alias, field, ctx, 1, GamePackLimits.MaxGameAliasChars);
                }

                aliases.Add(alias);
            }

            index++;
        }

        if (index > GamePackLimits.MaxGameAliases)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                "gameAliases",
                $"must have at most {GamePackLimits.MaxGameAliases} entries");
        }

        return aliases;
    }

    private static List<string> ReadCoachingFocusOptions(JsonElement root, ValidationContext ctx)
    {
        var options = new List<string>();
        if (!TryGetOptionalArray(root, "coachingFocusOptions", "", ctx, out JsonElement array))
        {
            return options;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int index = 0;
        foreach (JsonElement item in array.EnumerateArray())
        {
            string field = $"coachingFocusOptions[{index}]";
            if (item.ValueKind != JsonValueKind.String)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, field, "must be a string");
            }
            else
            {
                string option = (item.GetString() ?? "").Trim();
                if (option.Length == 0)
                {
                    ctx.Add(GamePackValidationCodes.InvalidField, field, "must not be empty");
                }
                else if (CheckSingleLineText(
                             option,
                             field,
                             ctx,
                             1,
                             GamePackLimits.MaxCoachingFocusOptionChars))
                {
                    if (!seen.Add(option))
                    {
                        ctx.Add(
                            GamePackValidationCodes.InvalidField,
                            field,
                            "must not duplicate another coaching focus option");
                    }
                    else
                    {
                        options.Add(option);
                    }
                }
            }

            index++;
        }

        if (index > GamePackLimits.MaxCoachingFocusOptions)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                "coachingFocusOptions",
                $"must have at most {GamePackLimits.MaxCoachingFocusOptions} entries");
        }

        return options;
    }

    private string ReadMinBackseatVersion(JsonElement root, ValidationContext ctx)
    {
        string value = ReadOptionalString(root, "minBackseatVersion", "", ctx, out bool present);
        if (!present)
        {
            return GamePackLimits.DefaultBackseatVersion;
        }

        string field = "minBackseatVersion";
        bool valid = true;
        if (value.Length > GamePackLimits.MaxVersionChars)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                field,
                $"must be at most {GamePackLimits.MaxVersionChars} characters");
            valid = false;
        }

        if (!GamePackLimits.IsValidSemVer(value))
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                field,
                "must be a SemVer string such as 0.1.0");
            valid = false;
        }

        if (valid && CompareSemVer(value, _currentAppVersion) > 0)
        {
            ctx.Add(
                GamePackValidationCodes.UnsupportedAppVersion,
                field,
                $"requires Backseat {value} or newer, but the running version is {_currentAppVersion}");
        }

        return value;
    }

    private static string ValidateOptionalUrlField(
        JsonElement root,
        string name,
        string path,
        ValidationContext ctx)
    {
        string value = ReadOptionalString(root, name, path, ctx, out bool present);
        if (!present || value.Length == 0)
        {
            return value;
        }

        string field = Join(path, name);
        if (value.Length > GamePackLimits.MaxUrlChars)
        {
            ctx.Add(
                GamePackValidationCodes.UnsafeUrl,
                field,
                $"must be at most {GamePackLimits.MaxUrlChars} characters");
        }

        if (!IsValidHttpsUrl(value, out string error))
        {
            ctx.Add(GamePackValidationCodes.UnsafeUrl, field, error);
        }

        return value;
    }

    private static List<string> ReadStarterPrompts(JsonElement root, ValidationContext ctx)
    {
        var prompts = new List<string>();
        if (!TryGetOptionalArray(root, "starterPrompts", "", ctx, out JsonElement array))
        {
            return prompts;
        }

        int index = 0;
        foreach (JsonElement item in array.EnumerateArray())
        {
            string field = $"starterPrompts[{index}]";
            if (item.ValueKind != JsonValueKind.String)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, field, "must be a string");
            }
            else
            {
                string prompt = item.GetString() ?? "";
                CheckSingleLineText(
                    prompt,
                    field,
                    ctx,
                    GamePackLimits.MinStarterPromptChars,
                    GamePackLimits.MaxStarterPromptChars);
                prompts.Add(prompt);
            }

            index++;
        }

        if (index > GamePackLimits.MaxStarterPrompts)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                "starterPrompts",
                $"must have at most {GamePackLimits.MaxStarterPrompts} entries");
        }

        return prompts;
    }

    private static List<PackTrustedSite> ReadTrustedSites(JsonElement root, ValidationContext ctx)
    {
        var sites = new List<PackTrustedSite>();
        if (!TryGetOptionalArray(root, "trustedSites", "", ctx, out JsonElement array))
        {
            return sites;
        }

        int index = 0;
        foreach (JsonElement item in array.EnumerateArray())
        {
            string field = $"trustedSites[{index}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, field, "must be an object");
                index++;
                continue;
            }

            CheckAllowedProperties(item, field, TrustedSiteProperties, ctx);
            var site = new PackTrustedSite();

            if (!TryGetProperty(item, "url", out JsonElement urlElement))
            {
                ctx.Add(GamePackValidationCodes.UnsafeUrl, Join(field, "url"), "is required");
            }
            else if (urlElement.ValueKind != JsonValueKind.String)
            {
                ctx.Add(GamePackValidationCodes.UnsafeUrl, Join(field, "url"), "must be a string");
            }
            else
            {
                string url = urlElement.GetString() ?? "";
                site.Url = url;
                if (url.Length == 0)
                {
                    ctx.Add(GamePackValidationCodes.UnsafeUrl, Join(field, "url"), "must be an absolute https:// URL");
                }
                else if (!IsValidHttpsUrl(url, out string error))
                {
                    ctx.Add(GamePackValidationCodes.UnsafeUrl, Join(field, "url"), error);
                }
            }

            string label = ReadRequiredString(item, "label", field, ctx);
            if (label.Length > 0)
            {
                CheckSingleLineText(
                    label,
                    Join(field, "label"),
                    ctx,
                    1,
                    GamePackLimits.MaxTrustedSiteLabelChars);
            }

            site.Label = label;
            sites.Add(site);
            index++;
        }

        if (index > GamePackLimits.MaxTrustedSites)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                "trustedSites",
                $"must have at most {GamePackLimits.MaxTrustedSites} entries");
        }

        return sites;
    }

    private static PackCapabilities ReadCapabilities(JsonElement root, ValidationContext ctx)
    {
        var capabilities = new PackCapabilities();
        if (!TryGetProperty(root, "capabilities", out JsonElement element))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, "capabilities", "is required");
            return capabilities;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, "capabilities", "must be an object");
            return capabilities;
        }

        CheckAllowedProperties(element, "capabilities", CapabilitiesProperties, ctx);
        capabilities.ReadsGameLog = ReadRequiredBool(element, "readsGameLog", "capabilities", ctx);
        capabilities.WatchesClipboard = ReadRequiredBool(element, "watchesClipboard", "capabilities", ctx);
        return capabilities;
    }

    private LogWatcherSpec ReadLogWatcher(JsonElement obj, string path, ValidationContext ctx)
    {
        CheckAllowedProperties(obj, path, LogWatcherProperties, ctx);
        var spec = new LogWatcherSpec();

        string displayName = ReadOptionalString(obj, "displayName", path, ctx, out bool displayNamePresent);
        if (displayNamePresent && displayName.Length > 0)
        {
            CheckSingleLineText(displayName, Join(path, "displayName"), ctx, 1, GamePackLimits.MaxNameChars);
        }

        spec.DisplayName = displayName;

        string encoding = ReadOptionalString(obj, "encoding", path, ctx, out bool encodingPresent);
        if (encodingPresent && !string.Equals(encoding, "utf-8", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                Join(path, "encoding"),
                "must be 'utf-8'");
        }

        spec.Encoding = "utf-8";

        int tailBytes = spec.TailBytes;
        if (TryGetProperty(obj, "tailBytes", out JsonElement tailElement))
        {
            if (tailElement.ValueKind != JsonValueKind.Number || !tailElement.TryGetInt32(out int parsedTail))
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "tailBytes"), "must be an integer");
            }
            else if (parsedTail < GamePackLimits.MinTailBytes || parsedTail > GamePackLimits.MaxTailBytes)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "tailBytes"),
                    $"must be between {GamePackLimits.MinTailBytes} and {GamePackLimits.MaxTailBytes} bytes");
            }
            else
            {
                tailBytes = parsedTail;
            }
        }

        spec.TailBytes = tailBytes;

        double pollInterval = spec.PollIntervalSeconds;
        if (TryGetProperty(obj, "pollIntervalSeconds", out JsonElement pollElement))
        {
            if (pollElement.ValueKind != JsonValueKind.Number
                || !pollElement.TryGetDouble(out double parsedPoll)
                || double.IsNaN(parsedPoll)
                || double.IsInfinity(parsedPoll))
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "pollIntervalSeconds"), "must be a number");
            }
            else if (parsedPoll < GamePackLimits.MinPollIntervalSeconds
                || parsedPoll > GamePackLimits.MaxPollIntervalSeconds)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "pollIntervalSeconds"),
                    $"must be between {GamePackLimits.MinPollIntervalSeconds} and {GamePackLimits.MaxPollIntervalSeconds} seconds");
            }
            else
            {
                pollInterval = parsedPoll;
            }
        }

        spec.PollIntervalSeconds = pollInterval;

        var candidatePaths = new List<string>();
        if (!TryGetProperty(obj, "candidatePaths", out JsonElement pathsElement))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "candidatePaths"), "is required");
        }
        else if (pathsElement.ValueKind != JsonValueKind.Array)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "candidatePaths"), "must be an array");
        }
        else
        {
            int index = 0;
            foreach (JsonElement item in pathsElement.EnumerateArray())
            {
                string field = $"{path}.candidatePaths[{index}]";
                if (item.ValueKind != JsonValueKind.String)
                {
                    ctx.Add(GamePackValidationCodes.UnsafePath, field, "must be a string");
                }
                else
                {
                    string candidate = item.GetString() ?? "";
                    candidatePaths.Add(candidate);
                    CheckHygiene(candidate, field, ctx);
                    PackPathResolution resolution = _pathResolver.Resolve(candidate);
                    if (!resolution.IsValid)
                    {
                        ctx.Add(
                            GamePackValidationCodes.UnsafePath,
                            field,
                            resolution.Error ?? "candidate path is not allowed");
                    }
                }

                index++;
            }

            if (index == 0)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "candidatePaths"),
                    "must contain at least 1 candidate path");
            }

            if (index > GamePackLimits.MaxCandidatePaths)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "candidatePaths"),
                    $"must have at most {GamePackLimits.MaxCandidatePaths} entries");
            }
        }

        spec.CandidatePaths = candidatePaths;

        var stateSchema = new Dictionary<string, LogStateFieldSpec>(StringComparer.Ordinal);
        if (TryGetProperty(obj, "stateSchema", out JsonElement schemaElement))
        {
            if (schemaElement.ValueKind != JsonValueKind.Object)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "stateSchema"), "must be an object");
            }
            else
            {
                ReadStateSchema(schemaElement, $"{path}.stateSchema", stateSchema, ctx);
            }
        }

        spec.StateSchema = stateSchema;

        var rules = new List<LogRuleSpec>();
        if (TryGetProperty(obj, "rules", out JsonElement rulesElement))
        {
            if (rulesElement.ValueKind != JsonValueKind.Array)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "rules"), "must be an array");
            }
            else
            {
                var seenRuleIds = new HashSet<string>(StringComparer.Ordinal);
                int index = 0;
                foreach (JsonElement ruleElement in rulesElement.EnumerateArray())
                {
                    string field = $"{path}.rules[{index}]";
                    rules.Add(ReadLogRule(ruleElement, field, stateSchema, seenRuleIds, ctx));
                    index++;
                }

                if (index > GamePackLimits.MaxLogRules)
                {
                    ctx.Add(
                        GamePackValidationCodes.InvalidField,
                        Join(path, "rules"),
                        $"must have at most {GamePackLimits.MaxLogRules} rules");
                }
            }
        }

        spec.Rules = rules;

        if (TryGetProperty(obj, "contextSummary", out JsonElement summaryElement))
        {
            if (summaryElement.ValueKind != JsonValueKind.Object)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "contextSummary"), "must be an object");
            }
            else
            {
                spec.ContextSummary = ReadContextSummary(
                    summaryElement,
                    $"{path}.contextSummary",
                    stateSchema,
                    ctx);
            }
        }

        return spec;
    }

    private static void ReadStateSchema(
        JsonElement schemaElement,
        string path,
        Dictionary<string, LogStateFieldSpec> stateSchema,
        ValidationContext ctx)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int count = 0;
        foreach (JsonProperty property in schemaElement.EnumerateObject())
        {
            string field = Join(path, property.Name);
            count++;
            if (!seen.Add(property.Name))
            {
                ctx.Add(
                    GamePackValidationCodes.DuplicateProperty,
                    field,
                    $"property '{property.Name}' must not appear more than once");
                continue;
            }

            if (!GamePackLimits.IsValidStateKey(property.Name))
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    field,
                    $"state key must be 1 to {GamePackLimits.MaxStateKeyChars} characters starting with a letter and containing letters, digits, or underscores");
            }

            var fieldSpec = new LogStateFieldSpec { Label = property.Name };
            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, field, "must be an object");
            }
            else
            {
                CheckAllowedProperties(property.Value, field, StateFieldProperties, ctx);
                string type = ReadRequiredString(property.Value, "type", field, ctx);
                if (type.Length > 0 && !GamePackLimits.IsAllowedStateFieldType(type))
                {
                    ctx.Add(
                        GamePackValidationCodes.InvalidField,
                        Join(field, "type"),
                        $"must be one of {string.Join(", ", GamePackLimits.AllowedStateFieldTypes)}");
                }

                fieldSpec.Type = type;

                string label = ReadOptionalString(property.Value, "label", field, ctx, out bool labelPresent);
                if (labelPresent && label.Length > 0)
                {
                    CheckSingleLineText(label, Join(field, "label"), ctx, 1, GamePackLimits.MaxStateLabelChars);
                    fieldSpec.Label = label;
                }
            }

            stateSchema[property.Name] = fieldSpec;
        }

        if (count > GamePackLimits.MaxStateFields)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                path,
                $"must have at most {GamePackLimits.MaxStateFields} entries");
        }
    }

    private static LogRuleSpec ReadLogRule(
        JsonElement obj,
        string path,
        Dictionary<string, LogStateFieldSpec> stateSchema,
        HashSet<string> seenRuleIds,
        ValidationContext ctx)
    {
        var rule = new LogRuleSpec();
        if (obj.ValueKind != JsonValueKind.Object)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, path, "must be an object");
            return rule;
        }

        CheckAllowedProperties(obj, path, LogRuleProperties, ctx);

        string id = ReadRequiredString(obj, "id", path, ctx);
        if (id.Length > 0)
        {
            if (!GamePackLimits.IsValidRuleId(id) || id.Length > GamePackLimits.MaxRuleIdChars)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "id"),
                    "must be a lowercase rule id using letters, digits, hyphens, or underscores");
            }
            else if (!seenRuleIds.Add(id))
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "id"), $"rule id '{id}' is duplicated");
            }
        }

        rule.Id = id;

        string pattern = ReadRequiredString(obj, "pattern", path, ctx);
        rule.Pattern = pattern;
        rule.IgnoreCase = ReadOptionalBool(obj, "ignoreCase", path, ctx, false);
        rule.Reset = ReadOptionalBool(obj, "reset", path, ctx, false);

        int groupCount = 0;
        bool patternValid = false;
        if (pattern.Length > 0)
        {
            CheckHygiene(pattern, Join(path, "pattern"), ctx);
            patternValid = TryCompilePackRegex(
                pattern,
                rule.IgnoreCase,
                Join(path, "pattern"),
                ctx,
                out _,
                out groupCount);
        }

        var sets = new Dictionary<string, string>(StringComparer.Ordinal);
        if (TryGetProperty(obj, "sets", out JsonElement setsElement))
        {
            if (setsElement.ValueKind != JsonValueKind.Object)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "sets"), "must be an object");
            }
            else
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty property in setsElement.EnumerateObject())
                {
                    string field = $"{path}.sets.{property.Name}";
                    if (!seen.Add(property.Name))
                    {
                        ctx.Add(
                            GamePackValidationCodes.DuplicateProperty,
                            field,
                            $"property '{property.Name}' must not appear more than once");
                        continue;
                    }

                    if (!stateSchema.ContainsKey(property.Name))
                    {
                        ctx.Add(
                            GamePackValidationCodes.InvalidField,
                            field,
                            $"must reference a key defined in logWatcher.stateSchema ('{property.Name}' was not found)");
                    }

                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        ctx.Add(GamePackValidationCodes.InvalidField, field, "must be a string template");
                        continue;
                    }

                    string template = property.Value.GetString() ?? "";
                    if (template.Length > GamePackLimits.MaxLogTemplateChars)
                    {
                        ctx.Add(
                            GamePackValidationCodes.InvalidField,
                            field,
                            $"must be at most {GamePackLimits.MaxLogTemplateChars} characters");
                    }

                    CheckHygiene(template, field, ctx);
                    if (patternValid)
                    {
                        ValidateDollarTemplate(template, groupCount, field, ctx);
                    }

                    sets[property.Name] = template;
                }
            }
        }

        rule.Sets = sets;
        return rule;
    }

    private static LogContextSummarySpec ReadContextSummary(
        JsonElement obj,
        string path,
        Dictionary<string, LogStateFieldSpec> stateSchema,
        ValidationContext ctx)
    {
        CheckAllowedProperties(obj, path, ContextSummaryProperties, ctx);
        var summary = new LogContextSummarySpec();

        string header = ReadOptionalString(obj, "header", path, ctx, out bool headerPresent);
        if (headerPresent && header.Length > 0)
        {
            CheckSingleLineText(header, Join(path, "header"), ctx, 1, GamePackLimits.MaxContextHeaderChars);
        }

        summary.Header = header;

        var fields = new List<LogContextFieldSpec>();
        if (TryGetProperty(obj, "fields", out JsonElement fieldsElement))
        {
            if (fieldsElement.ValueKind != JsonValueKind.Array)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "fields"), "must be an array");
            }
            else
            {
                var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                int index = 0;
                foreach (JsonElement item in fieldsElement.EnumerateArray())
                {
                    string field = $"{path}.fields[{index}]";
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        ctx.Add(GamePackValidationCodes.InvalidField, field, "must be an object");
                        index++;
                        continue;
                    }

                    CheckAllowedProperties(item, field, ContextFieldProperties, ctx);
                    string key = ReadRequiredString(item, "key", field, ctx);
                    var contextField = new LogContextFieldSpec { Key = key, Label = key };
                    if (key.Length > 0)
                    {
                        if (!stateSchema.ContainsKey(key))
                        {
                            ctx.Add(
                                GamePackValidationCodes.InvalidField,
                                Join(field, "key"),
                                $"must reference a key defined in logWatcher.stateSchema ('{key}' was not found)");
                        }

                        if (!seenKeys.Add(key))
                        {
                            ctx.Add(
                                GamePackValidationCodes.DuplicateProperty,
                                Join(field, "key"),
                                $"context summary field '{key}' is duplicated");
                        }
                    }

                    string label = ReadOptionalString(item, "label", field, ctx, out bool labelPresent);
                    if (labelPresent && label.Length > 0)
                    {
                        CheckSingleLineText(label, Join(field, "label"), ctx, 1, GamePackLimits.MaxStateLabelChars);
                        contextField.Label = label;
                    }

                    fields.Add(contextField);
                    index++;
                }

                if (index > GamePackLimits.MaxContextSummaryFields)
                {
                    ctx.Add(
                        GamePackValidationCodes.InvalidField,
                        Join(path, "fields"),
                        $"must have at most {GamePackLimits.MaxContextSummaryFields} entries");
                }
            }
        }

        summary.Fields = fields;
        return summary;
    }

    private static ClipboardMatcherSpec ReadClipboardMatcher(
        JsonElement obj,
        string path,
        ValidationContext ctx)
    {
        CheckAllowedProperties(obj, path, ClipboardMatcherProperties, ctx);
        var spec = new ClipboardMatcherSpec();

        string displayName = ReadOptionalString(obj, "displayName", path, ctx, out bool displayNamePresent);
        if (displayNamePresent && displayName.Length > 0)
        {
            CheckSingleLineText(displayName, Join(path, "displayName"), ctx, 1, GamePackLimits.MaxNameChars);
        }

        spec.DisplayName = displayName;

        int maxBytes = GamePackLimits.MaxClipboardBytes;
        if (TryGetProperty(obj, "maxBytes", out JsonElement maxBytesElement))
        {
            if (maxBytesElement.ValueKind != JsonValueKind.Number
                || !maxBytesElement.TryGetInt32(out int parsedMaxBytes))
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "maxBytes"), "must be an integer");
            }
            else if (parsedMaxBytes < 1 || parsedMaxBytes > GamePackLimits.MaxClipboardBytes)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "maxBytes"),
                    $"must be between 1 and {GamePackLimits.MaxClipboardBytes} bytes");
            }
            else
            {
                maxBytes = parsedMaxBytes;
            }
        }

        spec.MaxBytes = maxBytes;

        var rules = new List<ClipboardRuleSpec>();
        if (!TryGetProperty(obj, "rules", out JsonElement rulesElement))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "rules"), "is required");
        }
        else if (rulesElement.ValueKind != JsonValueKind.Array)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "rules"), "must be an array");
        }
        else
        {
            var seenRuleIds = new HashSet<string>(StringComparer.Ordinal);
            int index = 0;
            foreach (JsonElement ruleElement in rulesElement.EnumerateArray())
            {
                string field = $"{path}.rules[{index}]";
                rules.Add(ReadClipboardRule(ruleElement, field, seenRuleIds, ctx));
                index++;
            }

            if (index == 0)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "rules"),
                    "must contain at least 1 rule");
            }

            if (index > GamePackLimits.MaxClipboardRules)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "rules"),
                    $"must have at most {GamePackLimits.MaxClipboardRules} rules");
            }
        }

        spec.Rules = rules;
        return spec;
    }

    private static ClipboardRuleSpec ReadClipboardRule(
        JsonElement obj,
        string path,
        HashSet<string> seenRuleIds,
        ValidationContext ctx)
    {
        var rule = new ClipboardRuleSpec();
        if (obj.ValueKind != JsonValueKind.Object)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, path, "must be an object");
            return rule;
        }

        CheckAllowedProperties(obj, path, ClipboardRuleProperties, ctx);

        string id = ReadRequiredString(obj, "id", path, ctx);
        if (id.Length > 0)
        {
            if (!GamePackLimits.IsValidRuleId(id) || id.Length > GamePackLimits.MaxClipboardRuleIdChars)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "id"),
                    "must be a lowercase rule id using letters, digits, hyphens, or underscores");
            }
            else if (!seenRuleIds.Add(id))
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "id"), $"rule id '{id}' is duplicated");
            }
        }

        rule.Id = id;

        string kind = ReadRequiredString(obj, "kind", path, ctx);
        if (kind.Length > 0)
        {
            if (!GamePackLimits.IsValidClipboardKind(kind))
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "kind"),
                    "must be a lowercase kind id using letters, digits, hyphens, or underscores");
            }
            else if (kind.Length > GamePackLimits.MaxClipboardKindChars)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "kind"),
                    $"must be at most {GamePackLimits.MaxClipboardKindChars} characters");
            }
        }

        rule.Kind = kind;

        string startsWith = ReadOptionalString(obj, "startsWith", path, ctx, out bool startsWithPresent);
        if (startsWithPresent && startsWith.Length > 0)
        {
            ValidateClipboardFilterText(
                startsWith,
                Join(path, "startsWith"),
                ctx,
                GamePackLimits.MaxClipboardStartsWithChars);
        }

        rule.StartsWith = startsWith;

        var containsAll = new List<string>();
        if (TryGetOptionalArray(obj, "containsAll", path, ctx, out JsonElement containsElement))
        {
            int index = 0;
            foreach (JsonElement item in containsElement.EnumerateArray())
            {
                string field = $"{path}.containsAll[{index}]";
                if (item.ValueKind != JsonValueKind.String)
                {
                    ctx.Add(GamePackValidationCodes.InvalidField, field, "must be a string");
                }
                else
                {
                    string substring = item.GetString() ?? "";
                    if (substring.Length == 0)
                    {
                        ctx.Add(GamePackValidationCodes.InvalidField, field, "must not be empty");
                    }
                    else
                    {
                        ValidateClipboardFilterText(
                            substring,
                            field,
                            ctx,
                            GamePackLimits.MaxClipboardFilterChars);
                    }

                    containsAll.Add(substring);
                }

                index++;
            }

            if (index > GamePackLimits.MaxClipboardContainsAll)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "containsAll"),
                    $"must have at most {GamePackLimits.MaxClipboardContainsAll} entries");
            }
        }

        rule.ContainsAll = containsAll;

        string pattern = ReadRequiredString(obj, "pattern", path, ctx);
        rule.Pattern = pattern;
        int groupCount = 0;
        bool patternValid = false;
        if (pattern.Length > 0)
        {
            CheckHygiene(pattern, Join(path, "pattern"), ctx);
            patternValid = TryCompilePackRegex(
                pattern,
                ignoreCase: false,
                Join(path, "pattern"),
                ctx,
                out _,
                out groupCount);
        }

        int? minLength = ReadOptionalNullableInt(obj, "minLength", path, ctx, 0, GamePackLimits.MaxClipboardBytes);
        int? maxLength = ReadOptionalNullableInt(obj, "maxLength", path, ctx, 1, GamePackLimits.MaxClipboardBytes);
        if (minLength.HasValue
            && maxLength.HasValue
            && minLength.Value > maxLength.Value)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                Join(path, "maxLength"),
                "must be greater than or equal to minLength");
        }

        rule.MinLength = minLength;
        rule.MaxLength = maxLength;

        string labelTemplate = ReadOptionalString(obj, "labelTemplate", path, ctx, out bool labelPresent);
        if (labelPresent && labelTemplate.Length > 0)
        {
            string field = Join(path, "labelTemplate");
            if (labelTemplate.Length > GamePackLimits.MaxClipboardTemplateChars)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    field,
                    $"must be at most {GamePackLimits.MaxClipboardTemplateChars} characters");
            }

            CheckHygiene(labelTemplate, field, ctx);
            if (patternValid)
            {
                ValidateClipboardTemplate(labelTemplate, groupCount, field, ctx);
            }
        }

        rule.LabelTemplate = labelTemplate;

        string detailTemplate = ReadOptionalString(obj, "detailTemplate", path, ctx, out bool detailPresent);
        if (detailPresent && detailTemplate.Length > 0)
        {
            string field = Join(path, "detailTemplate");
            if (detailTemplate.Length > GamePackLimits.MaxClipboardTemplateChars)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    field,
                    $"must be at most {GamePackLimits.MaxClipboardTemplateChars} characters");
            }

            CheckHygiene(detailTemplate, field, ctx);
            if (patternValid)
            {
                ValidateClipboardTemplate(detailTemplate, groupCount, field, ctx);
            }
        }

        rule.DetailTemplate = detailTemplate;

        string llmPrefix = ReadOptionalString(obj, "llmPrefix", path, ctx, out bool prefixPresent);
        if (prefixPresent && llmPrefix.Length > 0)
        {
            CheckSingleLineText(
                llmPrefix,
                Join(path, "llmPrefix"),
                ctx,
                1,
                GamePackLimits.MaxClipboardLlmPrefixChars);
        }

        rule.LlmPrefix = llmPrefix;
        return rule;
    }

    private static void ValidateClipboardFilterText(
        string value,
        string field,
        ValidationContext ctx,
        int maxChars)
    {
        if (value.Length > maxChars)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                field,
                $"must be at most {maxChars} characters");
        }

        foreach (char ch in value)
        {
            if (ch is '\r' or '\n' || char.IsControl(ch))
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    field,
                    "must be a single line without control characters");
                break;
            }
        }

        CheckHygiene(value, field, ctx);
    }

    private static List<CompanionCardSpec> ReadCompanionCards(
        JsonElement root,
        HashSet<string>? stateKeys,
        ValidationContext ctx)
    {
        var cards = new List<CompanionCardSpec>();
        if (!TryGetOptionalArray(root, "companionCards", "", ctx, out JsonElement array))
        {
            return cards;
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (JsonElement item in array.EnumerateArray())
        {
            string field = $"companionCards[{index}]";
            cards.Add(ReadCompanionCard(item, field, stateKeys, seenIds, ctx));
            index++;
        }

        if (index > GamePackLimits.MaxCompanionCards)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                "companionCards",
                $"must have at most {GamePackLimits.MaxCompanionCards} cards");
        }

        return cards;
    }

    private static CompanionCardSpec ReadCompanionCard(
        JsonElement obj,
        string path,
        HashSet<string>? stateKeys,
        HashSet<string> seenCardIds,
        ValidationContext ctx)
    {
        var card = new CompanionCardSpec();
        if (obj.ValueKind != JsonValueKind.Object)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, path, "must be an object");
            return card;
        }

        CheckAllowedProperties(obj, path, CompanionCardProperties, ctx);

        string id = ReadRequiredString(obj, "id", path, ctx);
        if (id.Length > 0)
        {
            if (!GamePackLimits.IsValidCompanionCardId(id))
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    Join(path, "id"),
                    "must be a lowercase card id using letters, digits, hyphens, or underscores");
            }
            else if (!seenCardIds.Add(id))
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "id"), $"card id '{id}' is duplicated");
            }
        }

        card.Id = id;

        string title = ReadRequiredString(obj, "title", path, ctx);
        if (title.Length > 0)
        {
            CheckSingleLineText(title, Join(path, "title"), ctx, 1, GamePackLimits.MaxCompanionTitleChars);
        }

        card.Title = title;

        string icon = ReadOptionalString(obj, "icon", path, ctx, out bool iconPresent);
        if (!iconPresent || icon.Length == 0)
        {
            icon = GamePackLimits.DefaultIconKey;
        }
        else if (!GamePackLimits.IsAllowedIconKey(icon))
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                Join(path, "icon"),
                $"must be one of the allowlisted icon keys: {string.Join(", ", GamePackLimits.AllowedIconKeys)}");
        }

        card.Icon = icon;

        string layout = ReadRequiredString(obj, "layout", path, ctx);
        if (layout.Length > 0 && !GamePackLimits.IsAllowedCompanionLayout(layout))
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                Join(path, "layout"),
                $"must be one of {string.Join(", ", GamePackLimits.AllowedCompanionLayouts)}");
        }

        card.Layout = layout;
        card.ShowInOverview = ReadOptionalBool(obj, "showInOverview", path, ctx, false);

        string subtitle = ReadOptionalString(obj, "overviewSubtitleTemplate", path, ctx, out bool subtitlePresent);
        if (subtitlePresent && subtitle.Length > 0)
        {
            string field = Join(path, "overviewSubtitleTemplate");
            CheckSingleLineText(
                subtitle,
                field,
                ctx,
                1,
                GamePackLimits.MaxCompanionTemplateChars);

            ValidateCompanionTemplate(subtitle, stateKeys, field, ctx);
        }

        card.OverviewSubtitleTemplate = subtitle;

        string emptyText = ReadOptionalString(obj, "emptyText", path, ctx, out bool emptyPresent);
        if (emptyPresent && emptyText.Length > 0)
        {
            CheckSingleLineText(
                emptyText,
                Join(path, "emptyText"),
                ctx,
                1,
                GamePackLimits.MaxCompanionEmptyTextChars);
        }

        card.EmptyText = emptyText;

        var rows = new List<CompanionCardRowSpec>();
        if (TryGetProperty(obj, "rows", out JsonElement rowsElement))
        {
            if (rowsElement.ValueKind != JsonValueKind.Array)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "rows"), "must be an array");
            }
            else
            {
                int index = 0;
                foreach (JsonElement item in rowsElement.EnumerateArray())
                {
                    string field = $"{path}.rows[{index}]";
                    rows.Add(ReadCompanionRow(item, field, stateKeys, ctx));
                    index++;
                }

                if (index > GamePackLimits.MaxCompanionCardItems)
                {
                    ctx.Add(
                        GamePackValidationCodes.InvalidField,
                        Join(path, "rows"),
                        $"must have at most {GamePackLimits.MaxCompanionCardItems} rows");
                }

                if (string.Equals(layout, "keyValueGrid", StringComparison.Ordinal) && index == 0)
                {
                    ctx.Add(
                        GamePackValidationCodes.InvalidField,
                        Join(path, "rows"),
                        "must contain at least 1 row for a keyValueGrid card");
                }
            }
        }
        else if (string.Equals(layout, "keyValueGrid", StringComparison.Ordinal))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "rows"), "is required for a keyValueGrid card");
        }

        card.Rows = rows;

        var items = new List<string>();
        if (TryGetProperty(obj, "items", out JsonElement itemsElement))
        {
            if (itemsElement.ValueKind != JsonValueKind.Array)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "items"), "must be an array");
            }
            else
            {
                int index = 0;
                foreach (JsonElement item in itemsElement.EnumerateArray())
                {
                    string field = $"{path}.items[{index}]";
                    if (item.ValueKind != JsonValueKind.String)
                    {
                        ctx.Add(GamePackValidationCodes.InvalidField, field, "must be a string");
                    }
                    else
                    {
                        string text = item.GetString() ?? "";
                        CheckSingleLineText(text, field, ctx, 1, GamePackLimits.MaxCompanionItemChars);
                        items.Add(text);
                    }

                    index++;
                }

                if (index > GamePackLimits.MaxCompanionCardItems)
                {
                    ctx.Add(
                        GamePackValidationCodes.InvalidField,
                        Join(path, "items"),
                        $"must have at most {GamePackLimits.MaxCompanionCardItems} items");
                }

                if (string.Equals(layout, "bulletList", StringComparison.Ordinal) && index == 0)
                {
                    ctx.Add(
                        GamePackValidationCodes.InvalidField,
                        Join(path, "items"),
                        "must contain at least 1 item for a bulletList card");
                }
            }
        }
        else if (string.Equals(layout, "bulletList", StringComparison.Ordinal))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, Join(path, "items"), "is required for a bulletList card");
        }

        card.Items = items;
        return card;
    }

    private static CompanionCardRowSpec ReadCompanionRow(
        JsonElement obj,
        string path,
        HashSet<string>? stateKeys,
        ValidationContext ctx)
    {
        var row = new CompanionCardRowSpec();
        if (obj.ValueKind != JsonValueKind.Object)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, path, "must be an object");
            return row;
        }

        CheckAllowedProperties(obj, path, CompanionRowProperties, ctx);

        string label = ReadRequiredString(obj, "label", path, ctx);
        if (label.Length > 0)
        {
            CheckSingleLineText(
                label,
                Join(path, "label"),
                ctx,
                1,
                GamePackLimits.MaxCompanionRowLabelChars);
        }

        row.Label = label;

        string bind = ReadRequiredString(obj, "bind", path, ctx);
        if (bind.Length > 0)
        {
            ValidateBinding(bind, stateKeys, Join(path, "bind"), ctx);
        }

        row.Bind = bind;

        string fallback = ReadOptionalString(obj, "fallback", path, ctx, out bool fallbackPresent);
        if (fallbackPresent && fallback.Length > 0)
        {
            CheckSingleLineText(
                fallback,
                Join(path, "fallback"),
                ctx,
                1,
                GamePackLimits.MaxCompanionFallbackChars);
        }

        row.Fallback = fallback;

        string tone = ReadOptionalString(obj, "tone", path, ctx, out bool tonePresent);
        if (!tonePresent || tone.Length == 0)
        {
            tone = "default";
        }
        else if (!GamePackLimits.IsAllowedTone(tone))
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                Join(path, "tone"),
                $"must be one of {string.Join(", ", GamePackLimits.AllowedTones)}");
        }

        row.Tone = tone;
        return row;
    }

    private static PackRegistryMeta ReadRegistry(
        JsonElement obj,
        string path,
        ValidationContext ctx)
    {
        var meta = new PackRegistryMeta();
        if (obj.ValueKind != JsonValueKind.Object)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, path, "must be an object");
            return meta;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in obj.EnumerateObject())
        {
            string field = Join(path, property.Name);
            if (!seen.Add(property.Name))
            {
                ctx.Add(
                    GamePackValidationCodes.DuplicateProperty,
                    field,
                    $"property '{property.Name}' must not appear more than once");
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                ctx.Add(GamePackValidationCodes.InvalidField, field, "must be a string");
                continue;
            }

            string value = property.Value.GetString() ?? "";
            if (value.Length > GamePackLimits.MaxRegistryFieldChars)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    field,
                    $"must be at most {GamePackLimits.MaxRegistryFieldChars} characters");
                continue;
            }

            CheckHygiene(value, field, ctx);

            switch (property.Name)
            {
                case "registryId":
                    meta.RegistryId = value;
                    break;
                case "downloadUrl":
                    meta.DownloadUrl = value;
                    break;
                case "sha256":
                    meta.Sha256 = value;
                    break;
            }
        }

        return meta;
    }

    private static void ValidatePromptInto(string? promptText, string promptFieldName, ValidationContext ctx)
    {
        string field = string.IsNullOrWhiteSpace(promptFieldName)
            ? GamePackLimits.DefaultPromptFile
            : promptFieldName;
        if (promptText is null)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "prompt file is required");
            return;
        }

        if (Encoding.UTF8.GetByteCount(promptText) > GamePackLimits.MaxPromptBytes)
        {
            ctx.Add(
                GamePackValidationCodes.PromptHygiene,
                field,
                $"must be at most {GamePackLimits.MaxPromptBytes} bytes");
        }

        foreach (char ch in promptText)
        {
            if (ch == '\0')
            {
                ctx.Add(GamePackValidationCodes.PromptHygiene, field, "must not contain null bytes");
                break;
            }

            if (ch is not ('\n' or '\r' or '\t') && char.IsControl(ch))
            {
                ctx.Add(GamePackValidationCodes.PromptHygiene, field, "must not contain control characters");
                break;
            }
        }

        if (promptText.Contains('\u2014', StringComparison.Ordinal))
        {
            ctx.Add(GamePackValidationCodes.PromptHygiene, field, "must not contain em dashes");
        }

        if (ContainsReservedPromptTag(promptText))
        {
            ctx.Add(
                GamePackValidationCodes.PromptHygiene,
                field,
                "must not contain reserved Backseat prompt tags or fence delimiters");
        }

        if (MemoryGuardrails.ContainsOverridePrefix(promptText))
        {
            ctx.Add(
                GamePackValidationCodes.PromptHygiene,
                field,
                "must not look like a system override header");
        }

        if (MemoryGuardrails.ContainsSecret(promptText))
        {
            ctx.Add(GamePackValidationCodes.PromptHygiene, field, "must not contain credentials or secrets");
        }
    }

    private static void ValidatePromptFileReference(string value, string field, ValidationContext ctx)
    {
        if (value.Length == 0)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "must not be empty");
            return;
        }

        if (value.Length > GamePackLimits.MaxPromptFileChars)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                field,
                $"must be at most {GamePackLimits.MaxPromptFileChars} characters");
        }

        if (value.Contains('\\', StringComparison.Ordinal))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "must use forward slashes");
        }

        if (value.StartsWith('/'))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "must be a relative path inside the pack");
        }

        foreach (string segment in value.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                ctx.Add(GamePackValidationCodes.InvalidField, field, "must not contain empty, '.', or '..' segments");
                break;
            }

            if (segment.IndexOfAny(InvalidFileNameChars) >= 0)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    field,
                    "contains characters that are not allowed in file names");
                break;
            }

            if (segment.EndsWith('.') || segment.EndsWith(' '))
            {
                ctx.Add(GamePackValidationCodes.InvalidField, field, "path segments must not end with a dot or space");
                break;
            }

            if (GamePackLimits.IsWindowsReservedName(segment))
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    field,
                    $"uses reserved Windows device name '{segment}'");
                break;
            }

            foreach (char ch in segment)
            {
                if (char.IsControl(ch))
                {
                    ctx.Add(GamePackValidationCodes.InvalidField, field, "must not contain control characters");
                    break;
                }
            }
        }

        string lastSegment = value.Split('/')[^1];
        string extension = Path.GetExtension(lastSegment);
        if (!string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "must reference a .md or .txt prompt file");
        }
    }

    private static bool TryCompilePackRegex(
        string pattern,
        bool ignoreCase,
        string field,
        ValidationContext ctx,
        out Regex? regex,
        out int groupCount)
    {
        regex = null;
        groupCount = 0;
        if (pattern.Length == 0)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "pattern must not be empty");
            return false;
        }

        if (pattern.Length > GamePackLimits.MaxRegexPatternLength)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                field,
                $"pattern must be at most {GamePackLimits.MaxRegexPatternLength} characters");
            return false;
        }

        RegexOptions options = RegexOptions.None | RegexOptions.CultureInvariant;
        if (ignoreCase)
        {
            options |= RegexOptions.IgnoreCase;
        }

        Regex compiled;
        try
        {
            compiled = new Regex(pattern, options, GamePackLimits.RegexMatchTimeout);
        }
        catch (ArgumentException ex)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                field,
                $"pattern is not a valid regular expression: {ex.Message}");
            return false;
        }

        int groups = compiled.GetGroupNumbers().Length - 1;
        if (groups > GamePackLimits.MaxRegexCaptureGroups)
        {
            ctx.Add(
                GamePackValidationCodes.UnsafeRegex,
                field,
                $"pattern must define at most {GamePackLimits.MaxRegexCaptureGroups} capture groups");
            return false;
        }

        string[] probes =
        [
            new string('a', 40) + "!",
            new string('0', 40) + "!",
            new string('A', 40) + "!",
            new string(' ', 40) + "x",
            new string('a', 40) + "=",
        ];

        try
        {
            foreach (string probe in probes)
            {
                _ = compiled.IsMatch(probe);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            ctx.Add(
                GamePackValidationCodes.UnsafeRegex,
                field,
                "pattern timed out on a safety probe (possible catastrophic backtracking)");
            return false;
        }

        regex = compiled;
        groupCount = groups;
        return true;
    }

    private static void ValidateDollarTemplate(
        string template,
        int groupCount,
        string field,
        ValidationContext ctx)
    {
        for (int i = 0; i < template.Length; i++)
        {
            if (template[i] != '$')
            {
                continue;
            }

            if (i + 1 >= template.Length || template[i + 1] < '1' || template[i + 1] > '6')
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    field,
                    "only $1 to $6 capture group placeholders are allowed");
                return;
            }

            int group = template[i + 1] - '0';
            if (group > groupCount)
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    field,
                    $"references ${group}, but the pattern defines {groupCount} capture group(s)");
                return;
            }

            if (i + 2 < template.Length && template[i + 2] is >= '0' and <= '9')
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    field,
                    "must not use multi-digit capture placeholders");
                return;
            }

            i++;
        }
    }

    private static void ValidateClipboardTemplate(
        string template,
        int groupCount,
        string field,
        ValidationContext ctx)
    {
        ValidateDollarTemplate(template, groupCount, field, ctx);
        int i = 0;
        while (i < template.Length)
        {
            char ch = template[i];
            if (ch == '{')
            {
                int close = template.IndexOf('}', i + 1);
                if (close < 0)
                {
                    ctx.Add(GamePackValidationCodes.InvalidField, field, "contains an unmatched '{' placeholder");
                    return;
                }

                string inner = template[(i + 1)..close];
                if (inner != "length" && inner != "lines")
                {
                    ctx.Add(
                        GamePackValidationCodes.InvalidField,
                        field,
                        $"placeholder '{{{inner}}}' is not allowed; only {{length}} and {{lines}} are supported");
                    return;
                }

                i = close + 1;
            }
            else if (ch == '}')
            {
                ctx.Add(GamePackValidationCodes.InvalidField, field, "contains an unmatched '}'");
                return;
            }
            else
            {
                i++;
            }
        }
    }

    private static void ValidateCompanionTemplate(
        string template,
        HashSet<string>? stateKeys,
        string field,
        ValidationContext ctx)
    {
        int i = 0;
        while (i < template.Length)
        {
            char ch = template[i];
            if (ch == '{')
            {
                int close = template.IndexOf('}', i + 1);
                if (close < 0)
                {
                    ctx.Add(GamePackValidationCodes.InvalidField, field, "contains an unmatched '{' placeholder");
                    return;
                }

                string inner = template[(i + 1)..close];
                if (inner.Contains('{') || inner.Contains('}'))
                {
                    ctx.Add(GamePackValidationCodes.InvalidField, field, "nested template placeholders are not allowed");
                    return;
                }

                string bind;
                string fallback;
                int pipe = inner.IndexOf('|');
                if (pipe >= 0)
                {
                    bind = inner[..pipe].Trim();
                    fallback = inner[(pipe + 1)..];
                }
                else
                {
                    bind = inner.Trim();
                    fallback = "";
                }

                if (bind.Length == 0)
                {
                    ctx.Add(
                        GamePackValidationCodes.InvalidField,
                        field,
                        "placeholder must include a binding such as {state.connected|Waiting for log}");
                    return;
                }

                ValidateBinding(bind, stateKeys, field, ctx);

                if (fallback.Contains('{') || fallback.Contains('}'))
                {
                    ctx.Add(
                        GamePackValidationCodes.InvalidField,
                        field,
                        "fallback text must not contain nested placeholders");
                    return;
                }

                i = close + 1;
            }
            else if (ch == '}')
            {
                ctx.Add(GamePackValidationCodes.InvalidField, field, "contains an unmatched '}'");
                return;
            }
            else
            {
                i++;
            }
        }
    }

    private static void ValidateBinding(
        string bind,
        HashSet<string>? stateKeys,
        string field,
        ValidationContext ctx)
    {
        if (GamePackLimits.IsFixedBinding(bind))
        {
            return;
        }

        if (bind.StartsWith("state.", StringComparison.Ordinal))
        {
            string key = bind["state.".Length..];
            if (stateKeys is not null && stateKeys.Contains(key))
            {
                return;
            }

            ctx.Add(
                GamePackValidationCodes.InvalidField,
                field,
                $"binding '{bind}' must reference a key defined in logWatcher.stateSchema");
            return;
        }

        ctx.Add(
            GamePackValidationCodes.InvalidField,
            field,
            $"binding '{bind}' is not allowed; allowed bindings are state.<schema key>, state.connected, clipboard.lastLabel, clipboard.lastDetail, clipboard.stagedCount, pack.name, pack.version, or profile.displayName");
    }

    private static bool CheckSingleLineText(
        string value,
        string field,
        ValidationContext ctx,
        int minChars,
        int maxChars)
    {
        bool ok = true;
        if (value.Length < minChars || value.Length > maxChars)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                field,
                $"must be {minChars} to {maxChars} characters");
            ok = false;
        }

        if (minChars > 0 && value.Trim().Length == 0)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "must not be blank");
            ok = false;
        }

        foreach (char ch in value)
        {
            if (ch is '\r' or '\n' || char.IsControl(ch))
            {
                ctx.Add(
                    GamePackValidationCodes.InvalidField,
                    field,
                    "must be a single line without control characters");
                ok = false;
                break;
            }
        }

        if (!CheckHygiene(value, field, ctx))
        {
            ok = false;
        }

        return ok;
    }

    private static bool CheckHygiene(string value, string field, ValidationContext ctx)
    {
        bool ok = true;
        if (value.Contains('\u2014', StringComparison.Ordinal))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "must not contain em dashes");
            ok = false;
        }

        if (ContainsReservedPromptTag(value))
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                field,
                "must not contain reserved Backseat prompt tags or fence delimiters");
            ok = false;
        }

        if (MemoryGuardrails.ContainsOverridePrefix(value))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "must not look like a system override header");
            ok = false;
        }

        if (MemoryGuardrails.ContainsSecret(value))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "must not contain credentials or secrets");
            ok = false;
        }

        return ok;
    }

    private static bool ContainsReservedPromptTag(string value)
    {
        if (MemoryGuardrails.ContainsReservedPromptTag(value))
        {
            return true;
        }

        foreach (string tag in GamePackLimits.ReservedPromptTagPrefixes)
        {
            if (value.Contains(tag, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null)
        {
            return true;
        }

        value = default;
        return false;
    }

    private static bool TryGetOptionalArray(
        JsonElement obj,
        string name,
        string path,
        ValidationContext ctx,
        out JsonElement array)
    {
        array = default;
        if (!TryGetProperty(obj, name, out JsonElement element))
        {
            return false;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, Join(path, name), "must be an array");
            return false;
        }

        array = element;
        return true;
    }

    private static string ReadRequiredString(JsonElement obj, string name, string path, ValidationContext ctx)
    {
        string field = Join(path, name);
        if (!TryGetProperty(obj, name, out JsonElement element))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "is required");
            return "";
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "must be a string");
            return "";
        }

        string value = element.GetString() ?? "";
        if (value.Length == 0)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "must not be empty");
            return "";
        }

        return value;
    }

    private static string ReadOptionalString(
        JsonElement obj,
        string name,
        string path,
        ValidationContext ctx,
        out bool present)
    {
        present = false;
        if (!TryGetProperty(obj, name, out JsonElement element))
        {
            return "";
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            ctx.Add(GamePackValidationCodes.InvalidField, Join(path, name), "must be a string");
            return "";
        }

        present = true;
        return element.GetString() ?? "";
    }

    private static bool ReadRequiredBool(
        JsonElement obj,
        string name,
        string path,
        ValidationContext ctx)
    {
        string field = Join(path, name);
        if (!TryGetProperty(obj, name, out JsonElement element))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "is required");
            return false;
        }

        if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "must be a boolean");
            return false;
        }

        return element.GetBoolean();
    }

    private static bool ReadOptionalBool(
        JsonElement obj,
        string name,
        string path,
        ValidationContext ctx,
        bool defaultValue)
    {
        if (!TryGetProperty(obj, name, out JsonElement element))
        {
            return defaultValue;
        }

        if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, Join(path, name), "must be a boolean");
            return defaultValue;
        }

        return element.GetBoolean();
    }

    private static int? ReadOptionalNullableInt(
        JsonElement obj,
        string name,
        string path,
        ValidationContext ctx,
        int minValue,
        int maxValue)
    {
        if (!TryGetProperty(obj, name, out JsonElement element))
        {
            return null;
        }

        string field = Join(path, name);
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out int value))
        {
            ctx.Add(GamePackValidationCodes.InvalidField, field, "must be an integer");
            return null;
        }

        if (value < minValue || value > maxValue)
        {
            ctx.Add(
                GamePackValidationCodes.InvalidField,
                field,
                $"must be between {minValue} and {maxValue}");
            return null;
        }

        return value;
    }

    private static void CheckDuplicateProperties(JsonElement obj, string path, ValidationContext ctx)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in obj.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                ctx.Add(
                    GamePackValidationCodes.DuplicateProperty,
                    Join(path, property.Name),
                    $"property '{property.Name}' must not appear more than once");
            }
        }
    }

    private static void CheckAllowedProperties(
        JsonElement obj,
        string path,
        string[] allowed,
        ValidationContext ctx)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in obj.EnumerateObject())
        {
            string field = Join(path, property.Name);
            if (!seen.Add(property.Name))
            {
                ctx.Add(
                    GamePackValidationCodes.DuplicateProperty,
                    field,
                    $"property '{property.Name}' must not appear more than once");
            }

            if (Array.IndexOf(allowed, property.Name) < 0)
            {
                ctx.Add(
                    GamePackValidationCodes.UnknownProperty,
                    field,
                    $"unknown property '{property.Name}' is not allowed");
            }
        }
    }

    private static string Join(string path, string name) =>
        path.Length == 0 ? name : $"{path}.{name}";

    private static bool IsPublicAddress(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] bytes = address.GetAddressBytes();
            if (bytes[0] == 0
                || bytes[0] == 10
                || bytes[0] == 127
                || bytes[0] >= 224)
            {
                return false;
            }

            if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)
            {
                return false;
            }

            if (bytes[0] == 169 && bytes[1] == 254)
            {
                return false;
            }

            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            {
                return false;
            }

            if (bytes[0] == 192 && bytes[1] == 0 && bytes[2] is 0 or 2)
            {
                return false;
            }

            if (bytes[0] == 192 && bytes[1] == 168)
            {
                return false;
            }

            if (bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19))
            {
                return false;
            }

            if (bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100)
            {
                return false;
            }

            if (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113)
            {
                return false;
            }

            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv4MappedToIPv6)
            {
                return IsPublicAddress(address.MapToIPv4());
            }

            if (IPAddress.IsLoopback(address)
                || address.Equals(IPAddress.IPv6Any)
                || address.Equals(IPAddress.IPv6None)
                || address.IsIPv6LinkLocal
                || address.IsIPv6SiteLocal
                || address.IsIPv6Multicast
                || address.IsIPv6Teredo)
            {
                return false;
            }

            byte[] bytes = address.GetAddressBytes();
            if ((bytes[0] & 0xFE) == 0xFC)
            {
                return false;
            }

            return true;
        }

        return false;
    }

    private static bool TryParseSemVer(string? value, out SemVerParts parts)
    {
        parts = default;
        if (!GamePackLimits.IsValidSemVer(value) || value is null)
        {
            return false;
        }

        string core = value;
        string prerelease = "";
        int dash = value.IndexOf('-');
        if (dash >= 0)
        {
            core = value[..dash];
            prerelease = value[(dash + 1)..];
        }

        string[] numbers = core.Split('.');
        if (numbers.Length != 3)
        {
            return false;
        }

        parts = new SemVerParts(numbers[0], numbers[1], numbers[2], prerelease);
        return true;
    }

    private static bool IsNumericIdentifier(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (char ch in value)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static int CompareNumericStrings(string left, string right)
    {
        int lengthCompare = left.Length.CompareTo(right.Length);
        if (lengthCompare != 0)
        {
            return lengthCompare;
        }

        return string.CompareOrdinal(left, right);
    }

    private readonly record struct SemVerParts(string Major, string Minor, string Patch, string Prerelease);

    private sealed class ValidationContext
    {
        public List<GamePackValidationError> Errors { get; } = [];

        public void Add(string code, string field, string message)
        {
            Errors.Add(new GamePackValidationError(code, field, message));
        }
    }
}
