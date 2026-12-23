using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Memory;

public sealed record HistoryCommitMeta
{
    public int? Rev { get; init; }

    public string? Ts { get; init; }

    public string Origin { get; init; } = "agent";

    public string? SessionId { get; init; }

    public string? TurnId { get; init; }

    public IReadOnlyList<string> Kinds { get; init; } = [];

    public string Summary { get; init; } = "";

    public string Reason { get; init; } = "";

    public IReadOnlyList<JsonObject> Ops { get; init; } = [];

    public int? Undoes { get; init; }
}

/// <summary>
/// One ops.jsonl line. Keeps the parsed JSON object so unknown fields survive
/// compaction of the log and property access stays tolerant of missing keys.
/// </summary>
public sealed class HistoryEntry
{
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public HistoryEntry(JsonObject raw)
    {
        Raw = raw;
    }

    public JsonObject Raw { get; }

    public int Rev => TryGetInt("rev", out int value) ? value : 0;

    public string Ts => GetString("ts") ?? "";

    public string Origin => GetString("origin") ?? "";

    public string? SessionId => GetNullableString("session_id");

    public string? TurnId => GetNullableString("turn_id");

    public IReadOnlyList<string> Files => GetStringList("files");

    public IReadOnlyList<string> Kinds => GetStringList("kinds");

    public string Summary => GetString("summary") ?? "";

    public string Reason => GetString("reason") ?? "";

    public int? Undoes => TryGetInt("undoes", out int value) ? value : null;

    public IReadOnlyList<JsonObject> Ops
    {
        get
        {
            var result = new List<JsonObject>();
            if (Raw.TryGetPropertyValue("ops", out JsonNode? node) && node is JsonArray array)
            {
                foreach (JsonNode? item in array)
                {
                    if (item is JsonObject obj)
                    {
                        result.Add(obj);
                    }
                }
            }

            return result;
        }
    }

    public string ToJsonLine() => Raw.ToJsonString(HistoryStore.CompactOptions);

    public static string ReadUtf8Text(string path) => StrictUtf8.GetString(File.ReadAllBytes(path));

    private bool TryGetInt(string key, out int value)
    {
        value = 0;
        if (!Raw.TryGetPropertyValue(key, out JsonNode? node))
        {
            return false;
        }

        return JsonHelpers.TryGetInt(node, out value);
    }

    private string? GetString(string key)
    {
        if (!Raw.TryGetPropertyValue(key, out JsonNode? node) || node is null)
        {
            return null;
        }

        if (JsonHelpers.TryGetString(node, out string? text) && text is not null)
        {
            return text;
        }

        return Normalization.JsonScalarToString(node, "");
    }

    private string? GetNullableString(string key)
    {
        if (!Raw.TryGetPropertyValue(key, out JsonNode? node) || node is null)
        {
            return null;
        }

        if (JsonValueKindOf(node) == JsonValueKind.Null)
        {
            return null;
        }

        return GetString(key);
    }

    private IReadOnlyList<string> GetStringList(string key)
    {
        var result = new List<string>();
        if (!Raw.TryGetPropertyValue(key, out JsonNode? node) || node is not JsonArray array)
        {
            return result;
        }

        foreach (JsonNode? item in array)
        {
            if (item is null)
            {
                continue;
            }

            if (JsonHelpers.TryGetString(item, out string? text) && text is not null)
            {
                result.Add(text);
            }
            else
            {
                result.Add(Normalization.JsonScalarToString(item, ""));
            }
        }

        return result;
    }

    private static JsonValueKind JsonValueKindOf(JsonNode node) =>
        node is JsonValue value ? value.GetValueKind() : JsonValueKind.Object;
}

public sealed record HistoryUndoResult(
    HistoryEntry Line,
    IReadOnlyDictionary<string, string?> Updates);

/// <summary>
/// Section-scoped history adapter for a managed span inside a larger file.
/// Snapshots store only the canonical section payload, never the whole file.
/// </summary>
public interface IHistorySectionAdapter
{
    string SnapshotFileName { get; }

    string? ReadSection();

    void WriteSection(string? text);
}

/// <summary>
/// File-scoped history adapter for a dynamic Tier 2 memory file (topic or
/// monthly journal). A null content means the file is absent/deleted.
/// </summary>
public interface IHistoryFileAdapter
{
    string SnapshotFileName { get; }

    string? ReadFile();

