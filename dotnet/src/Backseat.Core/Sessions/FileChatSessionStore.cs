using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Sessions;

public sealed class FileChatSessionStore : IChatSessionStore
{
    public const int MaxSessionsPerProfile = ChatSessionLimits.MaxSessionsPerProfile;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private readonly object _gate = new();
    private readonly IClock _clock;
    private readonly IAtomicFileStore _fileStore;
    private readonly ILogger _logger;
    private readonly string? _wikiIconCacheRoot;

    public FileChatSessionStore(
        string sessionsRoot,
        IClock? clock = null,
        IAtomicFileStore? fileStore = null,
        ILogger? logger = null,
        string? wikiIconCacheRoot = null)
    {
        if (string.IsNullOrWhiteSpace(sessionsRoot))
        {
            throw new ArgumentException("Sessions root path is required.", nameof(sessionsRoot));
        }

        SessionsRoot = Path.GetFullPath(sessionsRoot);
        _clock = clock ?? new SystemClock();
        _fileStore = fileStore ?? new AtomicFileStore();
        _logger = logger ?? NullLogger.Instance;
        _wikiIconCacheRoot = string.IsNullOrWhiteSpace(wikiIconCacheRoot) ? null : wikiIconCacheRoot;
    }

    public string SessionsRoot { get; }

