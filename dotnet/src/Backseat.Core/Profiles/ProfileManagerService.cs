using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Guides;
using Backseat.Core.Memory;
using Backseat.Core.Packs;
using Backseat.Core.Sessions;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Profiles;

internal static partial class ProfileRules
{
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "con",
        "prn",
        "aux",
        "nul",
        "com1",
        "com2",
        "com3",
        "com4",
        "com5",
        "com6",
        "com7",
        "com8",
        "com9",
        "lpt1",
        "lpt2",
        "lpt3",
        "lpt4",
        "lpt5",
        "lpt6",
        "lpt7",
        "lpt8",
        "lpt9",
    };

    private static readonly Regex NonKeyCharRegex = new(@"[^a-z0-9]+", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> ReservedProfileKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ProfilePolicies.GeneralKey,
        "poe2",
        "souls",
        "crpg",
        "coop",
    };

    public const string KeyFormatMessage =
        "Profile key must start with a lowercase letter or digit and use only lowercase letters, digits, - or _ (max 32 characters).";

    public const string ReservedDeviceNameMessage = "Profile key is a reserved Windows device name.";

    public const string MemorySchemaMessage = "Profile memory schema must be 'generic' or 'poe2'.";

    public static string NormalizeKey(string? key)
    {
        return (key ?? "").Trim();
    }

    public static string? ValidateKeyShape(string? rawKey)
    {
        string key = NormalizeKey(rawKey);
        if (key.Length == 0)
        {
            return "Profile key is required.";
        }

        if (!KeyRegex().IsMatch(key))
        {
            return KeyFormatMessage;
        }

        if (ReservedDeviceNames.Contains(key))
        {
            return ReservedDeviceNameMessage;
        }

        return null;
    }

    public static string ValidateDisplayName(string? rawDisplayName)
    {
        string displayName = (rawDisplayName ?? "").Trim();
        if (displayName.Length == 0)
        {
            throw new ProfileValidationException("Profile display name is required.");
        }

        if (displayName.Length > 60)
        {
            throw new ProfileValidationException("Profile display name must be 60 characters or fewer.");
        }

        foreach (char ch in displayName)
        {
            if (char.IsControl(ch))
            {
                throw new ProfileValidationException("Profile display name cannot contain control characters.");
            }
        }

        return displayName;
    }

    public static string ValidateMemorySchema(string? rawSchema)
    {
        string schema = (rawSchema ?? "").Trim();
        if (schema is not ("generic" or "poe2"))
        {
            throw new ProfileValidationException(MemorySchemaMessage);
        }

        return schema;
    }

    public static string SeedBaseKey(string? displayName)
    {
        string normalized = (displayName ?? "").Normalize(NormalizationForm.FormKD);
        var builder = new StringBuilder(normalized.Length);
        foreach (char ch in normalized)
        {
            if (ch <= 0x7F)
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }

        string key = NonKeyCharRegex.Replace(builder.ToString(), "-").Trim('-');
        if (key.Length > 32)
        {
            key = key[..32];
        }

        key = key.Trim('-');
        if (key.Length == 0 || ReservedDeviceNames.Contains(key))
        {
            key = "profile";
        }

        return key;
    }

    public static bool IsReservedKey(string? key) => ReservedProfileKeys.Contains(NormalizeKey(key));

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9_-]{0,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyRegex();
}

public sealed class ProfileManagerService : IProfileManager, IDisposable
{
    public const int MaxKeyLength = 32;
    public const int MaxDisplayNameLength = 60;

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly IProfileConfigStore _configStore;
    private readonly AppConfig _config;
    private readonly IOrchestrator _orchestrator;
    private readonly IMemoryService? _memory;
    private readonly IGuideService? _guides;
    private readonly IUiEventSink? _sink;
    private readonly IAtomicFileStore _fileStore;
    private readonly IGamePackStore? _packStore;
    private readonly TrustedResourceLinksStore? _resourceLinksStore;
    private readonly ILogger _logger;
    private readonly string _workspaceRoot;
    private readonly string _profilesDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;