    void WriteFile(string? content);
}

/// <summary>
/// Per-profile append-only revision log with per-revision post-images.
/// Mirrors Python memory/history.py::HistoryStore.
/// </summary>
public sealed class HistoryStore
{
    public static readonly JsonSerializerOptions CompactOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private static readonly UTF8Encoding Utf8NoBom =
        new(encoderShouldEmitUTF8Identifier: false);

    private static readonly string[] RoleOrder =
    [
        "character", "gear", "handoff", "memory", "player_profile",
    ];

    private static readonly Regex RevDirRegex = new(
        @"^\d{6}$",
        RegexOptions.CultureInvariant);

    private const int MaxOpsLines = 500;

    private readonly object _lock = new();
    private readonly Dictionary<string, string> _livePaths;
    private readonly Dictionary<string, IHistorySectionAdapter> _sectionAdapters;
    private readonly Dictionary<string, IHistoryFileAdapter> _fileAdapters;
    private readonly Dictionary<string, string> _roleByFileName;
    private readonly Func<string> _clock;
    private readonly ILogger _logger;
    private readonly Action<string, string> _atomicWrite;
    private int _historyLimit;

    public HistoryStore(
        string historyRoot,
        string profileKey,
        IReadOnlyDictionary<string, string> livePaths,
        int historyLimit = 50,
        Func<string>? now = null,
        ILogger? logger = null,
        Action<string, string>? atomicWrite = null,
        IReadOnlyDictionary<string, IHistorySectionAdapter>? sectionAdapters = null,
        IReadOnlyDictionary<string, IHistoryFileAdapter>? fileAdapters = null)
    {
        Root = historyRoot;
        ProfileKey = profileKey;
        Dir = Path.Combine(Root, ProfileKey);
        RevsDir = Path.Combine(Dir, "revs");
        OpsPath = Path.Combine(Dir, "ops.jsonl");
        _livePaths = new Dictionary<string, string>(StringComparer.Ordinal);
        _sectionAdapters = new Dictionary<string, IHistorySectionAdapter>(StringComparer.Ordinal);
        _fileAdapters = new Dictionary<string, IHistoryFileAdapter>(StringComparer.Ordinal);
        _roleByFileName = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> pair in livePaths)
        {
            _livePaths[pair.Key] = pair.Value;
            _roleByFileName[Path.GetFileName(pair.Value)] = pair.Key;
        }

        if (sectionAdapters is not null)
        {
            foreach (KeyValuePair<string, IHistorySectionAdapter> pair in sectionAdapters)
            {
                if (!RoleOrder.Contains(pair.Key, StringComparer.Ordinal))
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.IoError,
                        $"Unknown memory file role: '{pair.Key}'");
                }

