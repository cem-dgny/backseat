using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Memory;

/// <summary>
/// Per-profile SQLite FTS5 (porter unicode61) BM25 recall index derived from
/// Markdown memory files. Markdown remains the source of truth; the database
/// lives under &lt;profileMemoryRoot&gt;/.index/memory_index.sqlite and is
/// rebuilt once when missing, corrupt, or schema-mismatched.
/// </summary>
public sealed class SqliteMemorySearchIndex : IDisposable
{
    public const string SchemaVersion = "1";
    public const string IndexDirectoryName = ".index";
    public const string DatabaseFileName = "memory_index.sqlite";
    public const long MaxFileBytes = 1024 * 1024;

    private const string HeaderLine = "[RECALLED MEMORY]";
    private const string GuidanceLine =
        "Historical past-session notes for reference only. Current Playthrough Brief, live screen, and equipped gear always override older entries.";
    private const string FooterLine = "[/RECALLED MEMORY]";
    private const double RawRelevanceFloor = 3.2;
    private const int MaxRecallCandidateRows = 1000;

    private static readonly Regex DailyJournalFileRegex = new(
        @"\A(\d{4}-\d{2}-\d{2})\.md\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MonthlyJournalFileRegex = new(
        @"\A(\d{4}-(?:0[1-9]|1[0-2]))\.md\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LeadingLineDateRegex = new(
        @"\A[ \t]*(?:[-*+][ \t]+)?(?:\[[ \t]*(\d{4}-\d{2}-\d{2})[ \t]*\]|(\d{4}-\d{2}-\d{2}))(?:[ \t]*[:.\-][ \t]*|[ \t]+|\z)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PinDisplayPrefixRegex = new(
        @"\A(?:[-*+][ \t]+)?(?:(?:\[[ \t]*\d{4}-\d{2}-\d{2}[ \t]*\]|\d{4}-\d{2}-\d{2})[ \t]*)?(?:\[(?:PIN|PINNED)\]|PIN:)[ \t]*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex LeadingDisplayDateRegex = new(
        @"\A(?:[ \t]*[-*+][ \t]+)?(?:\[[ \t]*\d{4}-\d{2}-\d{2}[ \t]*\]|\d{4}-\d{2}-\d{2})(?:[ \t]*[:.\-][ \t]*|[ \t]+|\z)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    private readonly string _profileDirectory;
    private readonly string _indexDirectory;
    private readonly string _databasePath;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<string, FileAttributes> _getAttributes;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private bool _disposed;

    public SqliteMemorySearchIndex(
        string profileDirectory,
        Func<DateTimeOffset>? utcNow = null,
        ILogger? logger = null)
        : this(profileDirectory, utcNow, logger, File.GetAttributes)
    {
    }

    internal SqliteMemorySearchIndex(
        string profileDirectory,
        Func<DateTimeOffset>? utcNow,
        ILogger? logger,
        Func<string, FileAttributes> getAttributes)
    {
        if (string.IsNullOrWhiteSpace(profileDirectory))
        {
            throw new ArgumentException("Profile memory directory is required.", nameof(profileDirectory));
        }

        bool rawPathSafe = !HasForbiddenPrefix(profileDirectory)
            && AreAllPathSegmentsSafe(profileDirectory);
        _profileDirectory = rawPathSafe ? TryGetFullPath(profileDirectory) : "";
        _indexDirectory = _profileDirectory.Length == 0
            ? ""
            : Path.Combine(_profileDirectory, IndexDirectoryName);
        _databasePath = _indexDirectory.Length == 0
            ? ""
            : Path.Combine(_indexDirectory, DatabaseFileName);
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _getAttributes = getAttributes ?? File.GetAttributes;
        _logger = logger ?? NullLogger.Instance;
    }

    public string ProfileDirectory => _profileDirectory;

    public string IndexDirectoryPath => _indexDirectory;

    public string DatabasePath => _databasePath;

    public bool DatabaseExists()
    {
        try
        {
            return _databasePath.Length > 0
                && !HasReparsePoint(_databasePath)
                && File.Exists(_databasePath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>
    /// Runs an interactive search. Returns false only when the index root is
    /// unusable so callers can use their legacy literal fallback.
    /// </summary>
    public bool TrySearch(
        string query,
        MemorySearchFilter filter,
        out IReadOnlyList<MemorySearchHit> hits)
    {
        ArgumentNullException.ThrowIfNull(filter);
        hits = [];
        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            IReadOnlyList<string> tokens = MemoryQuerySanitizer.ExtractTokens(query);
            if (tokens.Count == 0)
            {
                return true;
            }

            if (filter.FromDate is not null
                && filter.ToDate is not null
                && filter.FromDate.Value > filter.ToDate.Value)
            {
                return true;
            }

            ScanStatus scanStatus = ScanFiles(out List<ScannedFile> files);
            if (scanStatus == ScanStatus.Missing)
            {
                return true;
            }

            if (scanStatus == ScanStatus.Invalid)
            {
                return false;
            }

            MemorySearchFilter effective = filter with
            {
                MaxResults = Math.Clamp(filter.MaxResults, 1, MemoryGuardrails.MaxSearchLimit),
            };
            string andExpr = MemoryQuerySanitizer.BuildMatchExpression(tokens, usePrefix: true, useOr: false);
            string orExpr = tokens.Count > 1
                ? MemoryQuerySanitizer.BuildMatchExpression(tokens, usePrefix: true, useOr: true)
                : "";

            List<SearchRow>? rows = RunSqlite(
                files,
                conn =>
                {
                    List<SearchRow> result = QuerySearch(conn, andExpr, effective);
                    if (result.Count == 0 && orExpr.Length > 0)
                    {
                        result = QuerySearch(conn, orExpr, effective);
                    }

                    return result;
                },
                out bool sqliteOk);
            if (!sqliteOk)
            {
                hits = LinearSearch(files, tokens, effective);
                return true;
            }

            hits = rows!.Select(ToSearchHit).ToList();
            return true;
        }
    }

    /// <summary>
    /// Per-turn guarded recall. Returns an empty result with zero SQLite work
    /// when the user text has no meaningful tokens after stopword filtering.
    /// </summary>
    public MemoryRecallResult Recall(
        string userText,
        string? currentBriefText = null,
        int maxHits = 3,
        int maxChars = 700)
    {
        IReadOnlyList<string> tokens = MemoryQuerySanitizer.ExtractRecallTokens(userText);
        if (tokens.Count == 0 || maxHits <= 0 || maxChars <= 0)
        {
            return new MemoryRecallResult([], "", false);
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return new MemoryRecallResult([], "", false);
            }

            ScanStatus scanStatus = ScanFiles(out List<ScannedFile> files);
            if (scanStatus != ScanStatus.Ok)
            {
                return new MemoryRecallResult([], "", false);
            }

            string matchExpr = MemoryQuerySanitizer.BuildMatchExpression(
                tokens,
                usePrefix: false,
                useOr: true);
            if (matchExpr.Length == 0)
            {
                return new MemoryRecallResult([], "", false);
            }

            DateOnly today = DateOnly.FromDateTime(_utcNow().UtcDateTime);
            List<RecallRow>? rows = RunSqlite(
                files,
                conn => QueryRecall(conn, tokens, matchExpr),
                out bool sqliteOk,
                out bool indexRebuilt);
            if (!sqliteOk)
            {
                List<RecallRow> fallbackRows = LinearRecallRows(files, tokens);
                return BuildRecallResult(
                    fallbackRows,
                    tokens,
                    currentBriefText,
                    today,
                    maxHits,
                    maxChars,
                    indexRebuilt: false);
            }

            return BuildRecallResult(
                rows!,
                tokens,
                currentBriefText,
                today,
                maxHits,
                maxChars,
                indexRebuilt);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }
    }

    private T? RunSqlite<T>(
        List<ScannedFile> files,
        Func<SqliteConnection, T> operation,
        out bool sqliteOk) =>
        RunSqlite(files, operation, out sqliteOk, out _);

    private T? RunSqlite<T>(
        List<ScannedFile> files,
        Func<SqliteConnection, T> operation,
        out bool sqliteOk,
        out bool indexRebuilt)
    {
        sqliteOk = false;
        indexRebuilt = false;
        T? result = default;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!TryValidateProfileRoot(out _))
            {
                return default;
            }

            bool existed = File.Exists(_databasePath);
            Exception? failure = null;
            bool rebuiltThisAttempt = false;
            SqliteConnection? connection = null;
            try
            {
                if (!EnsureIndexDirectorySafe())
                {
                    return default;
                }

                if (HasReparsePoint(_databasePath)
                    || HasReparsePoint(_databasePath + "-wal")
                    || HasReparsePoint(_databasePath + "-shm"))
                {
                    _logger.LogDebug(
                        "Memory index database or sidecar is a reparse point for '{Directory}'; using fallback",
                        _profileDirectory);
                    return default;
                }

                connection = OpenConnection();
                bool schemaValid = IsSchemaValid(connection);
                if (!schemaValid)
                {
                    if (existed)
                    {
                        throw new InvalidIndexSchemaException();
                    }

                    CreateSchema(connection);
                    rebuiltThisAttempt = true;
                }

                SyncFiles(connection, files);
                result = operation(connection);
            }
            catch (Exception ex) when (ex is SqliteException
                or InvalidIndexSchemaException
                or IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException
                or System.Security.SecurityException)
            {
                failure = ex;
            }
            finally
            {
                CloseConnection(ref connection);
            }

            if (failure is null)
            {
                sqliteOk = true;
                indexRebuilt = rebuiltThisAttempt;
                return result;
            }

            if (rebuiltThisAttempt)
            {
                // The freshly created schema itself failed; do not rebuild again.
                _logger.LogDebug(
                    failure,
                    "Memory FTS index operation failed for '{Directory}' after schema creation",
                    _profileDirectory);
                return default;
            }

            if (attempt == 0 && TryDeleteDatabaseFiles())
            {
                _logger.LogDebug(
                    failure,
                    "Memory FTS index at '{Directory}' was invalid or corrupt; rebuilding once",
                    _profileDirectory);
                continue;
            }

            _logger.LogDebug(
                failure,
                "Memory FTS index unavailable for '{Directory}'; using linear fallback",
                _profileDirectory);
            return default;
        }

        return default;
    }

