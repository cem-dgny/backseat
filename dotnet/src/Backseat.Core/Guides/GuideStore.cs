using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Guides;

public sealed record GuideListState
{
    public string ProfileKey { get; init; } = "";

    public string? ActiveGuideId { get; init; }

    public IReadOnlyList<GuideSummary> Guides { get; init; } = [];
}

/// <summary>
/// Per-profile build guide file and index manager confined to a workspace root, with parity to
/// <c>game_copilot.ui.guides.GuideStore</c>.
/// </summary>
public sealed class GuideStore : IGuideService
{
    private static readonly JsonSerializerOptions IndexJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Maps raw guide provenance (local paths, file names, links) to short player-facing labels.
    /// </summary>
    public static string FriendlySourceLabel(string? source)
    {
        string raw = (source ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            return "Build guide";
        }

        if (raw.Contains("pobb.in", StringComparison.OrdinalIgnoreCase))
        {
            return "Imported from pobb.in";
        }

        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return "Imported from link";
        }

        string normalized = raw.Replace('\\', '/');
        if (normalized.Contains("profiles/", StringComparison.OrdinalIgnoreCase))
        {
            return "Saved in this profile";
        }

        if (LooksLikePathOrFileName(raw))
        {
            return "Imported file";
        }

        return raw;
    }

    private static bool LooksLikePathOrFileName(string value)
    {
        if (value.Contains('/') || value.Contains('\\') || value.Contains(':') || value.Contains(','))
        {
            return true;
        }

        int dot = value.LastIndexOf('.');
        if (dot <= 0 || dot >= value.Length - 1)
        {
            return false;
        }

        string extension = value[(dot + 1)..];
        if (extension.Length > 8)
        {
            return false;
        }

        foreach (char character in extension)
        {
            if (!char.IsLetterOrDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    private readonly string _root;
    private readonly Func<string, GameProfile?> _profiles;
    private readonly IAtomicFileStore _fileStore;
    private readonly IClock _clock;
    private readonly Func<string, string, Task>? _onPromptUpdated;
    private readonly ILogger _logger;

    public GuideStore(
        string workspaceRoot,
        Func<string, GameProfile?> profileResolver,
        IAtomicFileStore? atomicFileStore = null,
        IClock? clock = null,
        Func<string, string, Task>? onPromptUpdated = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(profileResolver);

        _root = GuidePath.NormalizeRoot(workspaceRoot);
        _profiles = profileResolver;
        _fileStore = atomicFileStore ?? new GuideAtomicFileStore();
        _clock = clock ?? new SystemClock();
        _onPromptUpdated = onPromptUpdated;
        _logger = logger ?? NullLogger.Instance;
    }

    public GuideStore(
        string workspaceRoot,
        IReadOnlyDictionary<string, GameProfile> profiles,
        IAtomicFileStore? atomicFileStore = null,
        IClock? clock = null,
        Func<string, string, Task>? onPromptUpdated = null,
        ILogger? logger = null)
        : this(
            workspaceRoot,
            key => profiles is not null && profiles.TryGetValue(key, out GameProfile? profile) ? profile : null,
            atomicFileStore,
            clock,
            onPromptUpdated,
            logger)
    {
        ArgumentNullException.ThrowIfNull(profiles);
    }

    public string WorkspaceRoot => _root;

    public GuideListState ListState(string profileKey)
    {
        GameProfile profile = RequireProfile(profileKey);
        string guideDir = GuidePath.GuideDirectory(_root, profileKey);
        string? promptPath = GuidePath.PromptPath(_root, profile.PromptFile);

        GuideIndex index;
        if (!IndexExists(guideDir))
        {
            index = SeedFromPrompt(profile, guideDir, promptPath) ?? new GuideIndex();
        }
        else
        {
            index = ReadIndex(guideDir);
        }

        return new GuideListState
        {
            ProfileKey = profileKey,
            ActiveGuideId = index.ActiveId,
            Guides = Summaries(guideDir, index),
        };
    }

    public IReadOnlyList<GuideSummary> List(string profileKey)
    {
        return ListState(profileKey).Guides;
    }

    public async Task<GuideMutation> CreateAsync(string profileKey, GuideWritePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        GameProfile profile = RequireProfile(profileKey);
        GuideImport imported = BuildGuideImporter.Import(payload.Content, payload.Files, profile);
        if (imported.Markdown.Trim().Length == 0)
        {
            throw new GuideValidationException("Guide content or files must not be empty");
        }

        string guideDir = GuidePath.GuideDirectory(_root, profileKey);
        string? promptPath = GuidePath.PromptPath(_root, profile.PromptFile);
        if (payload.Activate && promptPath is null)
        {
            throw new GuideValidationException(GuidePath.PromptNotConfiguredMessage);
        }

        GuideIndex index = IndexExists(guideDir) ? ReadIndex(guideDir) : new GuideIndex();
        string normalized = GuidePrompts.NormalizeGuideMarkdown(profile, imported.Markdown, promptPath);
        if (normalized.Length == 0)
        {
            throw new GuideValidationException("Guide content or files must not be empty");
        }

        string trimmedName = (payload.Name ?? "").Trim();
        string guideName = trimmedName.Length > 0
            ? trimmedName
            : (imported.InferredName.Length > 0
                ? imported.InferredName
                : $"{profile.DisplayName} Guide");
        string guideSource = FriendlySourceLabel(
            payload.Source is not null
                ? payload.Source
                : imported.InferredSource);

        string slug = UniqueSlug(guideDir, guideName, index);
        string guidePath = GuidePath.GuideFilePath(guideDir, slug);
        string guideContent = StripPlayerProfileSection(normalized);
        WriteAtomic(guidePath, guideContent);

        var entry = new GuideEntry
        {
            Id = slug,
            Name = guideName,
            Source = guideSource,
            UpdatedAt = _clock.UnixSeconds,
        };
        index.Guides.Add(entry);
        if (payload.Activate)
        {
            SyncPromptFile(promptPath, guideContent);
            index.ActiveId = slug;
        }

        WriteIndex(guideDir, index);
        GuideMutation mutation = BuildMutation(
            guideDir,
            index,
            promptPath,
            guide: entry,
            deletedId: null,
            promptChanged: payload.Activate);
        if (mutation.PromptChanged)
        {
            await NotifyPromptUpdatedAsync(profileKey, mutation.Content).ConfigureAwait(false);
        }

        return mutation;
    }

    public async Task<GuideMutation> UpdateAsync(
        string profileKey,
        string guideId,
        GuideWritePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        GameProfile profile = RequireProfile(profileKey);
        GuidePath.EnsureValidGuideId(guideId);

        string guideDir = GuidePath.GuideDirectory(_root, profileKey);
        string? promptPath = GuidePath.PromptPath(_root, profile.PromptFile);
        GuideIndex index = IndexExists(guideDir) ? ReadIndex(guideDir) : new GuideIndex();
        GuideEntry? entry = FindEntry(index, guideId);
        if (entry is null)
        {
            throw new GuideNotFoundException($"Guide not found: {guideId}");
        }

        bool contentProvided = payload.Content is not null || payload.Files is not null;
        bool promptChanged = false;
        string normalized = "";
        if (contentProvided)
        {
            GuideImport imported = BuildGuideImporter.Import(payload.Content, payload.Files, profile);
            if (imported.Markdown.Trim().Length == 0)
            {
                throw new GuideValidationException("Guide content or files must not be empty");
            }

            normalized = GuidePrompts.NormalizeGuideMarkdown(profile, imported.Markdown, promptPath);
            if (normalized.Length == 0)
            {
                throw new GuideValidationException("Guide content or files must not be empty");
            }
        }

        string trimmedName = (payload.Name ?? "").Trim();
        bool nameProvided = trimmedName.Length > 0;
        if (nameProvided)
        {
            entry.Name = trimmedName;
        }

        if (contentProvided)
        {
            string guidePath = GuidePath.GuideFilePath(guideDir, guideId);
            string guideContent = StripPlayerProfileSection(normalized);
            WriteAtomic(guidePath, guideContent);
            entry.UpdatedAt = _clock.UnixSeconds;
            if (payload.Source is not null)
            {
                entry.Source = FriendlySourceLabel(payload.Source);
            }
            else if (payload.Files is not null)
            {
                var fileNames = new List<string>();
                foreach (GuideFilePayload item in payload.Files)
                {
                    string fileName = (item.Name ?? "").Trim();
                    if (fileName.Length > 0)
                    {
                        fileNames.Add(fileName);
                    }
                }

                entry.Source = FriendlySourceLabel(string.Join(", ", fileNames));
            }

            if (string.Equals(index.ActiveId, guideId, StringComparison.Ordinal))
            {
                SyncPromptFile(promptPath, guideContent);
                promptChanged = true;
            }
        }
        else if (payload.Source is not null)
        {
            entry.Source = FriendlySourceLabel(payload.Source);
        }

        if (nameProvided)
        {
            entry.UpdatedAt = _clock.UnixSeconds;
        }

        WriteIndex(guideDir, index);
        GuideMutation mutation = BuildMutation(
            guideDir,
            index,
            promptPath,
            guide: entry,
            deletedId: null,
            promptChanged: promptChanged);
        if (promptChanged)
        {
            await NotifyPromptUpdatedAsync(profileKey, mutation.Content).ConfigureAwait(false);
        }

        return mutation;
    }

    public async Task<GuideMutation> ActivateAsync(string profileKey, string guideId)
    {
        GameProfile profile = RequireProfile(profileKey);
        GuidePath.EnsureValidGuideId(guideId);

        string guideDir = GuidePath.GuideDirectory(_root, profileKey);
        string? promptPath = GuidePath.PromptPath(_root, profile.PromptFile);
        if (!IndexExists(guideDir))
        {
            throw new GuideNotFoundException($"Guide not found: {guideId}");
        }

        GuideIndex index = ReadIndex(guideDir);
        GuideEntry? entry = FindEntry(index, guideId);
        if (entry is null)
        {
            throw new GuideNotFoundException($"Guide not found: {guideId}");
        }

        string content = StripPlayerProfileSection(ReadGuideFile(guideDir, guideId));
        SyncPromptFile(promptPath, content);
        index.ActiveId = guideId;
        WriteIndex(guideDir, index);

        GuideMutation mutation = BuildMutation(
            guideDir,
            index,
            promptPath,
            guide: entry,
            deletedId: null,
            promptChanged: true);
        await NotifyPromptUpdatedAsync(profileKey, content).ConfigureAwait(false);
        return mutation;
    }

    public async Task<GuideMutation> DeleteAsync(string profileKey, string guideId)
    {
        GameProfile profile = RequireProfile(profileKey);
        GuidePath.EnsureValidGuideId(guideId);

        string guideDir = GuidePath.GuideDirectory(_root, profileKey);
        string? promptPath = GuidePath.PromptPath(_root, profile.PromptFile);
        if (!IndexExists(guideDir))
        {
            throw new GuideNotFoundException($"Guide not found: {guideId}");
        }

        GuideIndex index = ReadIndex(guideDir);
        int deletedIndex = index.Guides.FindIndex(entry =>
            string.Equals(entry.Id, guideId, StringComparison.Ordinal));
        if (deletedIndex < 0)
        {
            throw new GuideNotFoundException($"Guide not found: {guideId}");
        }

        bool wasActive = string.Equals(index.ActiveId, guideId, StringComparison.Ordinal);
        string filePath = GuidePath.GuideFilePath(guideDir, guideId);
        File.Delete(filePath);

        index.Guides.RemoveAt(deletedIndex);
        bool promptChanged = false;
        string? nextGuideId = index.ActiveId;
        if (wasActive)
        {
            if (index.Guides.Count > 0)
            {
                GuideEntry nextEntry = index.Guides[Math.Min(deletedIndex, index.Guides.Count - 1)];
                nextGuideId = nextEntry.Id;
                string nextContent = StripPlayerProfileSection(ReadGuideFile(guideDir, nextEntry.Id));
                SyncPromptFile(promptPath, nextContent);
                index.ActiveId = nextEntry.Id;
                promptChanged = true;
            }
            else
            {
                nextGuideId = null;
                index.ActiveId = null;
                string baseHeader = GuidePrompts.ExistingBaseHeader(promptPath)
                    ?? GuidePrompts.DefaultBaseHeader(profile);
                SyncPromptFile(
                    promptPath,
                    StripPlayerProfileSection(baseHeader.TrimEnd() + "\n"));
                promptChanged = true;
            }
        }

        WriteIndex(guideDir, index);
        GuideMutation mutation = BuildMutation(
            guideDir,
            index,
            promptPath,
            guide: null,
            deletedId: guideId,
            promptChanged: promptChanged);
        if (promptChanged)
        {
            await NotifyPromptUpdatedAsync(profileKey, mutation.Content).ConfigureAwait(false);
        }

        return mutation;
    }

    /// <summary>
    /// Syncs manual Markdown edits back into the active guide file. Missing or corrupt guides
    /// are a no-op, matching Python <c>sync_manual_prompt</c>.
    /// </summary>
    public void SyncManualPrompt(string profileKey, string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        _ = RequireProfile(profileKey);
        string guideDir = GuidePath.GuideDirectory(_root, profileKey);
        if (!IndexExists(guideDir))
        {
            return;
        }

        GuideIndex index = ReadIndex(guideDir);
        string? activeId = index.ActiveId;
        if (activeId is null || !GuidePath.IsValidGuideId(activeId))
        {
            return;
        }

        GuideEntry? entry = FindEntry(index, activeId);
        if (entry is null)
        {
            return;
        }

        try
        {
            string guidePath = GuidePath.GuideFilePath(guideDir, activeId);
            WriteAtomic(guidePath, StripPlayerProfileSection(content));
            entry.UpdatedAt = _clock.UnixSeconds;
            WriteIndex(guideDir, index);
        }
        catch (Exception ex) when (
            ex is GuideException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(
                ex,
                "Could not sync active guide {GuideId} for profile {ProfileKey}",
                activeId,
                profileKey);
        }
    }

    private GameProfile RequireProfile(string profileKey)
    {
        if (string.IsNullOrEmpty(profileKey))
        {
            throw new GuideNotFoundException($"Unknown profile: {profileKey}");
        }

        GameProfile? profile = _profiles(profileKey);
        if (profile is null)
        {
            throw new GuideNotFoundException($"Unknown profile: {profileKey}");
        }

        return profile;
    }

    private Task NotifyPromptUpdatedAsync(string profileKey, string content)
    {
        return _onPromptUpdated is null
            ? Task.CompletedTask
            : _onPromptUpdated(profileKey, content);
    }

    private void WriteAtomic(string path, string content)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _fileStore.WriteText(path, content);
    }

    private static string IndexFilePath(string guideDir)
    {
        return Path.Combine(guideDir, "index.json");
    }

    private static bool IndexExists(string guideDir)
    {
        return File.Exists(IndexFilePath(guideDir));
    }

    private GuideIndex ReadIndex(string guideDir)
    {
        string indexPath = IndexFilePath(guideDir);
        if (!File.Exists(indexPath))
        {
            return new GuideIndex();
        }

        string raw;
        try
        {
            raw = File.ReadAllText(indexPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Could not read guide index {Path}", indexPath);
            return new GuideIndex();
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(raw);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Could not read guide index {Path}", indexPath);
            return new GuideIndex();
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new GuideIndex();
            }

            var index = new GuideIndex();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            JsonElement? rawGuides = Property(root, "guides");
            if (rawGuides is not null && rawGuides.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in rawGuides.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    string guideId = CoerceIndexString(Property(item, "id"), "");
                    if (!GuidePath.IsValidGuideId(guideId) || !seen.Add(guideId))
                    {
                        continue;
                    }

                    string name = CoerceIndexString(Property(item, "name"), guideId);
                    string source = FriendlySourceLabel(CoerceIndexString(Property(item, "source"), ""));
                    double updatedAt = CoerceUpdatedAt(Property(item, "updated_at"));
                    index.Guides.Add(new GuideEntry
                    {
                        Id = guideId,
                        Name = name.Length > 0 ? name : guideId,
                        Source = source,
                        UpdatedAt = updatedAt,
                    });
                }
            }

            JsonElement? activeRaw = Property(root, "active_id");
            string? activeId = activeRaw is not null && activeRaw.Value.ValueKind == JsonValueKind.String
                ? activeRaw.Value.GetString()
                : null;
            if (activeId is not null && !seen.Contains(activeId))
            {
                activeId = null;
            }

            index.ActiveId = activeId;
            return index;
        }
    }

    private void WriteIndex(string guideDir, GuideIndex index)
    {
        var document = new IndexDocument
        {
            ActiveId = index.ActiveId,
            Guides = index.Guides
                .Select(entry => new IndexGuideDocument
                {
                    Id = entry.Id,
                    Name = entry.Name,
                    Source = entry.Source,
                    UpdatedAt = entry.UpdatedAt,
                    FileName = $"{entry.Id}.md",
                })
                .ToList(),
        };
        string json = JsonSerializer.Serialize(document, IndexJsonOptions)
            .Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
        WriteAtomic(IndexFilePath(guideDir), json);
    }

    private static JsonElement? Property(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return element.TryGetProperty(name, out JsonElement value) ? value : null;
    }

    private static bool IsTruthy(JsonElement? value)
    {
        if (value is null)
        {
            return false;
        }

        return value.Value.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => false,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => value.Value.GetString() is { Length: > 0 },
            JsonValueKind.Number => value.Value.TryGetDouble(out double number) && number != 0,
            JsonValueKind.Array => value.Value.GetArrayLength() > 0,
            JsonValueKind.Object => value.Value.EnumerateObject().Any(),
            _ => false,
        };
    }

    private static string CoerceIndexString(JsonElement? value, string fallback)
    {
        if (!IsTruthy(value))
        {
            return fallback;
        }

        JsonElement element = value!.Value;
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? fallback,
            JsonValueKind.True => "True",
            JsonValueKind.False => "False",
            _ => element.GetRawText(),
        };
    }

    private static double CoerceUpdatedAt(JsonElement? value)
    {
        if (value is null)
        {
            return 0.0;
        }

        JsonElement element = value.Value;
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                return element.TryGetDouble(out double number) && double.IsFinite(number) ? number : 0.0;
            case JsonValueKind.String:
                return double.TryParse(
                    element.GetString(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double parsed) && double.IsFinite(parsed)
                    ? parsed
                    : 0.0;
            case JsonValueKind.True:
                return 1.0;
            case JsonValueKind.False:
                return 0.0;
            default:
                return 0.0;
        }
    }

    private string UniqueSlug(string guideDir, string baseSlug, GuideIndex index)
    {
        var used = new HashSet<string>(
            index.Guides.Select(entry => entry.Id),
            StringComparer.Ordinal);
        string baseValue = GuidePath.Slugify(baseSlug);
        if (!used.Contains(baseValue) && !File.Exists(Path.Combine(guideDir, $"{baseValue}.md")))
        {
            return baseValue;
        }

        int counter = 2;
        while (true)
        {
            string suffix = $"-{counter.ToString(CultureInfo.InvariantCulture)}";
            int headLength = Math.Max(1, GuidePath.MaxSlugLength - suffix.Length);
            string head = baseValue.Length <= headLength
                ? baseValue
                : baseValue[..headLength];
            head = head.TrimEnd('-', '_');
            string candidate = (head.Length > 0 ? head : "guide") + suffix;
            if (!used.Contains(candidate)
                && !File.Exists(Path.Combine(guideDir, $"{candidate}.md")))
            {
                return candidate;
            }

            counter++;
        }
    }

    private GuideSummary Summary(string guideDir, GuideEntry entry, string? activeId)
    {
        long sizeBytes = 0;
        try
        {
            string path = GuidePath.GuideFilePath(guideDir, entry.Id);
            if (File.Exists(path))
            {
                sizeBytes = new FileInfo(path).Length;
            }
        }
        catch (Exception ex) when (ex is GuideException or IOException or UnauthorizedAccessException)
        {
            sizeBytes = 0;
        }

        return new GuideSummary
        {
            Id = entry.Id,
            Name = entry.Name.Length > 0 ? entry.Name : entry.Id,
            Source = FriendlySourceLabel(entry.Source),
            UpdatedAt = entry.UpdatedAt,
            SizeBytes = (int)Math.Min(sizeBytes, int.MaxValue),
            IsActive = string.Equals(entry.Id, activeId, StringComparison.Ordinal),
        };
    }

    private List<GuideSummary> Summaries(string guideDir, GuideIndex index)
    {
        return index.Guides
            .Select(entry => Summary(guideDir, entry, index.ActiveId))
            .ToList();
    }

    private static GuideEntry? FindEntry(GuideIndex index, string guideId)
    {
        return index.Guides.FirstOrDefault(entry =>
            string.Equals(entry.Id, guideId, StringComparison.Ordinal));
    }

    private string ReadGuideFile(string guideDir, string guideId)
    {
        string path = GuidePath.GuideFilePath(guideDir, guideId);
        if (!File.Exists(path))
        {
            throw new GuideNotFoundException($"Guide not found: {guideId}");
        }

        try
        {
            return GuidePrompts.ReadTextFile(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new GuideNotFoundException($"Guide not found: {guideId}", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new GuideValidationException("Could not read guide file", ex);
        }
    }

    private string ActiveContent(string guideDir, GuideIndex index, string? promptPath)
    {
        if (index.ActiveId is { Length: > 0 } activeId
            && GuidePath.IsValidGuideId(activeId)
            && FindEntry(index, activeId) is not null)
        {
            try
            {
                return ReadGuideFile(guideDir, activeId);
            }
            catch (Exception ex) when (ex is GuideException or IOException or UnauthorizedAccessException)
            {
                // Fall back to the prompt file below.
            }
        }

        if (promptPath is not null && File.Exists(promptPath))
        {
            try
            {
                return GuidePrompts.ReadTextFile(promptPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return "";
            }
        }

        return "";
    }

    private void SyncPromptFile(string? promptPath, string content)
    {
        if (promptPath is null)
        {
            throw new GuideValidationException(GuidePath.PromptNotConfiguredMessage);
        }

        string nextContent = content;
        try
        {
            if (File.Exists(promptPath))
            {
                string existingText = GuidePrompts.ReadTextFile(promptPath);
                IReadOnlyList<string> existingBullets = PlayerProfileSection.ExtractBullets(existingText);
                if (existingBullets.Count > 0 && !HasPlayerProfileHeading(nextContent))
                {
                    nextContent = PlayerProfileSection.Replace(nextContent, existingBullets);
                }
            }
        }
        catch (MemoryOpError ex)
        {
            _logger.LogWarning(
                ex,
                "Could not preserve player profile section while syncing {Path}",
                promptPath);
        }

        WriteAtomic(promptPath, nextContent);
    }

    private static bool HasPlayerProfileHeading(string content)
    {
        try
        {
            return PlayerProfileSection.Parse(content).HasHeading;
        }
        catch (MemoryOpError)
        {
            return false;
        }
    }

    private static string StripPlayerProfileSection(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return content;
        }

        string[] lines = content.Split('\n');
        int headingIndex = -1;
        bool inFence = false;
        for (int index = 0; index < lines.Length; index++)
        {
            string trimmedStart = lines[index].TrimStart();
            if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }

            if (inFence)
            {
                continue;
            }

            if (string.Equals(
                    lines[index].TrimEnd(' ', '\t', '\r'),
                    PlayerProfileSection.Heading,
                    StringComparison.Ordinal))
            {
                headingIndex = index;
                break;
            }
        }

        if (headingIndex < 0)
        {
            return content;
        }

        int endIndex = lines.Length;
        inFence = false;
        for (int index = headingIndex + 1; index < lines.Length; index++)
        {
            string trimmedStart = lines[index].TrimStart();
            if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }

            if (inFence)
            {
                continue;
            }

            string trimmed = lines[index].TrimEnd(' ', '\t', '\r');
            if (trimmed is "#" or "##"
                || trimmed.StartsWith("# ", StringComparison.Ordinal)
                || trimmed.StartsWith("## ", StringComparison.Ordinal)
                || trimmed.StartsWith("#\t", StringComparison.Ordinal)
                || trimmed.StartsWith("##\t", StringComparison.Ordinal))
            {
                endIndex = index;
                break;
            }
        }

        int removeStart = headingIndex;
        int removeEnd = endIndex;
        if (removeStart > 0 && lines[removeStart - 1].Trim().Length == 0)
        {
            removeStart--;
        }
        else if (removeEnd < lines.Length && lines[removeEnd].Trim().Length == 0)
        {
            removeEnd++;
        }

        var kept = new List<string>(lines.Length);
        for (int index = 0; index < lines.Length; index++)
        {
            if (index >= removeStart && index < removeEnd)
            {
                continue;
            }

            kept.Add(lines[index]);
        }

        return string.Join("\n", kept);
    }

    private GuideIndex? SeedFromPrompt(GameProfile profile, string guideDir, string? promptPath)
    {
        if (promptPath is null || !File.Exists(promptPath))
        {
            return null;
        }

        string text;
        try
        {
            text = GuidePrompts.ReadTextFile(promptPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }

        if (!GuidePrompts.HasBuildContent(text))
        {
            return null;
        }

        string name = GuidePrompts.ExtractBuildName(text, profile);
        var index = new GuideIndex();
        string slug = UniqueSlug(guideDir, name, index);
        string guidePath = GuidePath.GuideFilePath(guideDir, slug);
        WriteAtomic(guidePath, StripPlayerProfileSection(text));

        var entry = new GuideEntry
        {
            Id = slug,
            Name = name,
            Source = FriendlySourceLabel(RelativeSource(promptPath)),
            UpdatedAt = _clock.UnixSeconds,
        };
        index.Guides.Add(entry);
        index.ActiveId = slug;
        WriteIndex(guideDir, index);
        return index;
    }

    private string RelativeSource(string promptPath)
    {
        string relative = Path.GetRelativePath(_root, Path.GetFullPath(promptPath));
        if (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal))
        {
            return promptPath;
        }

        return relative.Replace('\\', '/');
    }

    private GuideMutation BuildMutation(
        string guideDir,
        GuideIndex index,
        string? promptPath,
        GuideEntry? guide,
        string? deletedId,
        bool promptChanged)
    {
        return new GuideMutation
        {
            Guide = guide is null ? null : Summary(guideDir, guide, index.ActiveId),
            ActiveGuideId = index.ActiveId,
            Guides = Summaries(guideDir, index),
            Content = ActiveContent(guideDir, index, promptPath),
            PromptChanged = promptChanged,
            DeletedId = deletedId,
        };
    }

    private sealed class GuideIndex
    {
        public string? ActiveId { get; set; }

        public List<GuideEntry> Guides { get; } = [];
    }

    private sealed class GuideEntry
    {
        public string Id { get; init; } = "";

        public string Name { get; set; } = "";

        public string Source { get; set; } = "";

        public double UpdatedAt { get; set; }
    }

    private sealed class IndexDocument
    {
        [JsonPropertyName("active_id")]
        public string? ActiveId { get; init; }

        [JsonPropertyName("guides")]
        public IReadOnlyList<IndexGuideDocument> Guides { get; init; } = [];
    }

    private sealed class IndexGuideDocument
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = "";

        [JsonPropertyName("name")]
        public string Name { get; init; } = "";

        [JsonPropertyName("source")]
        public string Source { get; init; } = "";

        [JsonPropertyName("updated_at")]
        public double UpdatedAt { get; init; }

        [JsonPropertyName("filename")]
        public string FileName { get; init; } = "";
    }
}