                _sectionAdapters[pair.Key] = pair.Value;
                _roleByFileName[pair.Value.SnapshotFileName] = pair.Key;
            }
        }

        if (fileAdapters is not null)
        {
            foreach (KeyValuePair<string, IHistoryFileAdapter> pair in fileAdapters)
            {
                AddFileAdapterCore(pair.Key, pair.Value);
            }
        }

        _historyLimit = Math.Max(1, historyLimit);
        _clock = now ?? DefaultNow;
        _logger = logger ?? NullLogger.Instance;
        var store = new AtomicFileStore();
        _atomicWrite = atomicWrite ?? store.WriteText;
    }

    public string Root { get; }

    public string ProfileKey { get; }

    public string Dir { get; }

    public string RevsDir { get; }

    public string OpsPath { get; }

    public IReadOnlyDictionary<string, string> LivePaths => _livePaths;

    public void RegisterFileAdapter(string role, IHistoryFileAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        lock (_lock)
        {
            AddFileAdapterCore(role, adapter);
        }
    }

    private void AddFileAdapterCore(string role, IHistoryFileAdapter adapter)
    {
        string? expected = DynamicSnapshotFileName(role);
        if (expected is null)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Unknown memory file role: '{role}'");
        }

        string fileName = adapter.SnapshotFileName;
        if (!string.Equals(fileName, expected, StringComparison.Ordinal)
            || Path.GetFileName(fileName) != fileName)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Invalid snapshot file name for role '{role}'");
        }

        _fileAdapters[role] = adapter;
        _roleByFileName[fileName] = role;
    }

    public static string? DynamicSnapshotFileName(string role)
    {
        const string topicPrefix = "memory_topic:";
        const string journalPrefix = "memory_journal:";
        if (role.StartsWith(topicPrefix, StringComparison.Ordinal))
        {
            string slug = role[topicPrefix.Length..];
            if (MemoryGuardrails.IsValidSlug(slug) && !MemoryGuardrails.IsReservedSlug(slug))
            {
                return $"mem-topic-{slug}.md";
            }

            return null;
        }

        if (role.StartsWith(journalPrefix, StringComparison.Ordinal))
        {
            string month = role[journalPrefix.Length..];
            if (MemoryGuardrails.IsValidMonth(month))
            {
                return $"mem-journal-{month}.md";
            }

            return null;
        }

        return null;
    }

    public static bool TryParseDynamicSnapshotFileName(
        string fileName,
        out string role)
    {
        role = "";
        if (!fileName.EndsWith(".md", StringComparison.Ordinal)
            || Path.GetFileName(fileName) != fileName)
        {
            return false;
        }

        const string topicPrefix = "mem-topic-";
        const string journalPrefix = "mem-journal-";
        if (fileName.StartsWith(topicPrefix, StringComparison.Ordinal))
        {
            string slug = fileName[topicPrefix.Length..^3];
            if (MemoryGuardrails.IsValidSlug(slug) && !MemoryGuardrails.IsReservedSlug(slug))
            {
                role = "memory_topic:" + slug;
                return true;
            }

            return false;
        }

        if (fileName.StartsWith(journalPrefix, StringComparison.Ordinal))
        {
            string month = fileName[journalPrefix.Length..^3];
            if (MemoryGuardrails.IsValidMonth(month))
            {
                role = "memory_journal:" + month;
                return true;
            }
        }

        return false;
    }

    private bool HasRole(string role) =>
        _livePaths.ContainsKey(role)
        || _sectionAdapters.ContainsKey(role)
        || _fileAdapters.ContainsKey(role);

    private string? RoleFileName(string role)
    {
        if (_sectionAdapters.TryGetValue(role, out IHistorySectionAdapter? adapter))
        {
            return adapter.SnapshotFileName;
        }

        if (_fileAdapters.TryGetValue(role, out IHistoryFileAdapter? fileAdapter))
        {
            return fileAdapter.SnapshotFileName;
        }

        return _livePaths.TryGetValue(role, out string? path)
            ? Path.GetFileName(path)
            : null;
    }

    public int HistoryLimit
    {
        get => _historyLimit;
        set => _historyLimit = Math.Max(1, value);
    }

    public static string DefaultNow()
    {
        DateTimeOffset moment = DateTimeOffset.UtcNow;
        return moment.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
    }

    public IReadOnlyList<HistoryEntry> Entries()
    {
        lock (_lock)
        {
            return ReadEntries();
        }
    }

    public int LastRev()
    {
        IReadOnlyList<HistoryEntry> entries = Entries();
        int max = 0;
        foreach (HistoryEntry entry in entries)
        {
            if (entry.Rev > max)
            {
                max = entry.Rev;
            }
        }

        return max;
    }

    public int NextRev()
    {
        lock (_lock)
        {
            return NextRevCore();
        }
    }

    public string RevDir(int rev) =>
        Path.Combine(RevsDir, rev.ToString("D6", CultureInfo.InvariantCulture));

    public string? RoleForFileName(string fileName) =>
        _roleByFileName.GetValueOrDefault(fileName);

    public IReadOnlyList<HistoryEntry> Initialize()
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Dir);
            Directory.CreateDirectory(RevsDir);
            EnsureBaseline();
            return RecoverOrphans();
        }
    }

    /// <summary>
    /// Captures a baseline post-image for one role when the existing history
    /// predates that role (for example a one-time memory migration on an
    /// upgraded profile).
    /// </summary>
    public void EnsureBaselineFile(string role)
    {
        lock (_lock)
        {
            if (!HasRole(role))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Unknown memory file role: '{role}'");
            }

            string? fileName = RoleFileName(role);
            if (fileName is null)
            {
                return;
            }

            string? content = ReadCurrentContent(role);
            if (content is null)
            {
                return;
            }

            IReadOnlyList<HistoryEntry> entries = ReadEntries();
            foreach (HistoryEntry entry in entries)
            {
                if (entry.Files.Contains(fileName, StringComparer.Ordinal))
                {
                    return;
                }
            }

            string revZero = RevDir(0);
            Directory.CreateDirectory(revZero);
            try
            {
                _atomicWrite(Path.Combine(revZero, fileName), content);
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not write baseline image for {fileName}: {ex.Message}");
            }

            JsonObject line = BuildLine(
                0,
                _clock(),
                "baseline",
                null,
                null,
                [fileName],
                [],
                "Baseline",
                "",
                [],
                null);
            AppendLine(line);
        }
    }

    private string? ReadCurrentContent(string role)
    {
        if (_sectionAdapters.TryGetValue(role, out IHistorySectionAdapter? adapter))
        {
            return adapter.ReadSection();
        }

        if (_fileAdapters.TryGetValue(role, out IHistoryFileAdapter? fileAdapter))
        {
            return fileAdapter.ReadFile();
        }

        if (_livePaths.TryGetValue(role, out string? path))
        {
            return File.Exists(path) ? HistoryEntry.ReadUtf8Text(path) : null;
        }

        return null;
    }

    public HistoryEntry Commit(
        IReadOnlyDictionary<string, string?> updates,
        HistoryCommitMeta meta)
    {
        lock (_lock)
        {
            var ordered = new List<(string Role, string FileName, string? Content)>();
            foreach (string role in RoleOrder)
            {
                if (!updates.TryGetValue(role, out string? content))
                {
                    continue;
                }

                string? fileName = RoleFileName(role);
                if (fileName is null)
                {
                    continue;
                }

                ordered.Add((role, fileName, content));
            }

            foreach (string role in updates.Keys)
            {
                if (RoleOrder.Contains(role, StringComparer.Ordinal))
                {
                    continue;
                }

                if (!_fileAdapters.TryGetValue(role, out IHistoryFileAdapter? fileAdapter))
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.IoError,
                        $"Unknown memory file role: '{role}'");
                }

                ordered.Add((role, fileAdapter.SnapshotFileName, updates[role]));
            }

            if (ordered.Count == 0)
            {
                throw new MemoryOpError(MemoryErrorCodes.IoError, "No files to commit");
            }

            int rev = meta.Rev ?? NextRevCore();
            string revDir = RevDir(rev);
            var files = new List<string>(ordered.Count);
            foreach ((string _, string fileName, string? _) in ordered)
            {
                files.Add(fileName);
            }

            var previousLive = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach ((string role, string fileName, string? _) in ordered)
            {
                try
                {
                    if (_sectionAdapters.TryGetValue(role, out IHistorySectionAdapter? adapter))
                    {
                        previousLive[role] = adapter.ReadSection();
                    }
                    else if (_fileAdapters.TryGetValue(role, out IHistoryFileAdapter? fileAdapter))
                    {
                        previousLive[role] = fileAdapter.ReadFile();
                    }
                    else
                    {
                        string path = _livePaths[role];
                        previousLive[role] = File.Exists(path)
                            ? HistoryEntry.ReadUtf8Text(path)
                            : null;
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
                        $"Could not read {fileName}: {ex.Message}");
                }
            }

            try
            {
                if (Directory.Exists(revDir))
                {
                    Directory.Delete(revDir, recursive: true);
                }

                Directory.CreateDirectory(revDir);
                foreach ((string _, string fileName, string? content) in ordered)
                {
                    if (content is not null)
                    {
                        _atomicWrite(Path.Combine(revDir, fileName), content);
                    }
                }
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                TryDeleteDirectory(revDir);
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not write history image: {ex.Message}");
            }

            var replaced = new List<(string Role, string Path)>();
            string failingPath = "";
            try
            {
                foreach ((string role, string fileName, string? content) in ordered)
                {
                    if (_sectionAdapters.TryGetValue(role, out IHistorySectionAdapter? adapter))
                    {
                        failingPath = fileName;
                        adapter.WriteSection(content);
                        replaced.Add((role, ""));
                        continue;
                    }

                    if (_fileAdapters.TryGetValue(role, out IHistoryFileAdapter? fileAdapter))
                    {
                        failingPath = fileName;
                        fileAdapter.WriteFile(content);
                        replaced.Add((role, ""));
                        continue;
                    }

                    string path = _livePaths[role];
                    failingPath = path;
                    if (content is null)
                    {
                        if (File.Exists(path))
                        {
                            File.Delete(path);
                        }
                    }
                    else
                    {
                        _atomicWrite(path, content);
                    }

                    replaced.Add((role, path));
                }
            }
            catch (MemoryOpError)
            {
                Rollback(replaced, previousLive);
                TryDeleteDirectory(revDir);
                throw;
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                Rollback(replaced, previousLive);
                TryDeleteDirectory(revDir);
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not write {Path.GetFileName(failingPath)}: {ex.Message}");
            }

            JsonObject raw = BuildLine(
                rev,
                string.IsNullOrEmpty(meta.Ts) ? _clock() : meta.Ts,
                meta.Origin,
                meta.SessionId,
                meta.TurnId,
                files,
                meta.Kinds,
                meta.Summary,
                meta.Reason,
                meta.Ops,
                meta.Undoes);
            try
            {
                AppendLine(raw);
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not append history entry: {ex.Message}");
            }

            Retain();
            return new HistoryEntry(raw);
        }
    }

    public bool IsUndone(
        int rev,
        IReadOnlyList<HistoryEntry>? entries = null,
        Dictionary<int, bool>? memo = null)
    {
        lock (_lock)
        {
            IReadOnlyList<HistoryEntry> lines = entries ?? ReadEntries();
            var cache = memo ?? new Dictionary<int, bool>();
            return IsUndoneCore(rev, lines, cache);
        }
    }

    public HistoryUndoResult Undo(
        int? rev = null,
        string? summary = null,
        string? sessionId = null,
        string? turnId = null,
        string origin = "undo",
        IReadOnlyList<string>? kinds = null)
    {
        _ = origin;
        lock (_lock)
        {
            IReadOnlyList<HistoryEntry> entries = ReadEntries();
            HistoryEntry target = ResolveUndoTarget(rev, entries);
            int targetRev = target.Rev;
            IReadOnlyList<string> names = target.Files;

            foreach (HistoryEntry entry in entries)
            {
                int entryRev = entry.Rev;
                if (entryRev <= targetRev)
                {
                    continue;
                }

                if (IsUndone(entryRev, entries))
                {
                    continue;
                }

                IReadOnlyList<string> entryFiles = entry.Files;
                if (names.Any(name => entryFiles.Contains(name, StringComparer.Ordinal)))
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.HistoryConflict,
                        "Undo the newer change first",
                        hint: $"Revision {entryRev.ToString(CultureInfo.InvariantCulture)} changed the same file. Undo it before undoing an older revision.",
                        details: new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["rev"] = targetRev,
                            ["newer_rev"] = entryRev,
                        });
                }
            }

            var updates = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (string name in names)
            {
                string? role = RoleForFileName(name);
                if (role is null)
                {
                    continue;
                }

                if (!HasRole(role))
                {
                    continue;
                }

                updates[role] = FindPreviousImage(name, targetRev, entries);
            }

            IReadOnlyList<string> targetKinds = target.Kinds;
            HistoryEntry line = Commit(
                updates,
                new HistoryCommitMeta
                {
                    Ts = _clock(),
                    Origin = "undo",
                    SessionId = sessionId,
                    TurnId = turnId,
                    Kinds = kinds ?? targetKinds,
                    Summary = string.IsNullOrEmpty(summary)
                        ? $"Undid rev {targetRev.ToString(CultureInfo.InvariantCulture)}"
                        : summary,
                    Reason = "",
                    Ops = [],
                    Undoes = targetRev,
                });
            return new HistoryUndoResult(line, updates);
        }
    }

    private IReadOnlyList<HistoryEntry> ReadEntries()
    {
        if (!File.Exists(OpsPath))
        {
            return [];
        }

        string text;
        try
        {
            text = HistoryEntry.ReadUtf8Text(OpsPath);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            _logger.LogWarning("Could not read {Path}: {Reason}", OpsPath, ex.Message);
            return [];
        }

        var result = new List<HistoryEntry>();
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            JsonNode? parsed;
            try
            {
                parsed = JsonNode.Parse(line);
            }
            catch (JsonException)
            {
                _logger.LogWarning("Ignoring corrupt history line in {Path}", OpsPath);
                continue;
            }

            if (parsed is JsonObject obj
                && obj.TryGetPropertyValue("rev", out JsonNode? revNode)
                && JsonHelpers.TryGetInt(revNode, out _))
            {
                result.Add(new HistoryEntry(obj));
            }
        }

        return result.OrderBy(entry => entry.Rev).ToList();
    }

    private int NextRevCore()
    {
        IReadOnlyList<HistoryEntry> entries = ReadEntries();
        int rev = 0;
        foreach (HistoryEntry entry in entries)
        {
            if (entry.Rev > rev)
            {
                rev = entry.Rev;
            }
        }

        rev += 1;
        while (Directory.Exists(RevDir(rev)))
        {
            rev += 1;
        }

        return rev;
    }

    private void EnsureBaseline()
    {
        IReadOnlyList<HistoryEntry> entries = ReadEntries();
        bool hasDirs = Directory.Exists(RevsDir)
            && Directory.EnumerateDirectories(RevsDir).Any();
        if (entries.Count > 0 || hasDirs)
        {
            return;
        }

        string revZero = RevDir(0);
        Directory.CreateDirectory(revZero);
        var files = new List<string>();
        foreach (string role in RoleOrder)
        {
            if (_sectionAdapters.TryGetValue(role, out IHistorySectionAdapter? sectionAdapter))
            {
                string? section;
                try
                {
                    section = sectionAdapter.ReadSection();
                }
                catch (Exception ex) when (ex is MemoryOpError || IsFileAccessException(ex))
                {
                    _logger.LogWarning(
                        "Could not read baseline section {Section}: {Reason}",
                        sectionAdapter.SnapshotFileName,
                        ex.Message);
                    continue;
                }

                if (section is null)
                {
                    continue;
                }

                _atomicWrite(Path.Combine(revZero, sectionAdapter.SnapshotFileName), section);
                files.Add(sectionAdapter.SnapshotFileName);
                continue;
            }

            if (!_livePaths.TryGetValue(role, out string? path) || !File.Exists(path))
            {
                continue;
            }

            string content;
            try
            {
                content = HistoryEntry.ReadUtf8Text(path);
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                _logger.LogWarning("Could not read baseline file {Path}: {Reason}", path, ex.Message);
                continue;
            }

            _atomicWrite(Path.Combine(revZero, Path.GetFileName(path)), content);
            files.Add(Path.GetFileName(path));
        }

        foreach ((string _, IHistoryFileAdapter fileAdapter) in _fileAdapters
                     .OrderBy(pair => pair.Value.SnapshotFileName, StringComparer.Ordinal))
        {
            string? content;
            try
            {
                content = fileAdapter.ReadFile();
            }
            catch (Exception ex) when (ex is MemoryOpError || IsFileAccessException(ex))
            {
                _logger.LogWarning(
                    "Could not read baseline file {Section}: {Reason}",
                    fileAdapter.SnapshotFileName,
                    ex.Message);
                continue;
            }

            if (content is null)
            {
                continue;
            }

            _atomicWrite(Path.Combine(revZero, fileAdapter.SnapshotFileName), content);
            files.Add(fileAdapter.SnapshotFileName);
        }

        JsonObject line = BuildLine(
            0,
            _clock(),
            "baseline",
            null,
            null,
            files,
            [],
            "Baseline",
            "",
            [],
            null);
        AppendLine(line);
    }

    private IReadOnlyList<HistoryEntry> RecoverOrphans()
    {
        IReadOnlyList<HistoryEntry> entries = ReadEntries();
        var known = new HashSet<int>();
        foreach (HistoryEntry entry in entries)
        {
            known.Add(entry.Rev);
        }

        var recovered = new List<HistoryEntry>();
        if (!Directory.Exists(RevsDir))
        {
            return recovered;
        }

        List<string> dirNames = Directory
            .EnumerateDirectories(RevsDir)
            .Where(path => RevDirRegex.IsMatch(Path.GetFileName(path)))
            .OrderBy(path => int.Parse(Path.GetFileName(path), CultureInfo.InvariantCulture))
            .ToList();
        foreach (string directory in dirNames)
        {
            int rev = int.Parse(Path.GetFileName(directory), CultureInfo.InvariantCulture);
            if (known.Contains(rev))
            {
                continue;
            }

            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                present.Add(Path.GetFileName(file));
            }

            var orderedFiles = new List<string>();
            foreach (string role in RoleOrder)
            {
                string? name = RoleFileName(role);
                if (name is null)
                {
                    continue;
                }

                if (present.Contains(name))
                {
                    orderedFiles.Add(name);
                }
            }

            orderedFiles.AddRange(
                present
                    .Where(name => !orderedFiles.Contains(name, StringComparer.Ordinal))
                    .OrderBy(name => name, StringComparer.Ordinal));

            JsonObject line = BuildLine(
                rev,
                _clock(),
                "recovered",
                null,
                null,
                orderedFiles,
                [],
                "Recovered interrupted change",
                "",
                [],
                null);
            AppendLine(line);
            recovered.Add(new HistoryEntry(line));
        }

        return recovered;
    }

    private void AppendLine(JsonObject line)
    {
        Directory.CreateDirectory(Dir);
        string payload = line.ToJsonString(CompactOptions) + "\n";
        byte[] bytes = Utf8NoBom.GetBytes(payload);
        using var stream = new FileStream(
            OpsPath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private static JsonObject BuildLine(
        int rev,
        string ts,
        string origin,
        string? sessionId,
        string? turnId,
        IReadOnlyList<string> files,
        IReadOnlyList<string> kinds,
        string summary,
        string reason,
        IReadOnlyList<JsonObject> ops,
        int? undoes)
    {
        var filesArray = new JsonArray();
        foreach (string file in files)
        {
            filesArray.Add(file);
        }

        var kindsArray = new JsonArray();
        foreach (string kind in kinds)
        {
            kindsArray.Add(kind);
        }

        var opsArray = new JsonArray();
        foreach (JsonObject op in ops)
        {
            opsArray.Add(op.DeepClone());
        }

        return new JsonObject
        {
            ["rev"] = rev,
            ["ts"] = ts,
            ["origin"] = origin,
            ["session_id"] = sessionId,
            ["turn_id"] = turnId,
            ["files"] = filesArray,
            ["kinds"] = kindsArray,
            ["summary"] = summary,
            ["reason"] = reason,
            ["ops"] = opsArray,
            ["undoes"] = undoes.HasValue ? JsonValue.Create(undoes.Value) : null,
        };
    }

    private void Retain()
    {
        IReadOnlyList<HistoryEntry> entries = ReadEntries();
        if (entries.Count > MaxOpsLines)
        {
            List<HistoryEntry> trimmed = entries.Skip(entries.Count - MaxOpsLines).ToList();
            var builder = new StringBuilder();
            foreach (HistoryEntry entry in trimmed)
            {
                builder.Append(entry.ToJsonLine()).Append('\n');
            }

            _atomicWrite(OpsPath, builder.ToString());
            entries = trimmed;
        }

        if (!Directory.Exists(RevsDir))
        {
            return;
        }

        List<string> directories;
        try
        {
            directories = Directory
                .EnumerateDirectories(RevsDir)
                .Where(path => RevDirRegex.IsMatch(Path.GetFileName(path)))
                .OrderBy(path => int.Parse(Path.GetFileName(path), CultureInfo.InvariantCulture))
                .ToList();
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            _logger.LogWarning("Could not scan history dirs in {Path}: {Reason}", RevsDir, ex.Message);
            return;
        }

        var recentRevs = new HashSet<int>();
        int skip = Math.Max(0, entries.Count - _historyLimit);
        for (int index = skip; index < entries.Count; index++)
        {
            recentRevs.Add(entries[index].Rev);
        }

        var protectedRevs = new HashSet<int>();

        // Every retained entry that can be undone needs the newest earlier
        // revision directory that touched each of its files, because Undo
        // reconstructs the previous state from that image.
        var lastRevForFile = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (HistoryEntry entry in entries)
        {
            foreach (string name in entry.Files)
            {
                if (lastRevForFile.TryGetValue(name, out int previousRev))
                {
                    protectedRevs.Add(previousRev);
                }

                lastRevForFile[name] = entry.Rev;
            }
        }

        var seenFiles = new HashSet<string>(StringComparer.Ordinal);
        for (int index = directories.Count - 1; index >= 0; index--)
        {
            string directory = directories[index];
            int rev = int.Parse(Path.GetFileName(directory), CultureInfo.InvariantCulture);
            List<string> names;
            try
            {
                names = Directory
                    .EnumerateFiles(directory)
                    .Select(Path.GetFileName)
                    .Where(name => name is not null)
                    .Select(name => name!)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToList();
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                _logger.LogWarning("Could not scan history revision {Path}: {Reason}", directory, ex.Message);
                continue;
            }

            bool keepForFile = false;
            foreach (string name in names)
            {
                if (seenFiles.Add(name))
                {
                    keepForFile = true;
                }
            }

            if (keepForFile)
            {
                protectedRevs.Add(rev);
            }
        }

        foreach (string directory in directories)
        {
            int rev = int.Parse(Path.GetFileName(directory), CultureInfo.InvariantCulture);
            if (recentRevs.Contains(rev) || protectedRevs.Contains(rev))
            {
                continue;
            }

            TryDeleteDirectory(directory);
        }
    }

    private bool IsUndoneCore(int rev, IReadOnlyList<HistoryEntry> entries, Dictionary<int, bool> memo)
    {
        if (memo.TryGetValue(rev, out bool cached))
        {
            return cached;
        }

        memo[rev] = false;
        HistoryEntry? latest = null;
        foreach (HistoryEntry entry in entries)
        {
            if (entry.Origin == "undo" && entry.Undoes == rev)
            {
                latest = entry;
            }
        }

        if (latest is null)
        {
            memo[rev] = false;
            return false;
        }

        bool result = !IsUndoneCore(latest.Rev, entries, memo);
        memo[rev] = result;
        return result;
    }

    private HistoryEntry ResolveUndoTarget(int? rev, IReadOnlyList<HistoryEntry> entries)
    {
        if (rev is null)
        {
            HistoryEntry? candidate = null;
            foreach (HistoryEntry entry in entries)
            {
                string origin = entry.Origin;
                if (origin is "baseline" or "undo")
                {
                    continue;
                }

                if (entry.Undoes is not null)
                {
                    continue;
                }

                if (IsUndoneCore(entry.Rev, entries, new Dictionary<int, bool>()))
                {
                    continue;
                }

                candidate = entry;
            }

            if (candidate is null)
            {
                throw new MemoryOpError(MemoryErrorCodes.HistoryConflict, "Nothing to undo");
            }

            return candidate;
        }

        int targetRev = rev.Value;
        HistoryEntry? target = entries.FirstOrDefault(entry => entry.Rev == targetRev);
        if (target is null)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.HistoryConflict,
                $"Revision {targetRev.ToString(CultureInfo.InvariantCulture)} was not found in history",
                hint: "Check the history list for an available revision.");
        }

        if (target.Origin == "baseline")
        {
            throw new MemoryOpError(
                MemoryErrorCodes.HistoryConflict,
                "Cannot undo the baseline revision");
        }

        if (IsUndoneCore(targetRev, entries, new Dictionary<int, bool>()))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.HistoryConflict,
                $"Revision {targetRev.ToString(CultureInfo.InvariantCulture)} is already undone");
        }

        return target;
    }

    private string? FindPreviousImage(
        string fileName,
        int beforeRev,
        IReadOnlyList<HistoryEntry> entries)
    {
        for (int index = entries.Count - 1; index >= 0; index--)
        {
            HistoryEntry entry = entries[index];
            int entryRev = entry.Rev;
            if (entryRev >= beforeRev)
            {
                continue;
            }

            if (!entry.Files.Contains(fileName, StringComparer.Ordinal))
            {
                continue;
            }

            string directory = RevDir(entryRev);
            if (!Directory.Exists(directory))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.HistoryPruned,
                    $"Undo needs history revision {entryRev.ToString(CultureInfo.InvariantCulture)}, which was pruned",
                    hint: "The original value is no longer available.");
            }

            string image = Path.Combine(directory, fileName);
            if (File.Exists(image))
            {
                return HistoryEntry.ReadUtf8Text(image);
            }

            return null;
        }

        return null;
    }

    private void Rollback(
        IReadOnlyList<(string Role, string Path)> replaced,
        IReadOnlyDictionary<string, string?> previousLive)
    {
        foreach ((string role, string path) in replaced)
        {
            string? previous = previousLive.GetValueOrDefault(role);
            try
            {
                if (_sectionAdapters.TryGetValue(role, out IHistorySectionAdapter? adapter))
                {
                    adapter.WriteSection(previous);
                    continue;
                }

                if (_fileAdapters.TryGetValue(role, out IHistoryFileAdapter? fileAdapter))
                {
                    fileAdapter.WriteFile(previous);
                    continue;
                }

                if (previous is null)
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
                else
                {
                    _atomicWrite(path, previous);
                }
            }
            catch (Exception ex) when (ex is MemoryOpError || IsFileAccessException(ex))
            {
                _logger.LogError("Rollback failed for {Path}: {Reason}", path, ex.Message);
            }
        }
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            _logger.LogWarning("Could not remove history directory {Path}: {Reason}", path, ex.Message);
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