    private SqliteConnection OpenConnection()
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
        };
        var connection = new SqliteConnection(builder.ToString());
        try
        {
            connection.Open();
            ExecuteNonQuery(connection, "PRAGMA busy_timeout = 5000;");
            ExecuteNonQuery(connection, "PRAGMA journal_mode = WAL;");
            ExecuteNonQuery(connection, "PRAGMA synchronous = NORMAL;");
            ExecuteNonQuery(connection, "PRAGMA temp_store = MEMORY;");
            return connection;
        }
        catch
        {
            CloseConnection(ref connection);
            throw;
        }
    }

    private static void CloseConnection(ref SqliteConnection? connection)
    {
        SqliteConnection? current = connection;
        connection = null;
        if (current is null)
        {
            return;
        }

        try
        {
            current.Close();
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or ObjectDisposedException)
        {
            // Best effort cleanup.
        }

        try
        {
            SqliteConnection.ClearPool(current);
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or ObjectDisposedException)
        {
            // Best effort cleanup.
        }

        try
        {
            current.Dispose();
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or ObjectDisposedException)
        {
            // Best effort cleanup.
        }
    }

    private static bool IsSchemaValid(SqliteConnection connection)
    {
        try
        {
            using (SqliteCommand exists = connection.CreateCommand())
            {
                exists.CommandText =
                    "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('meta', 'indexed_files', 'memory_fts');";
                object? count = exists.ExecuteScalar();
                if (Convert.ToInt64(count, CultureInfo.InvariantCulture) < 3)
                {
                    return false;
                }
            }

            using (SqliteCommand version = connection.CreateCommand())
            {
                version.CommandText = "SELECT value FROM meta WHERE key = 'schema_version';";
                object? value = version.ExecuteScalar();
                if (!string.Equals(
                        Convert.ToString(value, CultureInfo.InvariantCulture),
                        SchemaVersion,
                        StringComparison.Ordinal))
                {
                    return false;
                }
            }

            ValidateSchemaColumns(connection);
            return true;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    private static void ValidateSchemaColumns(SqliteConnection connection)
    {
        using (SqliteCommand indexed = connection.CreateCommand())
        {
            indexed.CommandText =
                "SELECT rel_path, mtime_utc_ticks, size_bytes, source_kind, entry_date FROM indexed_files LIMIT 0;";
            using SqliteDataReader _ = indexed.ExecuteReader();
        }

        using (SqliteCommand fts = connection.CreateCommand())
        {
            fts.CommandText = "SELECT rel_path, source_kind, entry_date, line_no, content FROM memory_fts LIMIT 0;";
            using SqliteDataReader _ = fts.ExecuteReader();
        }
    }

    private static void CreateSchema(SqliteConnection connection)
    {
        using SqliteTransaction transaction = connection.BeginTransaction();
        ExecuteNonQuery(
            connection,
            "CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);",
            transaction);
        ExecuteNonQuery(
            connection,
            "CREATE TABLE indexed_files ("
            + "rel_path TEXT PRIMARY KEY, "
            + "mtime_utc_ticks INTEGER NOT NULL, "
            + "size_bytes INTEGER NOT NULL, "
            + "source_kind TEXT NOT NULL, "
            + "entry_date TEXT NOT NULL);",
            transaction);
        ExecuteNonQuery(
            connection,
            "CREATE VIRTUAL TABLE memory_fts USING fts5("
            + "rel_path UNINDEXED, source_kind UNINDEXED, entry_date UNINDEXED, line_no UNINDEXED, content, "
            + "tokenize='porter unicode61 remove_diacritics 2');",
            transaction);
        using (SqliteCommand meta = connection.CreateCommand())
        {
            meta.Transaction = transaction;
            meta.CommandText = "INSERT INTO meta(key, value) VALUES('schema_version', @version);";
            meta.Parameters.AddWithValue("@version", SchemaVersion);
            meta.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private void SyncFiles(SqliteConnection connection, List<ScannedFile> files)
    {
        var current = new Dictionary<string, ScannedFile>(StringComparer.Ordinal);
        foreach (ScannedFile file in files)
        {
            current[file.RelPath] = file;
        }

        var existing = new Dictionary<string, IndexedFileRow>(StringComparer.Ordinal);
        using (SqliteCommand select = connection.CreateCommand())
        {
            select.CommandText =
                "SELECT rel_path, mtime_utc_ticks, size_bytes, source_kind, entry_date FROM indexed_files;";
            using SqliteDataReader reader = select.ExecuteReader();
            while (reader.Read())
            {
                string relPath = reader.GetString(0);
                existing[relPath] = new IndexedFileRow(
                    relPath,
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.GetString(3),
                    reader.GetString(4));
            }
        }

        var removed = new List<string>();
        foreach (string relPath in existing.Keys)
        {
            if (!current.ContainsKey(relPath))
            {
                removed.Add(relPath);
            }
        }

        var changed = new List<ScannedFile>();
        foreach (ScannedFile file in files)
        {
            if (!existing.TryGetValue(file.RelPath, out IndexedFileRow? row)
                || row.MtimeUtcTicks != file.MtimeTicks
                || row.SizeBytes != file.Size)
            {
                changed.Add(file);
            }
        }

        if (removed.Count == 0 && changed.Count == 0)
        {
            return;
        }

        var rebuiltLines = new List<(ScannedFile File, List<IndexedLine> Lines)>();
        foreach (ScannedFile file in changed)
        {
            List<IndexedLine>? lines = ReadIndexableLines(file);
            if (lines is null)
            {
                continue;
            }

            rebuiltLines.Add((file, lines));
        }

        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand deleteFts = connection.CreateCommand();
        deleteFts.Transaction = transaction;
        deleteFts.CommandText = "DELETE FROM memory_fts WHERE rel_path = @rel_path;";
        SqliteParameter deleteFtsPath = deleteFts.Parameters.Add("@rel_path", SqliteType.Text);

        using SqliteCommand deleteFile = connection.CreateCommand();
        deleteFile.Transaction = transaction;
        deleteFile.CommandText = "DELETE FROM indexed_files WHERE rel_path = @rel_path;";
        SqliteParameter deleteFilePath = deleteFile.Parameters.Add("@rel_path", SqliteType.Text);

        using SqliteCommand insertFts = connection.CreateCommand();
        insertFts.Transaction = transaction;
        insertFts.CommandText =
            "INSERT INTO memory_fts(rel_path, source_kind, entry_date, line_no, content) "
            + "VALUES(@rel_path, @source_kind, @entry_date, @line_no, @content);";
        SqliteParameter ftsPath = insertFts.Parameters.Add("@rel_path", SqliteType.Text);
        SqliteParameter ftsKind = insertFts.Parameters.Add("@source_kind", SqliteType.Text);
        SqliteParameter ftsDate = insertFts.Parameters.Add("@entry_date", SqliteType.Text);
        SqliteParameter ftsLine = insertFts.Parameters.Add("@line_no", SqliteType.Integer);
        SqliteParameter ftsContent = insertFts.Parameters.Add("@content", SqliteType.Text);

        using SqliteCommand insertFile = connection.CreateCommand();
        insertFile.Transaction = transaction;
        insertFile.CommandText =
            "INSERT INTO indexed_files(rel_path, mtime_utc_ticks, size_bytes, source_kind, entry_date) "
            + "VALUES(@rel_path, @mtime, @size, @source_kind, @entry_date);";
        SqliteParameter filePath = insertFile.Parameters.Add("@rel_path", SqliteType.Text);
        SqliteParameter fileMtime = insertFile.Parameters.Add("@mtime", SqliteType.Integer);
        SqliteParameter fileSize = insertFile.Parameters.Add("@size", SqliteType.Integer);
        SqliteParameter fileKind = insertFile.Parameters.Add("@source_kind", SqliteType.Text);
        SqliteParameter fileDate = insertFile.Parameters.Add("@entry_date", SqliteType.Text);

        foreach (string relPath in removed)
        {
            deleteFtsPath.Value = relPath;
            deleteFts.ExecuteNonQuery();
            deleteFilePath.Value = relPath;
            deleteFile.ExecuteNonQuery();
        }

        foreach ((ScannedFile file, List<IndexedLine> lines) in rebuiltLines)
        {
            deleteFtsPath.Value = file.RelPath;
            deleteFts.ExecuteNonQuery();
            deleteFilePath.Value = file.RelPath;
            deleteFile.ExecuteNonQuery();

            foreach (IndexedLine line in lines)
            {
                ftsPath.Value = file.RelPath;
                ftsKind.Value = file.SourceKind;
                ftsDate.Value = line.EntryDate;
                ftsLine.Value = line.LineNumber;
                ftsContent.Value = line.Content;
                insertFts.ExecuteNonQuery();
            }

            filePath.Value = file.RelPath;
            fileMtime.Value = file.MtimeTicks;
            fileSize.Value = file.Size;
            fileKind.Value = file.SourceKind;
            fileDate.Value = file.FileEntryDate;
            insertFile.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static List<SearchRow> QuerySearch(
        SqliteConnection connection,
        string matchExpr,
        MemorySearchFilter filter)
    {
        var sql = new StringBuilder(
            "SELECT rel_path, source_kind, entry_date, line_no, content, -bm25(memory_fts) AS score "
            + "FROM memory_fts WHERE memory_fts MATCH @matchExpr");
        if (filter.FromDate is not null)
        {
            sql.Append(" AND entry_date <> '' AND entry_date >= @fromDate");
        }

        if (filter.ToDate is not null)
        {
            sql.Append(" AND entry_date <> '' AND entry_date <= @toDate");
        }

        if (filter.Scope == MemorySearchScope.JournalsOnly)
        {
            sql.Append(" AND source_kind = 'journal'");
        }
        else if (filter.Scope == MemorySearchScope.NotesOnly)
        {
            sql.Append(" AND source_kind IN ('memory', 'topic')");
        }

        sql.Append(" ORDER BY score DESC, rel_path ASC, line_no ASC LIMIT @limit;");

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql.ToString();
        command.Parameters.AddWithValue("@matchExpr", matchExpr);
        command.Parameters.AddWithValue("@limit", filter.MaxResults);
        if (filter.FromDate is not null)
        {
            command.Parameters.AddWithValue(
                "@fromDate",
                filter.FromDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (filter.ToDate is not null)
        {
            command.Parameters.AddWithValue(
                "@toDate",
                filter.ToDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        var rows = new List<SearchRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new SearchRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture),
                reader.GetString(4),
                reader.GetDouble(5)));
        }

        return rows;
    }

    private static List<RecallRow> QueryRecall(
        SqliteConnection connection,
        IReadOnlyList<string> tokens,
        string matchExpr)
    {
        var rows = new List<RecallRow>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT rowid, rel_path, source_kind, entry_date, line_no, content, -bm25(memory_fts) AS score "
                + "FROM memory_fts WHERE memory_fts MATCH @matchExpr "
                + "ORDER BY score DESC, rel_path ASC, line_no ASC LIMIT @limit;";
            command.Parameters.AddWithValue("@matchExpr", matchExpr);
            command.Parameters.AddWithValue("@limit", MaxRecallCandidateRows);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new RecallRow(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture),
                    reader.GetString(5),
                    reader.GetDouble(6)));
            }
        }

        if (rows.Count == 0)
        {
            return rows;
        }

        if (tokens.Count == 1)
        {
            foreach (RecallRow row in rows)
            {
                row.MatchedTokenCount = 1;
                row.MatchedWeight = TokenWeight(tokens[0]);
            }

            return rows;
        }

        var tokenRowSets = new List<HashSet<long>>(tokens.Count);
        foreach (string token in tokens)
        {
            var matched = new HashSet<long>();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT rowid FROM memory_fts WHERE memory_fts MATCH @token;";
            command.Parameters.AddWithValue("@token", MemoryQuerySanitizer.BuildMatchExpression([token], usePrefix: false, useOr: false));
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                matched.Add(reader.GetInt64(0));
            }

            tokenRowSets.Add(matched);
        }

        foreach (RecallRow row in rows)
        {
            int count = 0;
            double weight = 0.0;
            for (int index = 0; index < tokenRowSets.Count; index++)
            {
                if (tokenRowSets[index].Contains(row.RowId))
                {
                    count++;
                    weight += TokenWeight(tokens[index]);
                }
            }

            row.MatchedTokenCount = count;
            row.MatchedWeight = weight;
        }

        return rows;
    }

    private static MemorySearchHit ToSearchHit(SearchRow row)
    {
        DateOnly? date = ParseIsoDate(row.EntryDate);
        string snippet = StripPinPrefix(row.Content.Trim());
        snippet = Normalization.TakeRunes(snippet, MemoryGuardrails.MaxSnippetChars);
        return new MemorySearchHit
        {
            RelativePath = row.RelPath,
            LineNumber = row.LineNumber,
            Snippet = snippet,
            SourceLabel = FormatSourceLabel(row.RelPath, row.SourceKind, date),
            EntryDate = date,
            Score = Math.Max(0.0, row.Score),
        };
    }

    private static MemoryRecallResult BuildRecallResult(
        List<RecallRow> rows,
        IReadOnlyList<string> queryTokens,
        string? currentBriefText,
        DateOnly today,
        int maxHits,
        int maxChars,
        bool indexRebuilt)
    {
        int hitCap = Math.Clamp(maxHits, 1, MaxRecallCandidateRows);
        if (rows.Count == 0)
        {
            return new MemoryRecallResult([], "", indexRebuilt);
        }

        string briefNormalized = MemoryQuerySanitizer.NormalizeForDedup(currentBriefText);
        string paddedBrief = briefNormalized.Length == 0 ? "" : " " + briefNormalized + " ";
        var ranked = new List<RecallCandidate>(rows.Count);
        foreach (RecallRow row in rows)
        {
            int matched = Math.Clamp(row.MatchedTokenCount, 0, queryTokens.Count);
            if (matched == 0)
            {
                continue;
            }

            double coverage = matched / (double)queryTokens.Count;
            double coreScore = (row.MatchedWeight * 1.5) + (coverage * 2.0);
            if (coreScore < RawRelevanceFloor)
            {
                continue;
            }

            double bm25Component = Math.Min(Math.Max(row.Score, 0.0), 8.0) * 0.5;
            double rawScore = coreScore + bm25Component;
            DateOnly? entryDate = ParseIsoDate(row.EntryDate);
            double recency = RecencyMultiplier(row.SourceKind, entryDate, today);
            double finalScore = rawScore * recency;
            ranked.Add(new RecallCandidate(row, entryDate, finalScore));
        }

        ranked.Sort((left, right) =>
        {
            int scoreCompare = right.Score.CompareTo(left.Score);
            if (scoreCompare != 0)
            {
                return scoreCompare;
            }

            int dateCompare = (right.EntryDate ?? DateOnly.MinValue)
                .CompareTo(left.EntryDate ?? DateOnly.MinValue);
            if (dateCompare != 0)
            {
                return dateCompare;
            }

            int pathCompare = string.Compare(left.Row.RelPath, right.Row.RelPath, StringComparison.Ordinal);
            return pathCompare != 0 ? pathCompare : left.Row.LineNumber.CompareTo(right.Row.LineNumber);
        });

        int envelopeLength = HeaderLine.Length + 1 + GuidanceLine.Length + 1 + 1 + FooterLine.Length;
        if (maxChars <= envelopeLength)
        {
            return new MemoryRecallResult([], "", indexRebuilt);
        }

        var hits = new List<MemoryRecallHit>();
        var lines = new List<string>();
        var seenSnippets = new HashSet<string>(StringComparer.Ordinal);
        int usedChars = 0;
        foreach (RecallCandidate candidate in ranked)
        {
            if (hits.Count >= hitCap)
            {
                break;
            }

            string rawSnippet = StripPinPrefix(candidate.Row.Content.Trim());
            if (rawSnippet.Length == 0)
            {
                continue;
            }

            string normalized = MemoryQuerySanitizer.NormalizeForDedup(rawSnippet);
            if (normalized.Length == 0)
            {
                continue;
            }

            if (paddedBrief.Length > 0
                && SnippetAlreadyInBrief(rawSnippet, normalized, paddedBrief))
            {
                continue;
            }

            if (!seenSnippets.Add(normalized))
            {
                continue;
            }

            string sanitized = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(
                rawSnippet,
                maxChars: Math.Max(1, maxChars));
            sanitized = StripPinPrefix(sanitized);
            if (sanitized.Length == 0)
            {
                continue;
            }

            string label = FormatSourceLabel(
                candidate.Row.RelPath,
                candidate.Row.SourceKind,
                candidate.EntryDate);
            string prefix = "- [" + label + "] ";
            string sanitizedNormalized = MemoryQuerySanitizer.NormalizeForDedup(sanitized);
            if (sanitizedNormalized.Length > 0
                && paddedBrief.Length > 0
                && SnippetAlreadyInBrief(sanitized, sanitizedNormalized, paddedBrief))
            {
                continue;
            }

            int separator = lines.Count > 0 ? 1 : 0;
            int availableForLine = maxChars - envelopeLength - usedChars - separator;
            if (availableForLine <= prefix.Length)
            {
                break;
            }

            int availableForSnippet = availableForLine - prefix.Length;
            string finalSnippet = sanitized;
            if (finalSnippet.Length > availableForSnippet
                || Normalization.RuneLength(finalSnippet) > availableForSnippet)
            {
                finalSnippet = TruncateToBudget(finalSnippet, availableForSnippet).TrimEnd();
                if (finalSnippet.Length == 0)
                {
                    break;
                }
            }

            string line = prefix + finalSnippet;
            lines.Add(line);
            usedChars += separator + line.Length;
            hits.Add(new MemoryRecallHit(
                candidate.Row.RelPath,
                label,
                candidate.Row.SourceKind,
                candidate.EntryDate,
                candidate.Row.LineNumber,
                finalSnippet,
                candidate.Score));

            if (finalSnippet.Length < sanitized.Length
                || Normalization.RuneLength(finalSnippet) < Normalization.RuneLength(sanitized))
            {
                // The budget was consumed by this truncated line.
                break;
            }
        }

        if (hits.Count == 0)
        {
            return new MemoryRecallResult([], "", indexRebuilt);
        }

        string inner = string.Join("\n", lines);
        string finalInner = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(
            inner,
            maxChars: Math.Max(1, maxChars));
        if (string.IsNullOrEmpty(finalInner))
        {
            return new MemoryRecallResult([], "", indexRebuilt);
        }

        if (!string.Equals(finalInner, inner, StringComparison.Ordinal))
        {
            string[] finalLines = finalInner.Split('\n');
            var keptLines = new List<string>(finalLines.Length);
            var keptHits = new List<MemoryRecallHit>(finalLines.Length);
            int cursor = 0;
            for (int index = 0; index < lines.Count && cursor < finalLines.Length; index++)
            {
                if (string.Equals(lines[index], finalLines[cursor], StringComparison.Ordinal))
                {
                    keptLines.Add(lines[index]);
                    keptHits.Add(hits[index]);
                    cursor++;
                }
            }

            if (keptHits.Count == 0)
            {
                return new MemoryRecallResult([], "", indexRebuilt);
            }

            hits = keptHits;
            lines = keptLines;
            inner = string.Join("\n", lines);
            finalInner = string.Equals(finalInner, inner, StringComparison.Ordinal)
                ? finalInner
                : string.Join("\n", finalLines);
        }

        string block = HeaderLine
            + "\n"
            + GuidanceLine
            + "\n"
            + finalInner
            + "\n"
            + FooterLine;
        return new MemoryRecallResult(hits, block, indexRebuilt);
    }

    private static string TruncateToBudget(string text, int maxUtf16Chars)
    {
        if (text.Length <= maxUtf16Chars)
        {
            return text;
        }

        var builder = new StringBuilder(Math.Max(0, maxUtf16Chars));
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (builder.Length + rune.Utf16SequenceLength > maxUtf16Chars)
            {
                break;
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    private static bool SnippetAlreadyInBrief(
        string rawSnippet,
        string normalizedSnippet,
        string paddedNormalizedBrief)
    {
        if (paddedNormalizedBrief.Contains(" " + normalizedSnippet + " ", StringComparison.Ordinal))
        {
            return true;
        }

        string withoutDate = StripLeadingDisplayDate(rawSnippet);
        if (string.Equals(withoutDate, rawSnippet, StringComparison.Ordinal))
        {
            return false;
        }

        string normalizedBody = MemoryQuerySanitizer.NormalizeForDedup(withoutDate);
        return normalizedBody.Length > 0
            && paddedNormalizedBrief.Contains(" " + normalizedBody + " ", StringComparison.Ordinal);
    }

    private static string StripLeadingDisplayDate(string text)
    {
        string trimmed = text.Trim();
        Match match = LeadingDisplayDateRegex.Match(trimmed);
        return match.Success ? trimmed[match.Length..].TrimStart() : trimmed;
    }

    private IReadOnlyList<MemorySearchHit> LinearSearch(
        List<ScannedFile> files,
        IReadOnlyList<string> tokens,
        MemorySearchFilter filter)
    {
        var hits = new List<MemorySearchHit>();
        foreach (ScannedFile file in files)
        {
            if (!MatchesScope(file.SourceKind, filter.Scope))
            {
                continue;
            }

            List<IndexedLine>? lines = ReadIndexableLines(file);
            if (lines is null)
            {
                continue;
            }

            foreach (IndexedLine line in lines)
            {
                DateOnly? lineDate = ParseIsoDate(line.EntryDate);
                if (!MatchesDate(lineDate, filter))
                {
                    continue;
                }

                string lower = line.Content.ToLowerInvariant();
                int matched = 0;
                foreach (string token in tokens)
                {
                    if (lower.Contains(token, StringComparison.Ordinal))
                    {
                        matched++;
                    }
                }

                if (matched == 0)
                {
                    continue;
                }

                hits.Add(new MemorySearchHit
                {
                    RelativePath = file.RelPath,
                    LineNumber = line.LineNumber,
                    Snippet = Normalization.TakeRunes(
                        StripPinPrefix(line.Content.Trim()),
                        MemoryGuardrails.MaxSnippetChars),
                    SourceLabel = FormatSourceLabel(file.RelPath, file.SourceKind, lineDate),
                    EntryDate = lineDate,
                    Score = matched,
                });
            }
        }

        return hits
            .OrderByDescending(hit => hit.Score)
            .ThenBy(hit => hit.RelativePath, StringComparer.Ordinal)
            .ThenBy(hit => hit.LineNumber)
            .Take(filter.MaxResults)
            .ToList();
    }

    private List<RecallRow> LinearRecallRows(
        List<ScannedFile> files,
        IReadOnlyList<string> tokens)
    {
        var rows = new List<RecallRow>();
        long rowId = 0;
        foreach (ScannedFile file in files)
        {
            List<IndexedLine>? lines = ReadIndexableLines(file);
            if (lines is null)
            {
                continue;
            }

            foreach (IndexedLine line in lines)
            {
                IReadOnlyList<string> contentTokens = MemoryQuerySanitizer.ExtractTokens(line.Content);
                if (contentTokens.Count == 0)
                {
                    continue;
                }

                var contentSet = new HashSet<string>(contentTokens, StringComparer.Ordinal);
                int matched = 0;
                double matchedWeight = 0.0;
                foreach (string token in tokens)
                {
                    bool found = contentSet.Contains(token)
                        || contentTokens.Any(candidate =>
                            candidate.StartsWith(token, StringComparison.Ordinal)
                            || (token.Length >= 3 && candidate.Length >= 3
                                && token.StartsWith(candidate, StringComparison.Ordinal)));
                    if (found)
                    {
                        matched++;
                        matchedWeight += TokenWeight(token);
                    }
                }

                if (matched == 0)
                {
                    continue;
                }

                rowId++;
                rows.Add(new RecallRow(
                    rowId,
                    file.RelPath,
                    file.SourceKind,
                    line.EntryDate,
                    line.LineNumber,
                    line.Content,
                    0.0)
                {
                    MatchedTokenCount = matched,
                    MatchedWeight = matchedWeight,
                });
            }
        }

        return rows;
    }

    private static bool MatchesScope(string sourceKind, MemorySearchScope scope) =>
        scope switch
        {
            MemorySearchScope.JournalsOnly => string.Equals(sourceKind, "journal", StringComparison.Ordinal),
            MemorySearchScope.NotesOnly => !string.Equals(sourceKind, "journal", StringComparison.Ordinal),
            _ => true,
        };

    private static bool MatchesDate(DateOnly? date, MemorySearchFilter filter)
    {
        if (filter.FromDate is null && filter.ToDate is null)
        {
            return true;
        }

        if (date is null)
        {
            return false;
        }

        if (filter.FromDate is not null && date.Value < filter.FromDate.Value)
        {
            return false;
        }

        if (filter.ToDate is not null && date.Value > filter.ToDate.Value)
        {
            return false;
        }

        return true;
    }

    private ScanStatus ScanFiles(out List<ScannedFile> files)
    {
        files = ScanFilesCore(out ScanStatus status);
        return status;
    }

    private List<ScannedFile> ScanFilesCore(out ScanStatus status)
    {
        var files = new List<ScannedFile>();
        if (!TryValidateProfileRoot(out string root))
        {
            status = ScanStatus.Invalid;
            return files;
        }

        if (!Directory.Exists(root))
        {
            status = File.Exists(root) ? ScanStatus.Invalid : ScanStatus.Missing;
            return files;
        }

        try
        {
            string indexPath = Path.Combine(root, IndexMemoryFileName());
            AddScannedFile(files, root, indexPath, "MEMORY.md", "memory", null);

            foreach (string candidate in Directory.EnumerateFiles(root, "*.md", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(candidate);
                if (string.Equals(name, IndexMemoryFileName(), StringComparison.OrdinalIgnoreCase)
                    || !IsSafeRelativeName(name))
                {
                    continue;
                }

                AddScannedFile(files, root, candidate, name, "topic", null);
            }

            string journalDirectory = Path.Combine(root, "journal");
            if (!HasReparsePoint(journalDirectory) && Directory.Exists(journalDirectory))
            {
                FileAttributes journalAttributes = _getAttributes(journalDirectory);
                if ((journalAttributes & FileAttributes.ReparsePoint) == 0
                    && (journalAttributes & FileAttributes.Directory) != 0)
                {
                    foreach (string candidate in Directory.EnumerateFiles(journalDirectory, "*.md", SearchOption.TopDirectoryOnly))
                    {
                        string name = Path.GetFileName(candidate);
                        if (!IsSafeRelativeName(name))
                        {
                            continue;
                        }

                        DateOnly? fileDate = null;
                        Match daily = DailyJournalFileRegex.Match(name);
                        if (daily.Success)
                        {
                            fileDate = ParseIsoDate(daily.Groups[1].Value);
                            if (fileDate is null)
                            {
                                continue;
                            }
                        }
                        else if (!MonthlyJournalFileRegex.IsMatch(name))
                        {
                            continue;
                        }

                        AddScannedFile(files, root, candidate, "journal/" + name, "journal", fileDate);
                    }
                }
            }
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            _logger.LogWarning("Could not scan memory directory {Path}: {Reason}", root, ex.Message);
            status = ScanStatus.Invalid;
            return [];
        }

        files.Sort((left, right) => string.Compare(left.RelPath, right.RelPath, StringComparison.Ordinal));
        status = ScanStatus.Ok;
        return files;
    }

    private static string IndexMemoryFileName() => "MEMORY.md";

    private void AddScannedFile(
        List<ScannedFile> files,
        string root,
        string candidate,
        string relativePath,
        string sourceKind,
        DateOnly? fileDate)
    {
        try
        {
            string full = Path.GetFullPath(candidate);
            if (!IsUnderRoot(full, root) || HasReparsePoint(full))
            {
                return;
            }

            var info = new FileInfo(full);
            if (!info.Exists || info.Length > MaxFileBytes)
            {
                return;
            }

            files.Add(new ScannedFile(
                relativePath,
                full,
                sourceKind,
                fileDate,
                fileDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                info.LastWriteTimeUtc.Ticks,
                info.Length));
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            // Skip unreadable or vanishing files; the next pass retries.
        }
    }

    private List<IndexedLine>? ReadIndexableLines(ScannedFile file)
    {
        try
        {
            if (HasReparsePoint(file.FullPath))
            {
                return null;
            }

            var info = new FileInfo(file.FullPath);
            if (!info.Exists || info.Length > MaxFileBytes)
            {
                return null;
            }

            byte[] bytes = File.ReadAllBytes(file.FullPath);
            if (bytes.Length > MaxFileBytes)
            {
                return null;
            }

            string text = Encoding.UTF8.GetString(bytes);
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text[1..];
            }

            string[] rawLines = text.Split('\n');
            var lines = new List<IndexedLine>();
            for (int index = 0; index < rawLines.Length; index++)
            {
                string trimmed = rawLines[index].TrimEnd('\r').Trim();
                if (trimmed.Length == 0 || IsDividerLine(trimmed) || IsCodeFenceMarker(trimmed))
                {
                    continue;
                }

                string content = StripPinPrefix(trimmed);
                if (content.Length == 0)
                {
                    continue;
                }

                DateOnly? lineDate = file.SourceKind == "journal" && file.FileDate is not null
                    ? file.FileDate
                    : TryExtractLineDate(content);
                lines.Add(new IndexedLine(
                    index + 1,
                    content,
                    lineDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""));
            }

            return lines;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            _logger.LogDebug("Could not read memory file {Path}: {Reason}", file.FullPath, ex.Message);
            return null;
        }
    }

    private static bool IsDividerLine(string trimmed)
    {
        if (trimmed.Length < 3)
        {
            return false;
        }

        foreach (char ch in trimmed)
        {
            if (ch != '-')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsCodeFenceMarker(string trimmed) =>
        trimmed.StartsWith("```", StringComparison.Ordinal)
        || trimmed.StartsWith("~~~", StringComparison.Ordinal);

    private static string StripPinPrefix(string text)
    {
        string trimmed = text.Trim();
        Match match = PinDisplayPrefixRegex.Match(trimmed);
        return match.Success ? trimmed[match.Length..].TrimStart() : trimmed;
    }

    private static DateOnly? TryExtractLineDate(string line)
    {
        Match match = LeadingLineDateRegex.Match(line);
        if (!match.Success)
        {
            return null;
        }

        string raw = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return ParseIsoDate(raw);
    }

    private static DateOnly? ParseIsoDate(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return DateOnly.TryParseExact(
            value,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateOnly parsed)
            ? parsed
            : null;
    }

    private static double TokenWeight(string token)
    {
        int length = Normalization.RuneLength(token);
        return 1.0 + (Math.Min(length, 10) * 0.1);
    }

    private static double RecencyMultiplier(string sourceKind, DateOnly? entryDate, DateOnly today)
    {
        if (entryDate is null)
        {
            return string.Equals(sourceKind, "journal", StringComparison.Ordinal) ? 1.0 : 1.05;
        }

        int ageDays = today.DayNumber - entryDate.Value.DayNumber;
        if (ageDays <= 7)
        {
            return 1.25;
        }

        if (ageDays <= 30)
        {
            return 1.10;
        }

        return 1.0;
    }

    private static string FormatSourceLabel(string relPath, string sourceKind, DateOnly? entryDate)
    {
        if (string.Equals(sourceKind, "memory", StringComparison.Ordinal))
        {
            return "Saved Notes";
        }

        if (string.Equals(sourceKind, "journal", StringComparison.Ordinal))
        {
            if (entryDate is not null)
            {
                return entryDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " Journal";
            }

            string name = Path.GetFileNameWithoutExtension(relPath);
            return name.Length > 0 ? name + " Journal" : "Journal";
        }

        string topicName = Path.GetFileNameWithoutExtension(relPath);
        if (topicName.Length == 0)
        {
            return "Topic";
        }

        string spaced = topicName.Replace('-', ' ').Replace('_', ' ');
        string title = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(spaced);
        return "Topic: " + title;
    }

    private bool TryValidateProfileRoot(out string root)
    {
        root = "";
        if (_profileDirectory.Length == 0)
        {
            return false;
        }

        if (HasForbiddenPrefix(_profileDirectory) || !AreAllPathSegmentsSafe(_profileDirectory))
        {
            return false;
        }

        if (HasReparsePointInAncestors(_profileDirectory))
        {
            return false;
        }

        if (!Directory.Exists(_profileDirectory))
        {
            if (File.Exists(_profileDirectory))
            {
                return false;
            }

            root = _profileDirectory;
            return true;
        }

        try
        {
            FileAttributes attributes = _getAttributes(_profileDirectory);
            if ((attributes & FileAttributes.ReparsePoint) != 0
                || (attributes & FileAttributes.Directory) == 0)
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }

        root = _profileDirectory;
        return true;
    }

    private bool EnsureIndexDirectorySafe()
    {
        if (_indexDirectory.Length == 0)
        {
            _logger.LogDebug("Memory index directory path is empty");
            return false;
        }

        if (HasForbiddenPrefix(_indexDirectory) || !IsUnderRoot(_indexDirectory, _profileDirectory))
        {
            _logger.LogDebug(
                "Memory index directory rejected by prefix/root checks: index='{Index}' root='{Root}' forbidden={Forbidden} under={Under}",
                _indexDirectory,
                _profileDirectory,
                HasForbiddenPrefix(_indexDirectory),
                IsUnderRoot(_indexDirectory, _profileDirectory));
            return false;
        }

        try
        {
            if (HasReparsePoint(_indexDirectory))
            {
                _logger.LogDebug("Memory index directory is a reparse point: {Path}", _indexDirectory);
                return false;
            }

            if (File.Exists(_indexDirectory))
            {
                _logger.LogDebug("Memory index path is a file: {Path}", _indexDirectory);
                return false;
            }

            if (Directory.Exists(_indexDirectory))
            {
                FileAttributes attributes = _getAttributes(_indexDirectory);
                _logger.LogDebug(
                    "Memory index directory already exists with attributes {Attributes}",
                    attributes);
                return (attributes & FileAttributes.ReparsePoint) == 0
                    && (attributes & FileAttributes.Directory) != 0;
            }

            Directory.CreateDirectory(_indexDirectory);
            if (HasReparsePoint(_indexDirectory))
            {
                _logger.LogDebug("Created memory index directory is a reparse point: {Path}", _indexDirectory);
                return false;
            }

            FileAttributes created = _getAttributes(_indexDirectory);
            _logger.LogDebug(
                "Created memory index directory {Path} with attributes {Attributes}",
                _indexDirectory,
                created);
            return (created & FileAttributes.ReparsePoint) == 0
                && (created & FileAttributes.Directory) != 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Could not create memory index directory {Path}", _indexDirectory);
            return false;
        }
    }

    private bool TryDeleteDatabaseFiles()
    {
        if (_indexDirectory.Length == 0 || !IsUnderRoot(_indexDirectory, _profileDirectory))
        {
            return false;
        }

        try
        {
            if (HasReparsePoint(_indexDirectory))
            {
                return false;
            }

            if (File.Exists(_indexDirectory))
            {
                return false;
            }

            foreach (string suffix in new[] { "", "-wal", "-shm" })
            {
                string target = _databasePath + suffix;
                if (!IsUnderRoot(target, _indexDirectory))
                {
                    return false;
                }

                if (HasReparsePoint(target))
                {
                    return false;
                }

                if (!File.Exists(target))
                {
                    continue;
                }

                FileAttributes attributes = _getAttributes(target);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    return false;
                }

                File.Delete(target);
            }

            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    private static bool IsSafeRelativeName(string name)
    {
        if (string.IsNullOrEmpty(name) || name[0] == '.')
        {
            return false;
        }

        if (name.IndexOfAny(['\\', '/', ':', '\0']) >= 0)
        {
            return false;
        }

        if (name.Length != name.TrimEnd('.', ' ').Length)
        {
            return false;
        }

        return !IsReservedDeviceName(name);
    }

    private static bool IsReservedDeviceName(string name)
    {
        int dot = name.IndexOf('.');
        string stem = dot >= 0 ? name[..dot] : name;
        return ReservedDeviceNames.Contains(stem.Trim());
    }

    private static bool AreAllPathSegmentsSafe(string fullPath)
    {
        string[] segments = fullPath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            if (segment.Length == 2
                && char.IsLetter(segment[0])
                && segment[1] == ':')
            {
                continue;
            }

            if (segment.Trim().Length != segment.Length
                || segment.Length != segment.TrimEnd('.', ' ').Length
                || segment.IndexOf(':') >= 0
                || IsReservedDeviceName(segment))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasForbiddenPrefix(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return true;
        }

        if (path.Length >= 2 && (path[0] == '\\' || path[0] == '/') && (path[1] == '\\' || path[1] == '/'))
        {
            return true;
        }

        if (path.StartsWith("\\\\?\\", StringComparison.Ordinal)
            || path.StartsWith("\\\\.\\", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static bool IsUnderRoot(string candidate, string root)
    {
        if (root.Length == 0)
        {
            return false;
        }

        string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return candidate.StartsWith(prefix, comparison);
    }

    private bool HasReparsePoint(string path)
    {
        try
        {
            return (_getAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return true;
        }
    }

    private bool HasReparsePointInAncestors(string path)
    {
        string? current = path;
        while (!string.IsNullOrEmpty(current))
        {
            if (HasReparsePoint(current))
            {
                return true;
            }

            string? parent;
            try
            {
                parent = Path.GetDirectoryName(current);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return true;
            }

            if (string.IsNullOrEmpty(parent)
                || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }

        return false;
    }

    private static string TryGetFullPath(string path)
    {
        try
        {
            if (path.IndexOf('\0') >= 0)
            {
                return "";
            }

            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException
            or NotSupportedException
            or PathTooLongException
            or System.Security.SecurityException)
        {
            return "";
        }
    }

    private static void ExecuteNonQuery(SqliteConnection connection, string sql) =>
        ExecuteNonQuery(connection, sql, transaction: null);

    private static void ExecuteNonQuery(
        SqliteConnection connection,
        string sql,
        SqliteTransaction? transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static bool IsFileAccessException(Exception ex) =>
        ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;

    private enum ScanStatus
    {
        Ok,
        Missing,
        Invalid,
    }

    private sealed class InvalidIndexSchemaException : Exception
    {
    }

    private sealed record IndexedFileRow(
        string RelPath,
        long MtimeUtcTicks,
        long SizeBytes,
        string SourceKind,
        string EntryDate);

    private sealed record IndexedLine(int LineNumber, string Content, string EntryDate);

    private sealed record ScannedFile(
        string RelPath,
        string FullPath,
        string SourceKind,
        DateOnly? FileDate,
        string FileEntryDate,
        long MtimeTicks,
        long Size);

    private sealed record SearchRow(
        string RelPath,
        string SourceKind,
        string EntryDate,
        int LineNumber,
        string Content,
        double Score);

    private sealed class RecallRow
    {
        public RecallRow(
            long rowId,
            string relPath,
            string sourceKind,
            string entryDate,
            int lineNumber,
            string content,
            double score)
        {
            RowId = rowId;
            RelPath = relPath;
            SourceKind = sourceKind;
            EntryDate = entryDate;
            LineNumber = lineNumber;
            Content = content;
            Score = score;
        }

        public long RowId { get; }

        public string RelPath { get; }

        public string SourceKind { get; }

        public string EntryDate { get; }

        public int LineNumber { get; }

        public string Content { get; }

        public double Score { get; }

        public int MatchedTokenCount { get; set; }

        public double MatchedWeight { get; set; }
    }

    private sealed record RecallCandidate(RecallRow Row, DateOnly? EntryDate, double Score);
}
