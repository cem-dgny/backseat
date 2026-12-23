using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Profiles;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Poe2;

/// <summary>
/// Owns the per-profile <c>&lt;profile&gt;_pob2.json</c> snapshot file. Writes are atomic,
/// UTF-8 without BOM, and corrupt or missing files never crash startup or delete data.
/// </summary>
public sealed class Pob2SnapshotStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _profilesDirectory;
    private readonly IAtomicFileStore _fileStore;
    private readonly ILogger _logger;

    public Pob2SnapshotStore(
        string profilesDirectory,
        IAtomicFileStore? fileStore = null,
        ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(profilesDirectory);
        _profilesDirectory = profilesDirectory;
        _fileStore = fileStore ?? new AtomicFileStore();
        _logger = logger ?? NullLogger.Instance;
    }

    public static string NormalizeProfileKey(string? profileKey)
    {
        string key = ProfileRules.NormalizeKey(profileKey).ToLowerInvariant();
        string? error = ProfileRules.ValidateKeyShape(key);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(profileKey));
        }

        return key;
    }

    public string SnapshotPath(string profileKey)
    {
        string key = NormalizeProfileKey(profileKey);
        return Path.Combine(_profilesDirectory, $"{key}_pob2.json");
    }

    public Pob2BuildSnapshot? Load(string profileKey)
    {
        string key = NormalizeProfileKey(profileKey);
        string path = SnapshotPath(key);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            string text = File.ReadAllText(path);
            using JsonDocument doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("schema_version", out JsonElement schemaElement)
                || schemaElement.ValueKind != JsonValueKind.Number
                || !schemaElement.TryGetInt32(out int schemaVersion)
                || schemaVersion != 1)
            {
                _logger.LogWarning("PoB2 snapshot for profile {Profile} is corrupt; ignoring {Path}", key, path);
                return null;
            }

            Pob2BuildSnapshot? snapshot = doc.RootElement.Deserialize<Pob2BuildSnapshot>(JsonOptions);
            if (snapshot is null
                || snapshot.Build is null
                || snapshot.Skills is null
                || snapshot.Items is null
                || snapshot.Tree is null)
            {
                _logger.LogWarning("PoB2 snapshot for profile {Profile} is incomplete; ignoring {Path}", key, path);
                return null;
            }

            return snapshot;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(ex, "PoB2 snapshot for profile {Profile} is corrupt; ignoring {Path}", key, path);
            return null;
        }
    }

    public void Save(Pob2BuildSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        string key = NormalizeProfileKey(snapshot.ProfileKey);
        Pob2BuildSnapshot normalized = snapshot with
        {
            SchemaVersion = 1,
            ProfileKey = key,
        };
        string json = JsonSerializer.Serialize(normalized, JsonOptions);
        _fileStore.WriteText(SnapshotPath(key), json);
    }

    public bool Delete(string profileKey)
    {
        string key = NormalizeProfileKey(profileKey);
        string path = SnapshotPath(key);
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete PoB2 snapshot for profile {Profile}", key);
            return false;
        }
    }
}