    public ChatSessionRecord? LoadLatestActiveSession(string profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
        {
            return null;
        }

        lock (_gate)
        {
            string profileDir;
            try
            {
                profileDir = ChatSessionPath.ProfileDirectory(SessionsRoot, profileKey);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Failed to resolve chat session directory for profile '{Profile}'", profileKey);
                return null;
            }

            if (!Directory.Exists(profileDir))
            {
                _logger.LogDebug("No chat session directory for profile '{Profile}' at {Path}", profileKey, profileDir);
                return null;
            }

            string[] paths;
            try
            {
                paths = Directory.GetFiles(profileDir, "*.jsonl", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _logger.LogWarning(ex, "Failed to enumerate chat sessions in {Path}", profileDir);
                return null;
            }

            var candidates = new List<Candidate>();
            foreach (string path in paths)
            {
                string id = Path.GetFileNameWithoutExtension(path);
                if (!ChatSessionPath.IsValidSessionId(id))
                {
                    continue;
                }

                SessionFileData? data = TryReadSessionFile(path, id);
                if (data is null || data.Meta.Closed || data.TurnCount == 0)
                {
                    continue;
                }

                candidates.Add(new Candidate(id, data.Meta.CreatedAt, data.EffectiveUpdatedAt, data));
            }

            candidates.Sort(CompareCandidatesDescending);
            foreach (Candidate candidate in candidates)
            {
                ChatSessionRecord? record = LoadSessionLocked(profileKey, candidate.Id);
                if (record is not null && record.TurnCount > 0)
                {
                    return record;
                }
            }

            return null;
        }
    }

    public IReadOnlyList<ChatSessionSummary> ListSessions(
        string profileKey,
        string? searchQuery = null,
        int limit = 50)
    {
        if (string.IsNullOrWhiteSpace(profileKey) || limit <= 0)
        {
            return [];
        }

        int take = Math.Min(limit, MaxSessionsPerProfile);
        lock (_gate)
        {
            string profileDir;
            try
            {
                profileDir = ChatSessionPath.ProfileDirectory(SessionsRoot, profileKey);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Failed to resolve chat session directory for profile '{Profile}'", profileKey);
                return [];
            }

            if (!Directory.Exists(profileDir))
            {
                _logger.LogDebug("No chat session directory for profile '{Profile}' at {Path}", profileKey, profileDir);
                return [];
            }

            string[] paths;
            try
            {
                paths = Directory.GetFiles(profileDir, "*.jsonl", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _logger.LogWarning(ex, "Failed to enumerate chat sessions in {Path}", profileDir);
                return [];
            }

            var loaded = new List<(string Id, SessionFileData Data)>();
            foreach (string path in paths)
            {
                string id = Path.GetFileNameWithoutExtension(path);
                if (!ChatSessionPath.IsValidSessionId(id))
                {
                    continue;
                }

                SessionFileData? data = TryReadSessionFile(path, id);
                if (data is null || data.TurnCount == 0)
                {
                    continue;
                }

                loaded.Add((id, data));
            }

            var activeCandidates = new List<Candidate>();
            foreach ((string id, SessionFileData data) in loaded)
            {
                if (!data.Meta.Closed)
                {
                    activeCandidates.Add(new Candidate(id, data.Meta.CreatedAt, data.EffectiveUpdatedAt, data));
                }
            }

            activeCandidates.Sort(CompareCandidatesDescending);
            string? activeId = activeCandidates.Count > 0 ? activeCandidates[0].Id : null;

            string? query = string.IsNullOrWhiteSpace(searchQuery) ? null : searchQuery.Trim();
            var summaries = new List<ChatSessionSummary>();
            foreach ((string id, SessionFileData data) in loaded)
            {
                string? snippet = null;
                if (query is not null && !TryMatchSession(data, query, out snippet))
                {
                    continue;
                }

                ChatSessionMetaRecord meta = data.Meta;
                summaries.Add(new ChatSessionSummary
                {
                    Id = id,
                    Profile = string.IsNullOrWhiteSpace(meta.Profile) ? profileKey : meta.Profile,
                    Title = string.IsNullOrWhiteSpace(meta.Title) ? "New chat" : meta.Title,
                    CreatedAt = meta.CreatedAt,
                    UpdatedAt = data.EffectiveUpdatedAt,
                    TurnCount = data.TurnCount,
                    Model = meta.Model,
                    IsActive = activeId is not null && string.Equals(id, activeId, StringComparison.Ordinal),
                    MatchedSnippet = snippet,
                });
            }

            summaries.Sort(CompareSummariesDescending);
            return take >= summaries.Count ? summaries : summaries.GetRange(0, take);
        }
    }

    public ChatSessionRecord? LoadSession(string profileKey, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(profileKey) || !ChatSessionPath.IsValidSessionId(sessionId))
        {
            _logger.LogDebug(
                "Rejecting invalid chat session load for profile '{Profile}' session {SessionId}",
                profileKey,
                sessionId);
            return null;
        }

        lock (_gate)
        {
            return LoadSessionLocked(profileKey, sessionId);
        }
    }

    public bool AppendTurn(string profileKey, string sessionId, ChatSessionTurnRecord turn)
    {
        if (string.IsNullOrWhiteSpace(profileKey)
            || !ChatSessionPath.IsValidSessionId(sessionId)
            || turn is null
            || string.IsNullOrWhiteSpace(turn.TurnId))
        {
            _logger.LogDebug(
                "Rejecting invalid chat session turn append for profile '{Profile}' session {SessionId}",
                profileKey,
                sessionId);
            return false;
        }

        lock (_gate)
        {
            string profileDir;
            string path;
            try
            {
                profileDir = ChatSessionPath.ProfileDirectory(SessionsRoot, profileKey);
                path = ChatSessionPath.SessionFilePath(SessionsRoot, profileKey, sessionId);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(
                    ex,
                    "Rejected chat session path for profile '{Profile}' session {SessionId}",
                    profileKey,
                    sessionId);
                return false;
            }

            try
            {
                if (!File.Exists(path))
                {
                    string created = ChatSessionPath.ParseTimestamp(turn.CreatedAt) is not null
                        ? turn.CreatedAt
                        : ChatSessionPath.FormatTimestamp(_clock.UtcNow);
                    var meta = new ChatSessionMetaRecord
                    {
                        Id = sessionId,
                        Profile = profileKey,
                        CreatedAt = created,
                        UpdatedAt = created,
                        Title = ChatSessionPath.BuildTitle(turn.Question),
                        Model = turn.Model ?? "",
                        Closed = false,
                    };
                    string content = SerializeMeta(meta) + "\n" + SerializeTurn(turn, _wikiIconCacheRoot) + "\n";
                    Directory.CreateDirectory(profileDir);
                    _fileStore.WriteText(path, content);
                    PruneLocked(profileDir, sessionId);
                    return true;
                }

                if (!TryValidateExistingMetaLine(path, sessionId))
                {
                    _logger.LogWarning(
                        "Refusing to append to chat session {SessionId}: meta could not be read",
                        sessionId);
                    return false;
                }

                AppendLine(path, SerializeTurn(turn, _wikiIconCacheRoot));
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to append chat session turn for profile '{Profile}' session {SessionId}",
                    profileKey,
                    sessionId);
                return false;
            }
        }
    }

