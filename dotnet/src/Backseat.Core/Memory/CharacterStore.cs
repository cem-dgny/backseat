using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Memory;

/// <summary>
/// Loads and saves profiles/&lt;key&gt;_character.json with stat tracking and
/// corrupt-file quarantine. Mirrors Python memory/store.py::CharacterStore.
/// </summary>
public sealed class CharacterStore
{
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonSerializerOptions RenderOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        IndentSize = 2,
        NewLine = "\n",
    };

    private readonly IAtomicFileStore? _fileStore;
    private readonly ILogger _logger;
    private readonly Func<DateTimeOffset> _utcNow;
    private FileStat? _stat;

    public CharacterStore(
        string path,
        IAtomicFileStore? atomicFileStore = null,
        ILogger? logger = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        Path = path;
        _fileStore = atomicFileStore;
        _logger = logger ?? NullLogger.Instance;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        Load();
    }

    public string Path { get; }

    public JsonObject Data { get; private set; } = new();

    public UiErrorInfo? LoadError { get; private set; }

    public void SyncStat()
    {
        _stat = TryStat(Path);
    }

    public bool HasChanged() => TryStat(Path) != _stat;

    public JsonObject Load()
    {
        string text;
        try
        {
            text = StrictUtf8.GetString(File.ReadAllBytes(Path));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            if (LoadError is null)
            {
                Data = new JsonObject();
            }

            _stat = null;
            return Data;
        }
        catch (DecoderFallbackException ex)
        {
            _stat = TryStat(Path);
            HandleCorrupt(ex.Message);
            return Data;
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException
                or System.Security.SecurityException)
        {
            _logger.LogWarning("Could not read {Path}: {Reason}", Path, ex.Message);
            return Data;
        }

        LoadError = null;
        try
        {
            JsonNode? parsed = JsonNode.Parse(text);
            if (parsed is not JsonObject parsedObject)
            {
                HandleCorrupt("Top-level JSON value is not an object");
                return Data;
            }

            Data = parsedObject;
            _stat = TryStat(Path);
            return Data;
        }
        catch (JsonException ex)
        {
            HandleCorrupt(ex.Message);
            return Data;
        }
    }

    public bool ReloadIfChanged()
    {
        if (!HasChanged())
        {
            return false;
        }

        FileStat? before = _stat;
        Load();
        return _stat != before;
    }

    public void SetData(JsonObject data)
    {
        // load_error is only cleared by a clean reload of a valid file
        // (or an explicit restore), never by normal writes.
        Data = data;
    }

    public string RenderBytes(JsonObject? data = null)
    {
        JsonObject payload = data ?? Data;
        return payload.ToJsonString(RenderOptions) + "\n";
    }

    public void Save(JsonObject? data = null)
    {
        if (data is not null)
        {
            SetData(data);
        }

        string text = RenderBytes(Data);
        if (_fileStore is not null)
        {
            _fileStore.WriteText(Path, text);
        }
        else
        {
            MemoryAtomicFile.WriteText(Path, text);
        }

        SyncStat();
    }

    private void HandleCorrupt(string detail)
    {
        string stamp = _utcNow()
            .ToUniversalTime()
            .ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        string fileName = System.IO.Path.GetFileName(Path);
        string? directory = System.IO.Path.GetDirectoryName(Path);
        string baseName = $"{fileName}.corrupt-{stamp}";
        string target = string.IsNullOrEmpty(directory)
            ? baseName
            : System.IO.Path.Combine(directory, baseName);
        int counter = 1;
        while (File.Exists(target) || Directory.Exists(target))
        {
            string candidate = $"{baseName}-{counter}";
            target = string.IsNullOrEmpty(directory)
                ? candidate
                : System.IO.Path.Combine(directory, candidate);
            counter++;
        }

        string corruptName;
        try
        {
            File.Move(Path, target);
            corruptName = System.IO.Path.GetFileName(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not set aside corrupt character file: {Reason}", ex.Message);
            corruptName = fileName;
        }

        Data = new JsonObject();
        LoadError = new UiErrorInfo
        {
            Code = "corrupt_character",
            Title = "Character memory could not be read",
            Message = $"Character memory file was corrupt and was set aside as {corruptName}.",
            Hint = "Restore the last saved version or start fresh.",
            Recoverable = true,
        };
        _logger.LogWarning(
            "Corrupt character memory {Path} ({Detail}); moved to {CorruptName}",
            Path,
            detail,
            corruptName);
        _stat = TryStat(Path);
    }

    private static FileStat? TryStat(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            return new FileStat(info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException
                or System.Security.SecurityException)
        {
            return null;
        }
    }

    private readonly record struct FileStat(long MtimeTicks, long Length);
}
