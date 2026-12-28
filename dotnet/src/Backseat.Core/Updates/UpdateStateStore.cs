using System.Text;
using System.Text.Json;

namespace Backseat.Core.Updates;

public interface IUpdateStateStore
{
    UpdatePreferences Load();

    Task SaveAsync(UpdatePreferences preferences, CancellationToken ct = default);
}

/// <summary>
/// JSON-backed updater preferences at %LocalAppData%\Backseat\update-state.json
/// with reparse-point rejection, bounded reads, and atomic replacement writes.
/// </summary>
public sealed class UpdateStateStore : IUpdateStateStore
{
    public const int MaxStateBytes = 1024 * 1024;

    private const string StateFileName = "update-state.json";
    private const string AppFolderName = "Backseat";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public UpdateStateStore(string? stateFilePath = null)
    {
        if (stateFilePath is not null)
        {
            if (!UpdatePathSafety.TryNormalizeLocalPath(stateFilePath, out string fullPath))
            {
                throw new ArgumentException(
                    "The update state path must be an absolute local Windows drive path.",
                    nameof(stateFilePath));
            }

            StateFilePath = fullPath;
        }
        else
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }

            if (!UpdatePathSafety.TryNormalizeLocalPath(
                Path.Combine(localAppData, AppFolderName, StateFileName),
                out string defaultPath))
            {
                throw new InvalidOperationException("The default update state path is not valid.");
            }

            StateFilePath = defaultPath;
        }
    }

    public string StateFilePath { get; }

    public UpdatePreferences Load()
    {
        if (!UpdatePathSafety.TryNormalizeLocalPath(StateFilePath, out string fullPath))
        {
            return new UpdatePreferences();
        }

        if (!UpdatePathSafety.IsReparsePointChainSafe(fullPath))
        {
            return new UpdatePreferences();
        }

        try
        {
            if (!File.Exists(fullPath))
            {
                return new UpdatePreferences();
            }

            byte[] bytes = ReadBoundedBytes(fullPath, MaxStateBytes);
            string json = StrictUtf8.GetString(bytes);
            if (json.Length > 0 && json[0] == '\uFEFF')
            {
                json = json[1..];
            }

            UpdatePreferences? preferences = JsonSerializer.Deserialize<UpdatePreferences>(json, JsonOptions);
            return preferences is null ? new UpdatePreferences() : Normalize(preferences);
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException
                or JsonException
                or DecoderFallbackException
                or System.Security.SecurityException)
        {
            return new UpdatePreferences();
        }
    }

    public async Task SaveAsync(UpdatePreferences preferences, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ct.ThrowIfCancellationRequested();

        string fullPath = StateFilePath;
        if (!UpdatePathSafety.TryNormalizeLocalPath(fullPath, out string normalizedFullPath))
        {
            throw new InvalidOperationException("The update state path is not valid.");
        }

        fullPath = normalizedFullPath;
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory))
        {
            throw new InvalidOperationException("The update state path is not valid.");
        }

        UpdatePathSafety.EnsureNoReparsePointsInAncestors(fullPath, "The update state path");
        UpdatePathSafety.EnsureNoReparsePoint(directory, "The update state directory");
        UpdatePathSafety.EnsureNoReparsePoint(fullPath, "The update state file");

        if (!Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
            UpdatePathSafety.EnsureNoReparsePointsInAncestors(fullPath, "The update state path");
            UpdatePathSafety.EnsureNoReparsePoint(directory, "The update state directory");
        }

        if (Directory.Exists(fullPath))
        {
            throw new InvalidOperationException("The update state path is a directory.");
        }

        UpdatePreferences normalized = Normalize(preferences);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(normalized, JsonOptions);
        string tempPath = $"{fullPath}.tmp.{Guid.NewGuid():N}";
        bool moved = false;
        try
        {
            UpdatePathSafety.EnsureNoReparsePoint(tempPath, "The update state temp file");
            await using (var stream = new FileStream(
                tempPath,
                new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = 4096,
                    Options = FileOptions.Asynchronous,
                }))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            UpdatePathSafety.EnsureNoReparsePointsInAncestors(fullPath, "The update state path");
            UpdatePathSafety.EnsureNoReparsePoint(tempPath, "The update state temp file");
            UpdatePathSafety.EnsureNoReparsePoint(directory, "The update state directory");
            UpdatePathSafety.EnsureNoReparsePoint(fullPath, "The update state file");
            File.Move(tempPath, fullPath, overwrite: true);
            moved = true;
        }
        finally
        {
            if (!moved)
            {
                UpdatePathSafety.TryDeleteFile(tempPath);
            }
        }
    }

    private static byte[] ReadBoundedBytes(string path, int maxBytes)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > maxBytes)
        {
            throw new IOException($"The update state file exceeds {maxBytes} bytes.");
        }

        using var output = new MemoryStream();
        byte[] buffer = new byte[8192];
        int total = 0;
        while (true)
        {
            int read = stream.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new IOException($"The update state file exceeds {maxBytes} bytes.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static UpdatePreferences Normalize(UpdatePreferences preferences) =>
        preferences with
        {
            CachedReleasesJson = CapCachedJson(preferences.CachedReleasesJson),
        };

    private static string? CapCachedJson(string? cachedJson)
    {
        if (string.IsNullOrEmpty(cachedJson))
        {
            return cachedJson;
        }

        if (Encoding.UTF8.GetByteCount(cachedJson) <= UpdateLimits.MaxReleasesJsonBytes)
        {
            return cachedJson;
        }

        int cut = 0;
        int bytes = 0;
        while (cut < cachedJson.Length)
        {
            int width = 1;
            if (char.IsHighSurrogate(cachedJson[cut])
                && cut + 1 < cachedJson.Length
                && char.IsLowSurrogate(cachedJson[cut + 1]))
            {
                width = 2;
            }

            int charBytes = Encoding.UTF8.GetByteCount(cachedJson.AsSpan(cut, width));
            if (bytes + charBytes > UpdateLimits.MaxReleasesJsonBytes)
            {
                break;
            }

            bytes += charBytes;
            cut += width;
        }

        return cachedJson[..cut];
    }
}