    public bool AppendCompaction(string profileKey, string sessionId, ChatSessionCompactionRecord compaction)
    {
        if (string.IsNullOrWhiteSpace(profileKey)
            || !ChatSessionPath.IsValidSessionId(sessionId)
            || compaction is null)
        {
            _logger.LogDebug(
                "Rejecting invalid chat session compaction append for profile '{Profile}' session {SessionId}",
                profileKey,
                sessionId);
            return false;
        }

        string id = string.IsNullOrWhiteSpace(compaction.Id)
            ? "cmp-" + Guid.NewGuid().ToString("N")[..10]
            : compaction.Id;
        string kind = string.IsNullOrWhiteSpace(compaction.Kind)
            ? CompactionMarker.CompactionKind
            : compaction.Kind.Trim();
        string label = (compaction.Label ?? "").Trim();
        ChatSessionCompactionRecord normalized = compaction with
        {
            Id = id,
            Kind = kind,
            Label = label,
        };

        lock (_gate)
        {
            string path;
            try
            {
                path = ChatSessionPath.SessionFilePath(SessionsRoot, profileKey, sessionId);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(
                    ex,
                    "Rejected chat session path for profile '{Profile}' session {SessionId}",
                    profileKey,
                    sessionId);
                return false;
            }

            try
            {
                if (!File.Exists(path))
                {
                    _logger.LogDebug(
                        "Not appending compaction to missing chat session {SessionId}",
                        sessionId);
                    return false;
                }

                SessionFileData? existing = TryReadSessionFile(path, sessionId);
                if (existing is null)
                {
                    _logger.LogWarning(
                        "Refusing to append compaction to chat session {SessionId}: meta could not be read",
                        sessionId);
                    return false;
                }

                AppendLine(path, SerializeCompaction(normalized));
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to append compaction to chat session {SessionId}",
                    sessionId);
                return false;
            }
        }
    }

    public bool CloseSession(string profileKey, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(profileKey) || !ChatSessionPath.IsValidSessionId(sessionId))
        {
            _logger.LogDebug(
                "Rejecting invalid chat session close for profile '{Profile}' session {SessionId}",
                profileKey,
                sessionId);
            return false;
        }

        lock (_gate)
        {
            string path;
            try
            {
                path = ChatSessionPath.SessionFilePath(SessionsRoot, profileKey, sessionId);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(
                    ex,
                    "Rejected chat session path for profile '{Profile}' session {SessionId}",
                    profileKey,
                    sessionId);
                return false;
            }

            try
            {
                if (!File.Exists(path))
                {
                    return true;
                }

                SessionFileData? data = TryReadSessionFile(path, sessionId);
                if (data is null)
                {
                    _logger.LogWarning(
                        "Cannot close chat session {SessionId}: meta could not be read",
                        sessionId);
                    return false;
                }

                if (data.Meta.Closed)
                {
                    return true;
                }

                ChatSessionMetaRecord closedMeta = data.Meta with
                {
                    Closed = true,
                    UpdatedAt = ChatSessionPath.FormatTimestamp(_clock.UtcNow),
                };
                var builder = new StringBuilder();
                builder.Append(SerializeMeta(closedMeta)).Append('\n');
                foreach (ChatSessionEntry entry in data.Entries)
                {
                    string line = entry switch
                    {
                        ChatSessionTurnEntry turnEntry => SerializeTurn(turnEntry.Turn, _wikiIconCacheRoot),
                        ChatSessionCompactionEntry compactionEntry => SerializeCompaction(compactionEntry.Compaction),
                        _ => "",
                    };
                    if (line.Length > 0)
                    {
                        builder.Append(line).Append('\n');
                    }
                }

                _fileStore.WriteText(path, builder.ToString());
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to close chat session {SessionId}",
                    sessionId);
                return false;
            }
        }
    }

    public bool DeleteSession(string profileKey, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(profileKey) || !ChatSessionPath.IsValidSessionId(sessionId))
        {
            _logger.LogDebug(
                "Rejecting invalid chat session delete for profile '{Profile}' session {SessionId}",
                profileKey,
                sessionId);
            return false;
        }

        string path;
        try
        {
            path = ChatSessionPath.SessionFilePath(SessionsRoot, profileKey, sessionId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(
                ex,
                "Rejected chat session delete path for profile '{Profile}' session {SessionId}",
                profileKey,
                sessionId);
            return false;
        }

        lock (_gate)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return false;
                }

                File.Delete(path);
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Failed to delete chat session {SessionId}", sessionId);
                return false;
            }
        }
    }

    public string ExportSessionMarkdown(ChatSessionRecord session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return ChatSessionMarkdownExporter.Export(session);
    }

    private ChatSessionRecord? LoadSessionLocked(string profileKey, string sessionId)
    {
        string path;
        try
        {
            path = ChatSessionPath.SessionFilePath(SessionsRoot, profileKey, sessionId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(
                ex,
                "Rejected chat session path for profile '{Profile}' session {SessionId}",
                profileKey,
                sessionId);
            return null;
        }

        try
        {
            if (!File.Exists(path))
            {
                _logger.LogDebug("Chat session file not found: {Path}", path);
                return null;
            }

            SessionFileData? data = TryReadSessionFile(path, sessionId);
            if (data is null)
            {
                return null;
            }

            return new ChatSessionRecord
            {
                Meta = data.Meta with { UpdatedAt = data.EffectiveUpdatedAt },
                Entries = data.Entries,
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Failed to load chat session {SessionId}", sessionId);
            return null;
        }
    }

    private bool TryValidateExistingMetaLine(string path, string expectedId)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(
                stream,
                Utf8NoBom,
                detectEncodingFromByteOrderMarks: true);
            string? metaLine = reader.ReadLine();
            if (string.IsNullOrEmpty(metaLine) || !TryParseMeta(metaLine, out ChatSessionMetaRecord? meta))
            {
                return false;
            }

            return meta is not null
                && string.Equals(meta.Id, expectedId, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Failed to read chat session meta line {Path}", path);
            return false;
        }
    }

    private SessionFileData? TryReadSessionFile(string path, string expectedId)
    {
        string[] lines;
        try
        {
            if (!File.Exists(path))
            {
                _logger.LogDebug("Chat session file not found: {Path}", path);
                return null;
            }

            lines = File.ReadAllLines(path, Utf8NoBom);
        }
        catch (FileNotFoundException)
        {
            _logger.LogDebug("Chat session file not found: {Path}", path);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Failed to read chat session file {Path}", path);
            return null;
        }

        if (lines.Length == 0)
        {
            _logger.LogWarning("Skipping chat session file {Path} line 1: missing meta line", path);
            return null;
        }

        if (!TryParseMeta(lines[0], out ChatSessionMetaRecord? meta))
        {
            _logger.LogWarning("Skipping chat session file {Path} line 1: invalid meta line", path);
            return null;
        }

        if (string.IsNullOrEmpty(meta!.Id) || !string.Equals(meta.Id, expectedId, StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "Skipping chat session file {Path} line 1: meta id '{Actual}' does not match '{Expected}'",
                path,
                meta.Id,
                expectedId);
            return null;
        }

        var entries = new List<ChatSessionEntry>();
        string effectiveUpdatedAt = meta.UpdatedAt;
        DateTimeOffset? newest = ChatSessionPath.ParseTimestamp(effectiveUpdatedAt);
        for (int index = 1; index < lines.Length; index++)
        {
            string line = lines[index];
            int lineNumber = index + 1;
            if (string.IsNullOrWhiteSpace(line))
            {
                _logger.LogWarning(
                    "Skipping corrupt chat session line {Line} in {Path}",
                    lineNumber,
                    path);
                continue;
            }

            if (!TryParseEntry(line, lineNumber, path, out ChatSessionEntry? entry))
            {
                continue;
            }

            if (entry is null)
            {
                continue;
            }

            entries.Add(entry);
            string createdAt = GetEntryCreatedAt(entry);
            DateTimeOffset? parsed = ChatSessionPath.ParseTimestamp(createdAt);
            if (parsed is not null && (newest is null || parsed.Value > newest.Value))
            {
                newest = parsed;
                effectiveUpdatedAt = createdAt;
            }
        }

        return new SessionFileData(meta, entries, effectiveUpdatedAt);
    }

    private bool TryParseEntry(string line, int lineNumber, string path, out ChatSessionEntry? entry)
    {
        entry = null;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(line);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(
                ex,
                "Skipping corrupt chat session line {Line} in {Path}",
                lineNumber,
                path);
            return false;
        }

        if (node is not JsonObject obj)
        {
            _logger.LogWarning(
                "Skipping corrupt chat session line {Line} in {Path}: expected JSON object",
                lineNumber,
                path);
            return false;
        }

        if (!obj.TryGetPropertyValue("kind", out JsonNode? kindNode)
            || kindNode is not JsonValue kindValue
            || !kindValue.TryGetValue<string>(out string? kind)
            || string.IsNullOrEmpty(kind))
        {
            _logger.LogWarning(
                "Skipping corrupt chat session line {Line} in {Path}: missing kind",
                lineNumber,
                path);
            return false;
        }

        switch (kind)
        {
            case "turn":
            {
                string turnId = ReadString(obj, "turn_id");
                if (string.IsNullOrWhiteSpace(turnId))
                {
                    _logger.LogWarning(
                        "Skipping corrupt chat session turn line {Line} in {Path}: missing turn_id",
                        lineNumber,
                        path);
                    return false;
                }

                entry = new ChatSessionTurnEntry(new ChatSessionTurnRecord
                {
                    TurnId = turnId,
                    Question = ReadString(obj, "question"),
                    Answer = ReadString(obj, "answer"),
                    Mode = NormalizeMode(ReadString(obj, "mode")),
                    CaptureMode = TurnCaptureModes.Normalize(ReadString(obj, "capture_mode")),
                    Status = NormalizeStatus(ReadString(obj, "status")),
                    Model = ReadString(obj, "model"),
                    CreatedAt = ReadString(obj, "created_at"),
                    TtftMs = ReadNullableInt(obj, "ttft_ms"),
                    TotalMs = ReadNullableInt(obj, "total_ms"),
                    Attachments = ReadAttachments(obj),
                    Trade2Search = ReadTrade2Search(obj, lineNumber, path),
                    WikiKnowledge = ReadWikiKnowledge(obj, lineNumber, path),
                });
                return true;
            }

            case "compaction":
            {
                string id = ReadString(obj, "id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    id = "cmp-" + Guid.NewGuid().ToString("N")[..10];
                }

                string summary = ReadString(obj, "summary");
                if (string.IsNullOrWhiteSpace(summary))
                {
                    summary = "Session compacted";
                }

                int turnsCompacted = ReadNullableInt(obj, "turns_compacted") ?? 0;
                if (turnsCompacted < 0)
                {
                    turnsCompacted = 0;
                }

                string dividerKind = NormalizeDividerKind(ReadString(obj, "divider_kind"));
                entry = new ChatSessionCompactionEntry(new ChatSessionCompactionRecord
                {
                    Id = id,
                    Summary = summary,
                    CreatedAt = ReadString(obj, "created_at"),
                    TurnsCompacted = turnsCompacted,
                    Kind = dividerKind,
                    Label = NormalizeDividerLabel(dividerKind, ReadString(obj, "label")),
                });
                return true;
            }

            case "meta":
                _logger.LogDebug(
                    "Ignoring unexpected meta line {Line} in {Path}",
                    lineNumber,
                    path);
                return true;

            default:
                _logger.LogDebug(
                    "Ignoring unknown chat session line kind '{Kind}' at line {Line} in {Path}",
                    kind,
                    lineNumber,
                    path);
                return true;
        }
    }

    private static bool TryParseMeta(string line, out ChatSessionMetaRecord? meta)
    {
        meta = null;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            return false;
        }

        if (node is not JsonObject obj)
        {
            return false;
        }

        if (!string.Equals(ReadString(obj, "kind"), "meta", StringComparison.Ordinal))
        {
            return false;
        }

        if (!TryReadInt(obj, "version", out int version) || version != ChatSessionLimits.FormatVersion)
        {
            return false;
        }

        string id = ReadString(obj, "id");
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        meta = new ChatSessionMetaRecord
        {
            Id = id,
            Profile = ReadString(obj, "profile"),
            CreatedAt = ReadString(obj, "created_at"),
            UpdatedAt = ReadString(obj, "updated_at"),
            Title = ReadString(obj, "title"),
            Model = ReadString(obj, "model"),
            Closed = ReadBool(obj, "closed"),
        };
        return true;
    }

    private void PruneLocked(string profileDir, string protectedSessionId)
    {
        try
        {
            string[] paths = Directory.GetFiles(profileDir, "*.jsonl", SearchOption.TopDirectoryOnly);
            int validCount = 0;
            var closedCandidates = new List<Candidate>();
            foreach (string path in paths)
            {
                string id = Path.GetFileNameWithoutExtension(path);
                if (!ChatSessionPath.IsValidSessionId(id))
                {
                    continue;
                }

                SessionFileData? data = TryReadSessionFile(path, id);
                if (data is null)
                {
                    continue;
                }

                validCount++;
                if (string.Equals(id, protectedSessionId, StringComparison.Ordinal)
                    || !data.Meta.Closed)
                {
                    continue;
                }

                closedCandidates.Add(new Candidate(id, data.Meta.CreatedAt, data.EffectiveUpdatedAt, data));
            }

            if (validCount <= MaxSessionsPerProfile || closedCandidates.Count == 0)
            {
                return;
            }

            closedCandidates.Sort(CompareCandidatesAscending);
            foreach (Candidate candidate in closedCandidates)
            {
                if (validCount <= MaxSessionsPerProfile)
                {
                    break;
                }

                if (string.Equals(candidate.Id, protectedSessionId, StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    string path = Path.Combine(profileDir, candidate.Id + ".jsonl");
                    File.Delete(path);
                    validCount--;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    _logger.LogWarning(ex, "Failed to prune chat session {SessionId}", candidate.Id);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Failed to prune chat sessions in {Path}", profileDir);
        }
    }

    private void AppendLine(string path, string line)
    {
        byte[] bytes = Utf8NoBom.GetBytes(line + "\n");
        using var stream = new FileStream(
            path,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.None);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private static bool TryMatchSession(SessionFileData data, string query, out string? snippet)
    {
        snippet = null;
        if (data.Meta.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            snippet = BuildSnippet(data.Meta.Title, query);
            return true;
        }

        foreach (ChatSessionEntry entry in data.Entries)
        {
            if (entry is not ChatSessionTurnEntry turnEntry)
            {
                continue;
            }

            ChatSessionTurnRecord turn = turnEntry.Turn;
            if (turn.Question.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                snippet = BuildSnippet(turn.Question, query);
                return true;
            }

            if (turn.Answer.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                snippet = BuildSnippet(turn.Answer, query);
                return true;
            }
        }

        return false;
    }

    private static string BuildSnippet(string text, string query)
    {
        string collapsed = CollapseWhitespace(text);
        string normalizedQuery = CollapseWhitespace(query);
        int matchIndex = collapsed.IndexOf(normalizedQuery, StringComparison.OrdinalIgnoreCase);
        if (matchIndex < 0)
        {
            matchIndex = 0;
        }

        int start = Math.Max(0, matchIndex - 40);
        int end = Math.Min(collapsed.Length, start + ChatSessionLimits.MaxSnippetLength);
        string body = collapsed[start..end].Trim();
        var builder = new StringBuilder(body.Length + 6);
        if (start > 0)
        {
            builder.Append("...");
        }

        builder.Append(body);
        if (end < collapsed.Length)
        {
            builder.Append("...");
        }

        return builder.ToString().Trim();
    }

    private static string CollapseWhitespace(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        var builder = new StringBuilder(value.Length);
        bool inWhitespace = false;
        foreach (char ch in value)
        {
            if (char.IsWhiteSpace(ch))
            {
                inWhitespace = true;
                continue;
            }

            if (inWhitespace && builder.Length > 0)
            {
                builder.Append(' ');
            }

            inWhitespace = false;
            builder.Append(ch);
        }

        return builder.ToString();
    }

    private static string SerializeMeta(ChatSessionMetaRecord meta)
    {
        var obj = new JsonObject
        {
            ["kind"] = "meta",
            ["version"] = ChatSessionLimits.FormatVersion,
            ["id"] = meta.Id,
            ["profile"] = meta.Profile,
            ["created_at"] = meta.CreatedAt,
            ["updated_at"] = meta.UpdatedAt,
            ["title"] = meta.Title,
            ["model"] = meta.Model,
            ["closed"] = meta.Closed,
        };
        return obj.ToJsonString(JsonOptions);
    }

    private static string SerializeTurn(ChatSessionTurnRecord turn, string? wikiIconCacheRoot = null)
    {
        var obj = new JsonObject
        {
            ["kind"] = "turn",
            ["turn_id"] = turn.TurnId,
            ["question"] = turn.Question,
            ["answer"] = turn.Answer,
            ["mode"] = turn.Mode,
            ["status"] = turn.Status,
            ["model"] = turn.Model,
            ["created_at"] = turn.CreatedAt,
        };
        string captureMode = TurnCaptureModes.Normalize(turn.CaptureMode);
        if (captureMode.Length > 0)
        {
            obj["capture_mode"] = captureMode;
        }

        if (turn.TtftMs is int ttft)
        {
            obj["ttft_ms"] = ttft;
        }

        if (turn.TotalMs is int total)
        {
            obj["total_ms"] = total;
        }

        if (turn.Attachments.Count > 0)
        {
            var attachments = new JsonArray();
            foreach (ChatSessionAttachmentRecord attachment in turn.Attachments)
            {
                attachments.Add(new JsonObject
                {
                    ["kind"] = attachment.Kind,
                    ["label"] = attachment.Label,
                    ["detail"] = attachment.Detail,
                });
            }

            obj["attachments"] = attachments;
        }

        Trade2SearchOffer? trade2 = SnapshotBuilder.TrySanitizeTrade2Search(turn.Trade2Search);
        if (trade2 is not null)
        {
            var pills = new JsonArray();
            foreach (string pill in trade2.SummaryPills)
            {
                pills.Add(pill);
            }

            var warnings = new JsonArray();
            foreach (string warning in trade2.Warnings)
            {
                warnings.Add(warning);
            }

            obj["trade2_search"] = new JsonObject
            {
                ["uri"] = trade2.Uri,
                ["league"] = trade2.League,
                ["summary"] = trade2.Summary,
                ["summary_pills"] = pills,
                ["warnings"] = warnings,
            };
        }

        WikiKnowledgeCardInfo? wiki = SnapshotBuilder.TrySanitizeWikiKnowledge(turn.WikiKnowledge, wikiIconCacheRoot);
        if (wiki is not null)
        {
            var keyFacts = new JsonArray();
            foreach (string fact in wiki.KeyFacts)
            {
                keyFacts.Add(fact);
            }

            obj["wiki_knowledge"] = new JsonObject
            {
                ["title"] = wiki.Title,
                ["kind_label"] = wiki.KindLabel,
                ["summary"] = wiki.Summary,
                ["key_facts"] = keyFacts,
                ["source_uri"] = wiki.SourceUri,
                ["cached_icon_path"] = wiki.CachedIconPath,
                ["from_cache"] = wiki.FromCache,
            };
        }

        return obj.ToJsonString(JsonOptions);
    }

    private static string SerializeCompaction(ChatSessionCompactionRecord compaction)
    {
        var obj = new JsonObject
        {
            ["kind"] = "compaction",
            ["id"] = compaction.Id,
            ["summary"] = compaction.Summary,
            ["created_at"] = compaction.CreatedAt,
            ["turns_compacted"] = compaction.TurnsCompacted,
        };
        string dividerKind = NormalizeDividerKind(compaction.Kind);
        if (!string.Equals(dividerKind, CompactionMarker.CompactionKind, StringComparison.Ordinal))
        {
            obj["divider_kind"] = dividerKind;
        }

        string label = (compaction.Label ?? "").Trim();
        if (label.Length > 0)
        {
            obj["label"] = label;
        }

        return obj.ToJsonString(JsonOptions);
    }

    private static string NormalizeDividerKind(string? kind)
    {
        string trimmed = (kind ?? "").Trim();
        return trimmed.Length == 0 ? CompactionMarker.CompactionKind : trimmed;
    }

    private static string NormalizeDividerLabel(string kind, string? label)
    {
        string trimmed = (label ?? "").Trim();
        if (trimmed.Length == 0
            && string.Equals(kind, CompactionMarker.ContextReloadKind, StringComparison.Ordinal))
        {
            return CompactionMarker.DefaultContextReloadLabel;
        }

        return trimmed;
    }

    private static IReadOnlyList<ChatSessionAttachmentRecord> ReadAttachments(JsonObject obj)
    {
        if (!obj.TryGetPropertyValue("attachments", out JsonNode? node) || node is not JsonArray array)
        {
            return [];
        }

        var attachments = new List<ChatSessionAttachmentRecord>(array.Count);
        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject attachment)
            {
                continue;
            }

            string kind = ReadString(attachment, "kind");
            attachments.Add(new ChatSessionAttachmentRecord
            {
                Kind = string.IsNullOrWhiteSpace(kind) ? "image" : kind,
                Label = ReadString(attachment, "label"),
                Detail = ReadString(attachment, "detail"),
            });
        }

        return attachments;
    }

    private Trade2SearchOffer? ReadTrade2Search(JsonObject obj, int lineNumber, string path)
    {
        if (!obj.TryGetPropertyValue("trade2_search", out JsonNode? node) || node is not JsonObject tradeObj)
        {
            return null;
        }

        var candidate = new Trade2SearchOffer
        {
            Uri = ReadString(tradeObj, "uri"),
            League = ReadString(tradeObj, "league"),
            Summary = ReadString(tradeObj, "summary"),
            SummaryPills = ReadStringArray(tradeObj, "summary_pills", SnapshotBuilder.MaxTrade2Pills),
            Warnings = ReadStringArray(tradeObj, "warnings", SnapshotBuilder.MaxTrade2Warnings),
        };
        Trade2SearchOffer? sanitized = SnapshotBuilder.TrySanitizeTrade2Search(candidate);
        if (sanitized is null)
        {
            _logger.LogWarning(
                "Dropped invalid or tampered trade2_search entry at line {Line} in {Path}",
                lineNumber,
                path);
        }

        return sanitized;
    }

    private WikiKnowledgeCardInfo? ReadWikiKnowledge(JsonObject obj, int lineNumber, string path)
    {
        if (!obj.TryGetPropertyValue("wiki_knowledge", out JsonNode? node) || node is not JsonObject wikiObj)
        {
            return null;
        }

        var candidate = new WikiKnowledgeCardInfo
        {
            Title = ReadString(wikiObj, "title"),
            KindLabel = ReadString(wikiObj, "kind_label"),
            Summary = ReadString(wikiObj, "summary"),
            KeyFacts = ReadStringArray(wikiObj, "key_facts", SnapshotBuilder.MaxWikiKeyFacts * 2),
            SourceUri = ReadString(wikiObj, "source_uri"),
            CachedIconPath = ReadString(wikiObj, "cached_icon_path"),
            FromCache = ReadBool(wikiObj, "from_cache"),
        };
        WikiKnowledgeCardInfo? sanitized = SnapshotBuilder.TrySanitizeWikiKnowledge(candidate, _wikiIconCacheRoot);
        if (sanitized is null)
        {
            _logger.LogWarning(
                "Dropped invalid or tampered wiki_knowledge entry at line {Line} in {Path}",
                lineNumber,
                path);
        }

        return sanitized;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonObject obj, string name, int maxItems = 64)
    {
        if (!obj.TryGetPropertyValue(name, out JsonNode? node) || node is not JsonArray array)
        {
            return [];
        }

        int cap = Math.Min(array.Count, Math.Max(0, maxItems));
        var values = new List<string>(cap);
        foreach (JsonNode? item in array)
        {
            if (values.Count >= cap)
            {
                break;
            }

            if (item is JsonValue value && value.TryGetValue<string>(out string? text) && !string.IsNullOrWhiteSpace(text))
            {
                values.Add(text);
            }
        }

        return values;
    }

    private static string GetEntryCreatedAt(ChatSessionEntry entry) => entry switch
    {
        ChatSessionTurnEntry turnEntry => turnEntry.Turn.CreatedAt,
        ChatSessionCompactionEntry compactionEntry => compactionEntry.Compaction.CreatedAt,
        _ => "",
    };

    private static string NormalizeMode(string mode)
    {
        if (string.Equals(mode, "clipboard", StringComparison.OrdinalIgnoreCase))
        {
            return "clipboard";
        }

        if (string.Equals(mode, "voice", StringComparison.OrdinalIgnoreCase))
        {
            return "voice";
        }

        if (string.Equals(mode, "typed", StringComparison.OrdinalIgnoreCase))
        {
            return "typed";
        }

        return "vision";
    }

    private static string NormalizeStatus(string status) =>
        string.Equals(status, "error", StringComparison.OrdinalIgnoreCase) ? "error" : "done";

    private static string ReadString(JsonObject obj, string name)
    {
        if (obj.TryGetPropertyValue(name, out JsonNode? node)
            && node is JsonValue value
            && value.TryGetValue<string>(out string? text))
        {
            return text ?? "";
        }

        return "";
    }

    private static bool ReadBool(JsonObject obj, string name)
    {
        if (obj.TryGetPropertyValue(name, out JsonNode? node)
            && node is JsonValue value
            && value.TryGetValue<bool>(out bool result))
        {
            return result;
        }

        return false;
    }

    private static bool TryReadInt(JsonObject obj, string name, out int result)
    {
        result = 0;
        if (!obj.TryGetPropertyValue(name, out JsonNode? node)
            || node is not JsonValue value)
        {
            return false;
        }

        return value.TryGetValue<int>(out result);
    }

    private static int? ReadNullableInt(JsonObject obj, string name) =>
        TryReadInt(obj, name, out int result) ? result : null;

    private static int CompareCandidatesDescending(Candidate a, Candidate b)
    {
        int comparison = CompareTimestampDescending(a.UpdatedAt, b.UpdatedAt);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = CompareTimestampDescending(a.CreatedAt, b.CreatedAt);
        if (comparison != 0)
        {
            return comparison;
        }

        return string.CompareOrdinal(b.Id, a.Id);
    }

    private static int CompareCandidatesAscending(Candidate a, Candidate b)
    {
        int comparison = CompareTimestampAscending(a.UpdatedAt, b.UpdatedAt);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = CompareTimestampAscending(a.CreatedAt, b.CreatedAt);
        if (comparison != 0)
        {
            return comparison;
        }

        return string.CompareOrdinal(a.Id, b.Id);
    }

    private static int CompareSummariesDescending(ChatSessionSummary a, ChatSessionSummary b)
    {
        int comparison = CompareTimestampDescending(a.UpdatedAt, b.UpdatedAt);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = CompareTimestampDescending(a.CreatedAt, b.CreatedAt);
        if (comparison != 0)
        {
            return comparison;
        }

        return string.CompareOrdinal(b.Id, a.Id);
    }

    private static int CompareTimestampDescending(string? a, string? b)
    {
        DateTimeOffset? left = ChatSessionPath.ParseTimestamp(a);
        DateTimeOffset? right = ChatSessionPath.ParseTimestamp(b);
        if (left is null && right is null)
        {
            return 0;
        }

        if (left is null)
        {
            return 1;
        }

        if (right is null)
        {
            return -1;
        }

        return right.Value.CompareTo(left.Value);
    }

    private static int CompareTimestampAscending(string? a, string? b)
    {
        DateTimeOffset? left = ChatSessionPath.ParseTimestamp(a);
        DateTimeOffset? right = ChatSessionPath.ParseTimestamp(b);
        if (left is null && right is null)
        {
            return 0;
        }

        if (left is null)
        {
            return -1;
        }

        if (right is null)
        {
            return 1;
        }

        return left.Value.CompareTo(right.Value);
    }

    private sealed record SessionFileData(
        ChatSessionMetaRecord Meta,
        IReadOnlyList<ChatSessionEntry> Entries,
        string EffectiveUpdatedAt)
    {
        public int TurnCount => Entries.Count(entry => entry is ChatSessionTurnEntry);
    }

    private sealed record Candidate(
        string Id,
        string CreatedAt,
        string UpdatedAt,
        SessionFileData Data);
}