    public ProfileManagerService(
        IProfileConfigStore configStore,
        IOrchestrator orchestrator,
        string workspaceRoot,
        IMemoryService? memory = null,
        IGuideService? guides = null,
        IUiEventSink? sink = null,
        IAtomicFileStore? fileStore = null,
        ILogger? logger = null,
        IGamePackStore? packStore = null,
        TrustedResourceLinksStore? resourceLinksStore = null)
    {
        ArgumentNullException.ThrowIfNull(configStore);
        ArgumentNullException.ThrowIfNull(orchestrator);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);

        _configStore = configStore;
        _config = configStore.Config;
        _orchestrator = orchestrator;
        _workspaceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        _profilesDirectory = Path.GetFullPath(Path.Combine(_workspaceRoot, "profiles"));
        _memory = memory;
        _guides = guides;
        _sink = sink;
        _fileStore = fileStore ?? new AtomicFileStore();
        _packStore = packStore;
        _resourceLinksStore = resourceLinksStore;
        _logger = logger ?? NullLogger.Instance;
    }

    public IReadOnlyList<ProfileTemplate> Templates => ProfileTemplateCatalog.Templates;

    public IReadOnlyList<ProfileRecord> List()
    {
        var records = new List<ProfileRecord>(_config.Profiles.Count);
        foreach (GameProfile profile in _config.Profiles.Values)
        {
            records.Add(ToRecord(profile));
        }

        return records;
    }

    public string SuggestKey(string? displayName)
    {
        string baseKey = ProfileRules.SeedBaseKey(displayName);
        if (!ProfileRules.IsReservedKey(baseKey) && ValidateKey(baseKey) is null)
        {
            return baseKey;
        }

        for (int suffix = 2; suffix <= 1000; suffix++)
        {
            string candidate = AppendSuffix(baseKey, suffix);
            if (!ProfileRules.IsReservedKey(candidate) && ValidateKey(candidate) is null)
            {
                return candidate;
            }
        }

        throw new ProfileValidationException("Could not generate a unique profile key.");
    }

    private static string AppendSuffix(string baseKey, int suffix)
    {
        string suffixText = "-" + suffix.ToString(CultureInfo.InvariantCulture);
        int maxBaseLength = Math.Max(1, MaxKeyLength - suffixText.Length - 1);
        string trimmedBase = baseKey.Length > maxBaseLength
            ? baseKey[..maxBaseLength].TrimEnd('-')
            : baseKey;
        if (trimmedBase.Length == 0)
        {
            trimmedBase = "profile";
        }

        return trimmedBase + suffixText;
    }

    public string? ValidateKey(string? key, string? ignoreExistingKey = null)
    {
        string normalized = ProfileRules.NormalizeKey(key);
        string? shapeError = ProfileRules.ValidateKeyShape(normalized);
        if (shapeError is not null)
        {
            return shapeError;
        }

        string? ignored = ignoreExistingKey is null ? null : ignoreExistingKey.Trim();
        foreach (string existingKey in _config.Profiles.Keys)
        {
            if (ignored is not null
                && string.Equals(existingKey, ignored, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(existingKey, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return $"A profile with key '{normalized}' already exists.";
            }
        }

        return null;
    }

    public async Task<ProfilePromptSnapshot> ReadPromptAsync(string key, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return await Task.Run(() => ReadPromptCore(key), ct).ConfigureAwait(false);
    }

    public async Task<ProfileRecord> CreateAsync(ProfileCreateRequest request, CancellationToken ct = default)
    {
        if (request is null)
        {
            throw new ProfileValidationException("Profile create request is required.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => CreateCoreAsync(request, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ProfileRecord> CreateCoreAsync(ProfileCreateRequest request, CancellationToken ct)
    {
        string templateId = string.IsNullOrWhiteSpace(request.TemplateId)
            ? "general"
            : request.TemplateId.Trim();
        ProfileTemplate template = ProfileTemplateCatalog.Find(templateId)
            ?? throw new ProfileValidationException($"Unknown profile template: '{templateId}'.");

        string displayName = ProfileRules.ValidateDisplayName(request.DisplayName);
        string key = ProfileRules.NormalizeKey(request.Key);
        string? keyError = ValidateKey(key);
        if (keyError is not null)
        {
            throw new ProfileValidationException(keyError);
        }

        string schema = ProfileRules.ValidateMemorySchema(
            string.IsNullOrWhiteSpace(request.MemorySchema)
                ? template.MemorySchema
                : request.MemorySchema);
        string promptContent = string.IsNullOrWhiteSpace(request.PromptContent)
            ? template.StarterPrompt
            : request.PromptContent;

        string promptPath = PromptFilePath(key);
        ValidateNewProfilePaths(key);
        ValidateNewPromptPathAvailable(key, promptPath);
        if (File.Exists(promptPath))
        {
            throw new ProfileValidationException($"A prompt file already exists for key '{key}'.");
        }

        GameProfile profile = BuildProfile(
            key,
            displayName,
            schema,
            template.WhisperPrompt.Trim(),
            promptPath,
            request.PackId);

        _fileStore.WriteText(promptPath, promptContent);
        try
        {
            await _configStore.AddProfileAsync(profile, ct).ConfigureAwait(false);
        }
        catch
        {
            TryDeleteFile(promptPath);
            throw;
        }

        _memory?.RegisterProfile(profile);
        await CompleteCreateAsync(profile, request.Activate).ConfigureAwait(false);
        return ToRecord(profile);
    }

    public async Task<ProfileRecord> CreateQuickGameProfileAsync(
        string gameName,
        bool activate = true,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gameName))
        {
            throw new ProfileValidationException("Game name is required.");
        }

        string displayName = ProfileRules.ValidateDisplayName(gameName);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => CreateQuickGameCoreAsync(displayName, activate, ct), ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ProfileRecord> CreateFromPackAsync(
        string packId,
        string? profileKey = null,
        string? displayName = null,
        CancellationToken ct = default)
    {
        if (_packStore is null)
        {
            throw new ProfileValidationException("Game pack support is not configured.");
        }

        string normalizedPackId = (packId ?? "").Trim();
        if (normalizedPackId.Length == 0)
        {
            throw new ProfileValidationException("Game pack id is required.");
        }

        if (!GamePackLimits.IsValidPackId(normalizedPackId))
        {
            throw new ProfileValidationException("Game pack id is invalid.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(
                    () => CreateFromPackCoreAsync(normalizedPackId, profileKey, displayName, ct),
                    ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ProfileRecord> CreateFromPackCoreAsync(
        string packId,
        string? profileKey,
        string? displayName,
        CancellationToken ct)
    {
        if (_packStore is null
            || !_packStore.TryGetInstalled(packId, out InstalledGamePack? pack))
        {
            throw new ProfileValidationException($"Unknown game pack: '{packId}'.");
        }

        string upstreamPrompt;
        try
        {
            upstreamPrompt = _packStore.ReadUpstreamPrompt(packId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ProfileValidationException(
                $"Could not read game pack '{packId}': {ex.Message}",
                ex);
        }

        GamePackManifest manifest = pack.Manifest;
        string resolvedDisplayName = ProfileRules.ValidateDisplayName(
            string.IsNullOrWhiteSpace(displayName) ? manifest.Name : displayName);
        string key = string.IsNullOrWhiteSpace(profileKey)
            ? SuggestKey(resolvedDisplayName)
            : ProfileRules.NormalizeKey(profileKey);
        string? keyError = ValidateKey(key);
        if (keyError is not null)
        {
            throw new ProfileValidationException(keyError);
        }

        string promptPath = PromptFilePath(key);
        ValidateNewProfilePaths(key);
        ValidateNewPromptPathAvailable(key, promptPath);
        if (File.Exists(promptPath))
        {
            throw new ProfileValidationException($"A prompt file already exists for key '{key}'.");
        }

        GameProfile profile = BuildProfile(
            key,
            resolvedDisplayName,
            "generic",
            (manifest.WhisperPrompt ?? "").Trim(),
            promptPath,
            manifest.Id);

        _fileStore.WriteText(promptPath, upstreamPrompt);
        try
        {
            await _configStore.AddProfileAsync(profile, ct).ConfigureAwait(false);
        }
        catch
        {
            TryDeleteFile(promptPath);
            throw;
        }

        _memory?.RegisterProfile(profile);
        EnsureGameMemoryWorkspaceReady(profile.Key);

        if (manifest.TrustedSites is { Count: > 0 })
        {
            try
            {
                TrustedResourceLinksStore resourceStore = _resourceLinksStore
                    ?? new TrustedResourceLinksStore(
                        Path.Combine(_profilesDirectory, "memory"),
                        _fileStore,
                        _logger);
                string markdown = TrustedResourceLinksStore.FormatPackTrustedSitesMarkdown(
                    manifest.Name,
                    manifest.TrustedSites);
                resourceStore.Save(profile.Key, markdown, profile.DisplayName);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(
                    ex,
                    "Could not seed RESOURCES.md for game pack profile '{Profile}': {Reason}",
                    profile.Key,
                    ex.Message);
            }
        }

        await CompleteCreateAsync(profile, activate: false).ConfigureAwait(false);
        return ToRecord(profile);
    }

    private async Task<ProfileRecord> CreateQuickGameCoreAsync(
        string displayName,
        bool activate,
        CancellationToken ct)
    {
        string key = SuggestQuickGameKey(displayName);
        string prompt = ProfileTemplateCatalog.BuildQuickGamePrompt(displayName);
        ProfileRecord record = await CreateCoreAsync(
                new ProfileCreateRequest
                {
                    DisplayName = displayName,
                    Key = key,
                    TemplateId = "general",
                    MemorySchema = "generic",
                    PromptContent = prompt,
                    Activate = activate,
                },
                ct)
            .ConfigureAwait(false);

        if (ProfilePolicies.SupportsMemory(record.Key))
        {
            EnsureGameMemoryWorkspaceReady(record.Key);
        }

        return record;
    }

    private string SuggestQuickGameKey(string displayName)
    {
        string baseKey = ProfileRules.SeedBaseKey(displayName);
        if (IsQuickGameKeyAvailable(baseKey))
        {
            return baseKey;
        }

        for (int suffix = 2; suffix <= 1000; suffix++)
        {
            string candidate = AppendSuffix(baseKey, suffix);
            if (IsQuickGameKeyAvailable(candidate))
            {
                return candidate;
            }
        }

        throw new ProfileValidationException("Could not generate a unique profile key.");
    }

    private bool IsQuickGameKeyAvailable(string candidate)
    {
        if (ProfileRules.IsReservedKey(candidate) || ValidateKey(candidate) is not null)
        {
            return false;
        }

        foreach (string fileName in new[]
                 {
                     $"{candidate}.md",
                     $"{candidate}_gear.md",
                     $"{candidate}_character.json",
                     $"{candidate}_handoff.md",
                 })
        {
            if (File.Exists(Path.GetFullPath(Path.Combine(_profilesDirectory, fileName))))
            {
                return false;
            }
        }

        return true;
    }

    private void EnsureGameMemoryWorkspaceReady(string key)
    {
        string safeKey = ChatSessionPath.SafeProfileKey(key);
        string memoryDirectory = Path.GetFullPath(Path.Combine(_profilesDirectory, "memory", safeKey));
        string indexPath = Path.Combine(memoryDirectory, "MEMORY.md");
        if (!File.Exists(indexPath))
        {
            _fileStore.WriteText(indexPath, "");
        }
    }

    public async Task<ProfileRecord> DuplicateAsync(ProfileDuplicateRequest request, CancellationToken ct = default)
    {
        if (request is null)
        {
            throw new ProfileValidationException("Profile duplicate request is required.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => DuplicateCoreAsync(request, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ProfileRecord> DuplicateCoreAsync(ProfileDuplicateRequest request, CancellationToken ct)
    {
        string sourceKey = ProfileRules.NormalizeKey(request.SourceKey);
        if (sourceKey.Length == 0
            || !_config.Profiles.TryGetValue(sourceKey, out GameProfile? source))
        {
            throw new ProfileValidationException($"Unknown profile: '{sourceKey}'");
        }

        string displayName = ProfileRules.ValidateDisplayName(request.DisplayName);
        string key = ProfileRules.NormalizeKey(request.Key);
        string? keyError = ValidateKey(key);
        if (keyError is not null)
        {
            throw new ProfileValidationException(keyError);
        }

        string schema = ProfileRules.ValidateMemorySchema(source.MemorySchema);

        string sourceContent;
        if (!string.IsNullOrWhiteSpace(source.PromptFile))
        {
            string sourcePath = ResolveConfinedPrompt(source.PromptFile);
            sourceContent = File.Exists(sourcePath)
                ? ReadStrictText(sourcePath)
                : source.SystemPrompt ?? "";
        }
        else
        {
            sourceContent = source.SystemPrompt ?? "";
        }

        string promptPath = PromptFilePath(key);
        ValidateNewProfilePaths(key);
        ValidateNewPromptPathAvailable(key, promptPath);
        if (File.Exists(promptPath))
        {
            throw new ProfileValidationException($"A prompt file already exists for key '{key}'.");
        }

        GameProfile profile = BuildProfile(
            key,
            displayName,
            schema,
            (source.WhisperPrompt ?? "").Trim(),
            promptPath,
            source.PackId);

        _fileStore.WriteText(promptPath, sourceContent);
        try
        {
            await _configStore.AddProfileAsync(profile, ct).ConfigureAwait(false);
        }
        catch
        {
            TryDeleteFile(promptPath);
            throw;
        }

        _memory?.RegisterProfile(profile);
        await CompleteCreateAsync(profile, request.Activate).ConfigureAwait(false);
        return ToRecord(profile);
    }

    public async Task<ProfileRecord> UpdateAsync(
        string key,
        ProfileUpdateRequest request,
        CancellationToken ct = default)
    {
        if (request is null)
        {
            throw new ProfileValidationException("Profile update request is required.");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => UpdateCoreAsync(key, request, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ProfileRecord> UpdateCoreAsync(
        string key,
        ProfileUpdateRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(key) || !_config.Profiles.TryGetValue(key, out GameProfile? profile))
        {
            throw new ProfileValidationException($"Unknown profile: '{key}'");
        }

        string? newDisplayName = null;
        if (request.DisplayName is not null)
        {
            string validatedDisplayName = ProfileRules.ValidateDisplayName(request.DisplayName);
            if (!string.Equals(validatedDisplayName, profile.DisplayName, StringComparison.Ordinal))
            {
                newDisplayName = validatedDisplayName;
            }
        }

        if (request.PromptContent is not null)
        {
            string promptPath = ResolveConfinedPrompt(profile.PromptFile);
            _fileStore.WriteText(promptPath, request.PromptContent);

            if (_guides is not null)
            {
                try
                {
                    _guides.SyncManualPrompt(key, request.PromptContent);
                }
                catch (Exception ex) when (
                    ex is GuideException
                        or IOException
                        or UnauthorizedAccessException
                        or NotSupportedException)
                {
                    _logger.LogWarning(
                        ex,
                        "Could not sync active guide for profile {Profile}: {Reason}",
                        key,
                        ex.Message);
                }
            }

            await _orchestrator.ReloadProfilePromptAsync(key, request.PromptContent).ConfigureAwait(false);
        }

        if (newDisplayName is not null)
        {
            await _configStore.UpdateProfileDisplayNameAsync(key, newDisplayName, ct).ConfigureAwait(false);
            profile.DisplayName = newDisplayName;
            _sink?.EmitProfilesUpdated(SnapshotBuilder.ProfileSummaries(_config));
        }

        return ToRecord(profile);
    }

    public async Task<ProfileDeleteResult> DeleteAsync(string key, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => DeleteCoreAsync(key, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ProfileDeleteResult> DeleteCoreAsync(string key, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(key) || !_config.Profiles.TryGetValue(key, out GameProfile? profile))
        {
            throw new ProfileValidationException($"Unknown profile: '{key}'");
        }

        if (_config.Profiles.Count <= 1)
        {
            throw new ProfileValidationException("At least one profile must remain.");
        }

        string? fallbackKey = null;
        foreach (string candidate in _config.Profiles.Keys)
        {
            if (!string.Equals(candidate, key, StringComparison.Ordinal))
            {
                fallbackKey = candidate;
                break;
            }
        }

        if (fallbackKey is null)
        {
            throw new ProfileValidationException("At least one profile must remain.");
        }

        bool isActive = string.Equals(_config.ActiveProfileKey, key, StringComparison.Ordinal);
        if (isActive)
        {
            await _orchestrator.SwitchProfileToAsync(fallbackKey).ConfigureAwait(false);
        }

        await _configStore.RemoveProfileAsync(key, fallbackKey, ct).ConfigureAwait(false);
        _memory?.UnregisterProfile(key);

        bool promptFileDeleted = TryDeletePromptFile(key, profile);
        _sink?.EmitProfilesUpdated(SnapshotBuilder.ProfileSummaries(_config));

        return new ProfileDeleteResult
        {
            DeletedKey = key,
            ActiveProfileKey = _config.ActiveProfileKey,
            PromptFileDeleted = promptFileDeleted,
            RemainingCount = _config.Profiles.Count,
        };
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _gate.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    private ProfilePromptSnapshot ReadPromptCore(string key)
    {
        if (string.IsNullOrEmpty(key) || !_config.Profiles.TryGetValue(key, out GameProfile? profile))
        {
            throw new ProfileValidationException($"Unknown profile: '{key}'");
        }

        string promptPath = ResolveConfinedPrompt(profile.PromptFile);
        string content = File.Exists(promptPath) ? ReadStrictText(promptPath) : "";
        return new ProfilePromptSnapshot
        {
            Key = profile.Key,
            DisplayName = profile.DisplayName,
            PromptFile = promptPath,
            Content = content,
        };
    }

    private async Task CompleteCreateAsync(GameProfile profile, bool activate)
    {
        if (activate)
        {
            try
            {
                await _orchestrator.SwitchProfileToAsync(profile.Key).ConfigureAwait(false);
            }
            finally
            {
                _sink?.EmitProfilesUpdated(SnapshotBuilder.ProfileSummaries(_config));
            }
        }
        else
        {
            _sink?.EmitProfilesUpdated(SnapshotBuilder.ProfileSummaries(_config));
        }
    }

    private GameProfile BuildProfile(
        string key,
        string displayName,
        string schema,
        string whisperPrompt,
        string promptPath,
        string? packId = null)
    {
        return new GameProfile(key, displayName)
        {
            SystemPrompt = "",
            WhisperPrompt = whisperPrompt,
            PromptFile = promptPath,
            GearFile = string.Equals(schema, "poe2", StringComparison.Ordinal)
                ? Path.GetFullPath(Path.Combine(_profilesDirectory, $"{key}_gear.md"))
                : "",
            CharacterFile = Path.GetFullPath(Path.Combine(_profilesDirectory, $"{key}_character.json")),
            HandoffFile = Path.GetFullPath(Path.Combine(_profilesDirectory, $"{key}_handoff.md")),
            MemorySchema = schema,
            PackId = ValidatePackId(packId),
        };
    }

    private static string ValidatePackId(string? rawPackId)
    {
        string packId = (rawPackId ?? "").Trim();
        if (packId.Length > 0 && !GamePackLimits.IsValidPackId(packId))
        {
            throw new ProfileValidationException("Game pack id is invalid.");
        }

        return packId;
    }

    private string PromptFilePath(string key)
    {
        return Path.GetFullPath(Path.Combine(_profilesDirectory, $"{key}.md"));
    }

    private string ResolveConfinedPrompt(string? rawPath)
    {
        try
        {
            return GuidePath.ConfinePromptPath(_workspaceRoot, rawPath ?? "");
        }
        catch (GuideException ex)
        {
            throw new ProfileValidationException(ex.Message, ex);
        }
    }

    private void ValidateNewProfilePaths(string key)
    {
        ValidateGeneratedPath($"{key}.md");
        ValidateGeneratedPath($"{key}_gear.md");
        ValidateGeneratedPath($"{key}_character.json");
        ValidateGeneratedPath($"{key}_handoff.md");
    }

    private void ValidateGeneratedPath(string fileName)
    {
        try
        {
            _ = GuidePath.ConfinePromptPath(_workspaceRoot, "profiles/" + fileName);
        }
        catch (GuideException ex)
        {
            throw new ProfileValidationException(ex.Message, ex);
        }
    }

    private void ValidateNewPromptPathAvailable(string key, string promptPath)
    {
        string fileName = Path.GetFileName(promptPath);
        if (IsProtectedGeneratedName(fileName))
        {
            throw new ProfileValidationException(
                $"Profile key '{key}' collides with a generated profile file '{fileName}'.");
        }

        foreach (GameProfile other in _config.Profiles.Values)
        {
            if (ReferencesPath(other.PromptFile, promptPath)
                || ReferencesPath(other.GearFile, promptPath)
                || ReferencesPath(other.CharacterFile, promptPath)
                || ReferencesPath(other.HandoffFile, promptPath))
            {
                throw new ProfileValidationException(
                    $"Profile key '{key}' collides with profile file '{fileName}' used by profile '{other.Key}'.");
            }
        }
    }

    private bool ReferencesPath(string? rawPath, string targetFullPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        try
        {
            string? resolved = GuidePath.PromptPath(_workspaceRoot, rawPath);
            return resolved is not null
                && string.Equals(resolved, targetFullPath, GuidePath.PathComparison);
        }
        catch (Exception ex) when (
            ex is GuideException
                or ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return false;
        }
    }

    private static string ReadStrictText(string path)
    {
        try
        {
            return StrictUtf8.GetString(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (
            ex is DecoderFallbackException
                or IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException)
        {
            throw new ProfileValidationException($"Could not read profile prompt: {ex.Message}", ex);
        }
    }

    private bool TryDeletePromptFile(string deletedKey, GameProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.PromptFile))
        {
            return false;
        }

        string fullPath;
        try
        {
            string? resolved = GuidePath.PromptPath(_workspaceRoot, profile.PromptFile);
            if (resolved is null)
            {
                return false;
            }

            fullPath = resolved;
        }
        catch (GuideException ex)
        {
            _logger.LogDebug(ex, "Skipping prompt file removal for profile {Profile}", deletedKey);
            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _logger.LogDebug(ex, "Skipping prompt file removal for profile {Profile}", deletedKey);
            return false;
        }

        if (!GuidePath.IsStrictlyWithin(_profilesDirectory, fullPath))
        {
            return false;
        }

        string fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrEmpty(fileName) || IsProtectedGeneratedName(fileName))
        {
            return false;
        }

        if (IsInHiddenStateDirectory(_profilesDirectory, fullPath))
        {
            return false;
        }

        if (!File.Exists(fullPath) || IsPromptReferenced(deletedKey, fullPath))
        {
            return false;
        }

        try
        {
            File.Delete(fullPath);
            return true;
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException)
        {
            _logger.LogWarning(
                ex,
                "Could not delete prompt file for profile {Profile}: {Reason}",
                deletedKey,
                ex.Message);
            return false;
        }
    }

    private bool IsPromptReferenced(string deletedKey, string fullPath)
    {
        foreach (GameProfile other in _config.Profiles.Values)
        {
            if (string.Equals(other.Key, deletedKey, StringComparison.Ordinal))
            {
                continue;
            }

            if (ReferencesPath(other.PromptFile, fullPath)
                || ReferencesPath(other.GearFile, fullPath)
                || ReferencesPath(other.CharacterFile, fullPath)
                || ReferencesPath(other.HandoffFile, fullPath))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProtectedGeneratedName(string fileName)
    {
        return fileName.EndsWith("_gear.md", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith("_character.json", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith("_handoff.md", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInHiddenStateDirectory(string profilesDirectory, string fullPath)
    {
        string relative;
        try
        {
            relative = Path.GetRelativePath(profilesDirectory, fullPath);
        }
        catch (ArgumentException)
        {
            return true;
        }

        string[] segments = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for (int index = 0; index < segments.Length - 1; index++)
        {
            if (string.Equals(segments[index], ".backseat-history", StringComparison.OrdinalIgnoreCase)
                || string.Equals(segments[index], ".backseat-sessions", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Best-effort rollback of the newly written prompt file.
        }
    }

    private ProfileRecord ToRecord(GameProfile profile)
    {
        return new ProfileRecord
        {
            Key = profile.Key,
            DisplayName = profile.DisplayName,
            MemorySchema = profile.MemorySchema,
            PromptFile = profile.PromptFile ?? "",
            GearFile = profile.GearFile ?? "",
            PackId = profile.PackId ?? "",
            IsActive = string.Equals(profile.Key, _config.ActiveProfileKey, StringComparison.Ordinal),
        };
    }
}
