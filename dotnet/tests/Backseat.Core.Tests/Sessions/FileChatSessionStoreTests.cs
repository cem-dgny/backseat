using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Sessions;
using Backseat.Core.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.Sessions;

public sealed class FileChatSessionStoreTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 18, 9, 45, 12, TimeSpan.Zero);

    private const string ValidId = "20261218-094512-a1b2c3d4";

    private static string Timestamp(DateTimeOffset value) => ChatSessionPath.FormatTimestamp(value);

    private static ChatSessionTurnRecord Turn(
        string turnId,
        string question = "Where should I go?",
        string answer = "Go north.",
        string mode = "vision",
        string status = "done",
        string model = "gemini-4-neon-low",
        string? createdAt = null,
        int? ttftMs = 100,
        int? totalMs = 200,
        IReadOnlyList<ChatSessionAttachmentRecord>? attachments = null)
    {
        return new ChatSessionTurnRecord
        {
            TurnId = turnId,
            Question = question,
            Answer = answer,
            Mode = mode,
            Status = status,
            Model = model,
            CreatedAt = createdAt ?? Timestamp(BaseTime.AddSeconds(1)),
            TtftMs = ttftMs,
            TotalMs = totalMs,
            Attachments = attachments ?? [],
        };
    }

    private static string MetaJson(
        string id,
        string profile = "poe2",
        string? createdAt = null,
        string? updatedAt = null,
        string title = "Test",
        string model = "gemini-4-neon-low",
        bool closed = false,
        int version = 1)
    {
        string created = createdAt ?? Timestamp(BaseTime);
        return new JsonObject
        {
            ["kind"] = "meta",
            ["version"] = version,
            ["id"] = id,
            ["profile"] = profile,
            ["created_at"] = created,
            ["updated_at"] = updatedAt ?? created,
            ["title"] = title,
            ["model"] = model,
            ["closed"] = closed,
        }.ToJsonString();
    }

    private static string TurnJson(
        string turnId,
        string question = "Question",
        string answer = "Answer",
        string? createdAt = null)
    {
        return new JsonObject
        {
            ["kind"] = "turn",
            ["turn_id"] = turnId,
            ["question"] = question,
            ["answer"] = answer,
            ["mode"] = "vision",
            ["status"] = "done",
            ["model"] = "gemini-4-neon-low",
            ["created_at"] = createdAt ?? Timestamp(BaseTime.AddSeconds(1)),
        }.ToJsonString();
    }

    private static void WriteRawSession(string root, string profile, string id, string content)
    {
        string path = ChatSessionPath.SessionFilePath(root, profile, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string SessionPath(FileChatSessionStore store, string profile, string id) =>
        ChatSessionPath.SessionFilePath(store.SessionsRoot, profile, id);

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = BaseTime;

        public double UnixSeconds => UtcNow.ToUnixTimeMilliseconds() / 1000.0;

        public double MonotonicSeconds => 0;
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }

    private sealed class ThrowingFileStore : IAtomicFileStore
    {
        public Func<string, string, Exception> CreateError { get; set; } =
            (_, _) => new IOException("disk full");

        public void WriteText(string path, string content)
        {
            throw CreateError(path, content);
        }
    }

    [Fact]
    public void AppendTurn_creates_meta_and_turn_jsonl_utf8_no_bom_lf_only()
    {
        using var temp = new TempDirectory();
        var clock = new FixedClock();
        var store = new FileChatSessionStore(temp.Combine(".backseat-sessions"), clock);
        string createdAt = Timestamp(BaseTime.AddSeconds(10));
        ChatSessionTurnRecord turn = Turn(
            "turn-1",
            "Where should I go?",
            "Go north.",
            createdAt: createdAt);

        Assert.True(store.AppendTurn("poe2", ValidId, turn));

        string path = SessionPath(store, "poe2", ValidId);
        Assert.True(File.Exists(path));
        Assert.Equal(ValidId + ".jsonl", Path.GetFileName(path));
        Assert.Equal("poe2", Path.GetFileName(Path.GetDirectoryName(path)));

        byte[] bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        string text = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
        Assert.EndsWith("\n", text, StringComparison.Ordinal);

        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);

        JsonObject meta = Assert.IsType<JsonObject>(JsonNode.Parse(lines[0]));
        Assert.Equal("meta", (string?)meta["kind"]);
        Assert.Equal(1, (int?)meta["version"]);
        Assert.Equal(ValidId, (string?)meta["id"]);
        Assert.Equal("poe2", (string?)meta["profile"]);
        Assert.Equal(createdAt, (string?)meta["created_at"]);
        Assert.Equal(createdAt, (string?)meta["updated_at"]);
        Assert.Equal("Where should I go?", (string?)meta["title"]);
        Assert.Equal("gemini-4-neon-low", (string?)meta["model"]);
        Assert.False((bool?)meta["closed"]);

        JsonObject turnJson = Assert.IsType<JsonObject>(JsonNode.Parse(lines[1]));
        Assert.Equal("turn", (string?)turnJson["kind"]);
        Assert.Equal("turn-1", (string?)turnJson["turn_id"]);
        Assert.Equal("vision", (string?)turnJson["mode"]);
        Assert.Equal("done", (string?)turnJson["status"]);
        Assert.Equal(100, (int?)turnJson["ttft_ms"]);
        Assert.Equal(200, (int?)turnJson["total_ms"]);

        ChatSessionRecord? record = store.LoadSession("poe2", ValidId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.TurnCount);
        Assert.Equal("Where should I go?", record.Meta.Title);
        Assert.False(record.Meta.Closed);
    }

    [Fact]
    public void Empty_session_never_creates_file_until_first_turn()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var store = new FileChatSessionStore(root);
        string profileDir = ChatSessionPath.ProfileDirectory(root, "poe2");

        Assert.Empty(store.ListSessions("poe2"));
        Assert.Null(store.LoadLatestActiveSession("poe2"));
        Assert.True(store.CloseSession("poe2", ValidId));
        Assert.False(Directory.Exists(profileDir));
        Assert.False(Directory.Exists(root));

        Assert.True(store.AppendTurn("poe2", ValidId, Turn("turn-1")));
        Assert.Single(store.ListSessions("poe2"));
        Assert.True(Directory.Exists(profileDir));
    }

    [Fact]
    public void Malformed_profile_keys_are_sanitized_under_root()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var store = new FileChatSessionStore(root);

        Assert.Equal("default", ChatSessionPath.SafeProfileKey(null));
        Assert.Equal("default", ChatSessionPath.SafeProfileKey(""));
        Assert.Equal("default", ChatSessionPath.SafeProfileKey("   "));
        Assert.Equal("poe2", ChatSessionPath.SafeProfileKey("../poe2"));
        Assert.Equal("a-b", ChatSessionPath.SafeProfileKey("a/b"));
        Assert.Equal("a-b", ChatSessionPath.SafeProfileKey("A B"));
        Assert.Equal("a-b", ChatSessionPath.SafeProfileKey("a\\B"));
        Assert.Equal("poe2", ChatSessionPath.SafeProfileKey("POE2"));
        Assert.Equal("default", ChatSessionPath.SafeProfileKey("..."));
        Assert.Equal("nul-profile", ChatSessionPath.SafeProfileKey("nul"));
        Assert.Equal("nul-profile", ChatSessionPath.SafeProfileKey("NUL."));
        Assert.Equal("con-profile", ChatSessionPath.SafeProfileKey("CON"));
        Assert.Equal("prn-profile", ChatSessionPath.SafeProfileKey("prn"));
        Assert.Equal("aux-profile", ChatSessionPath.SafeProfileKey("aux"));
        Assert.Equal("com1-profile", ChatSessionPath.SafeProfileKey("COM1"));
        Assert.Equal("lpt9-profile", ChatSessionPath.SafeProfileKey("lpt9"));
        Assert.Equal("com0", ChatSessionPath.SafeProfileKey("com0"));
        Assert.Equal("console", ChatSessionPath.SafeProfileKey("console"));
        Assert.Equal("nul-profile", ChatSessionPath.SafeProfileKey("nul-profile"));

        string longKey = new string('A', 64) + "------x";
        Assert.Equal(new string('a', 64), ChatSessionPath.SafeProfileKey(longKey));

        Assert.True(store.AppendTurn("../poe2", ValidId, Turn("turn-1")));
        string path = ChatSessionPath.SessionFilePath(root, "../poe2", ValidId);
        Assert.True(File.Exists(path));
        Assert.StartsWith(
            Path.GetFullPath(root) + Path.DirectorySeparatorChar,
            path,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        Assert.Equal("poe2", Path.GetFileName(Path.GetDirectoryName(path)));
        Assert.Single(store.ListSessions("../poe2"));

        Assert.Throws<ArgumentException>(
            () => ChatSessionPath.SessionFilePath(root, "poe2", "../escape"));
    }

    [Fact]
    public void Invalid_session_ids_return_false_or_null_for_all_operations()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var store = new FileChatSessionStore(root);
        string[] invalid =
        [
            "../x",
            "",
            "20261218-094512-A1B2C3D4",
            "short",
            "20261218-094512-a1b2c3d",
            "20261218-094512-a1b2c3d4x",
            "20261218-094512-a1b2c3d4\n",
        ];

        foreach (string id in invalid)
        {
            Assert.False(store.AppendTurn("poe2", id, Turn("turn-1")));
            Assert.Null(store.LoadSession("poe2", id));
            Assert.False(store.AppendCompaction("poe2", id, new ChatSessionCompactionRecord { Id = "cmp-1" }));
            Assert.False(store.CloseSession("poe2", id));
            Assert.False(store.DeleteSession("poe2", id));
        }

        Assert.False(store.AppendTurn("", ValidId, Turn("turn-1")));
        Assert.False(store.AppendTurn("poe2", ValidId, Turn("")));
        Assert.False(store.AppendTurn("poe2", ValidId, Turn("   ")));
        Assert.False(store.AppendTurn("poe2", ValidId, null!));
        Assert.Null(store.LoadSession("", ValidId));
        Assert.False(store.AppendCompaction("poe2", ValidId, null!));
        Assert.False(store.DeleteSession("", ValidId));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void AppendTurn_roundtrips_fields_and_persists_metadata_only()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var store = new FileChatSessionStore(root);
        var attachments = new List<ChatSessionAttachmentRecord>
        {
            new() { Kind = "image", Label = "Screenshot 1", Detail = "1600x900" },
            new() { Kind = "clipboard", Label = "Copied item", Detail = "Rare Wand" },
            new() { Kind = "image", Label = "", Detail = "" },
        };
        string t1 = Timestamp(BaseTime.AddSeconds(1));
        string t2 = Timestamp(BaseTime.AddSeconds(2));
        string t3 = Timestamp(BaseTime.AddSeconds(3));
        string t4 = Timestamp(BaseTime.AddSeconds(4));

        Assert.True(store.AppendTurn(
            "poe2",
            ValidId,
            Turn(
                "turn-1",
                "  First   question? \u00e9",
                "Answer with \u00b7 dot",
                "vision",
                "done",
                "model-first",
                t1,
                10,
                20,
                attachments)));
        Assert.True(store.AppendTurn(
            "poe2",
            ValidId,
            Turn("turn-2", "Q2", "A2", "clipboard", "error", "model-2", t2, null, null)));
        Assert.True(store.AppendTurn(
            "poe2",
            ValidId,
            Turn("turn-3", "Q3", "A3", "voice", "done", "model-3", t3, 30, 40)));
        Assert.True(store.AppendTurn(
            "poe2",
            ValidId,
            Turn("turn-4", "Q4", "A4", "typed", "error", "model-4", t4, 50, 60)));

        ChatSessionRecord? record = store.LoadSession("poe2", ValidId);
        Assert.NotNull(record);
        ChatSessionRecord session = record!;
        Assert.Equal("First question? \u00e9", session.Meta.Title);
        Assert.Equal("model-first", session.Meta.Model);
        Assert.Equal("poe2", session.Meta.Profile);
        Assert.Equal(t1, session.Meta.CreatedAt);
        Assert.Equal(t4, session.Meta.UpdatedAt);
        Assert.False(session.Meta.Closed);
        Assert.Equal(4, session.TurnCount);

        IReadOnlyList<ChatSessionTurnRecord> turns = session.Turns;
        Assert.Equal(["turn-1", "turn-2", "turn-3", "turn-4"], turns.Select(t => t.TurnId).ToArray());
        Assert.Equal(
            ["vision", "clipboard", "voice", "typed"],
            turns.Select(t => t.Mode).ToArray());
        Assert.Equal(["done", "error", "done", "error"], turns.Select(t => t.Status).ToArray());
        Assert.Equal(["model-first", "model-2", "model-3", "model-4"], turns.Select(t => t.Model).ToArray());
        Assert.Equal("  First   question? \u00e9", turns[0].Question);
        Assert.Equal("Answer with \u00b7 dot", turns[0].Answer);
        Assert.Equal(10, turns[0].TtftMs);
        Assert.Equal(20, turns[0].TotalMs);
        Assert.Null(turns[1].TtftMs);
        Assert.Null(turns[1].TotalMs);
        Assert.Equal([t1, t2, t3, t4], turns.Select(t => t.CreatedAt).ToArray());
        Assert.Equal(3, turns[0].Attachments.Count);
        Assert.Equal("image", turns[0].Attachments[0].Kind);
        Assert.Equal("Screenshot 1", turns[0].Attachments[0].Label);
        Assert.Equal("1600x900", turns[0].Attachments[0].Detail);
        Assert.Equal("", turns[0].Attachments[2].Label);
        Assert.Equal("", turns[0].Attachments[2].Detail);

        string raw = File.ReadAllText(SessionPath(store, "poe2", ValidId), Encoding.UTF8);
        Assert.DoesNotContain("preview", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"data\"", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            Convert.ToBase64String(Encoding.UTF8.GetBytes("raw-image-bytes")),
            raw,
            StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", raw, StringComparison.Ordinal);

        string[] lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        JsonObject firstTurn = Assert.IsType<JsonObject>(JsonNode.Parse(lines[1]));
        Assert.Null(firstTurn["preview"]);
        Assert.Null(firstTurn["data"]);
        JsonArray rawAttachments = Assert.IsType<JsonArray>(firstTurn["attachments"]);
        JsonObject firstAttachment = Assert.IsType<JsonObject>(rawAttachments[0]);
        Assert.Equal(
            ["kind", "label", "detail"],
            firstAttachment.Select(pair => pair.Key).ToArray());

        JsonObject secondTurn = Assert.IsType<JsonObject>(JsonNode.Parse(lines[2]));
        Assert.False(secondTurn.ContainsKey("ttft_ms"));
        Assert.False(secondTurn.ContainsKey("total_ms"));

        IReadOnlyList<ChatSessionSummary> summaries = store.ListSessions("poe2");
        ChatSessionSummary summary = Assert.Single(summaries);
        Assert.Equal(t4, summary.UpdatedAt);
        Assert.Equal(4, summary.TurnCount);
        Assert.True(summary.IsActive);
    }

    [Fact]
    public void AppendTurn_roundtrips_capture_mode_and_accepts_legacy_files_without_it()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var store = new FileChatSessionStore(root);

        Assert.True(store.AppendTurn(
            "poe2",
            ValidId,
            Turn("turn-open-mic") with { CaptureMode = "open_mic" }));
        Assert.True(store.AppendTurn(
            "poe2",
            ValidId,
            Turn("turn-alias") with { CaptureMode = "tap_to_talk" }));
        Assert.True(store.AppendTurn(
            "poe2",
            ValidId,
            Turn("turn-legacy")));

        ChatSessionRecord? record = store.LoadSession("poe2", ValidId);
        Assert.NotNull(record);
        IReadOnlyList<ChatSessionTurnRecord> turns = record!.Turns;
        Assert.Equal(
            ["open_mic", "tap_silence", ""],
            turns.Select(turn => turn.CaptureMode).ToArray());

        string raw = File.ReadAllText(SessionPath(store, "poe2", ValidId), Encoding.UTF8);
        string[] lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        JsonObject openMic = Assert.IsType<JsonObject>(JsonNode.Parse(lines[1]));
        Assert.Equal("open_mic", (string?)openMic["capture_mode"]);
        JsonObject legacy = Assert.IsType<JsonObject>(JsonNode.Parse(lines[3]));
        Assert.False(legacy.ContainsKey("capture_mode"));
    }

    [Fact]
    public void AppendCompaction_appends_line_and_missing_session_is_not_created()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var store = new FileChatSessionStore(root);

        Assert.False(store.AppendCompaction(
            "poe2",
            ValidId,
            new ChatSessionCompactionRecord { Id = "cmp-1", Summary = "Summary" }));
        Assert.False(Directory.Exists(root));

        Assert.True(store.AppendTurn("poe2", ValidId, Turn("turn-1")));
        Assert.True(store.AppendCompaction(
            "poe2",
            ValidId,
            new ChatSessionCompactionRecord
            {
                Id = "cmp-explicit",
                Summary = "Goal: Reach maps",
                CreatedAt = Timestamp(BaseTime.AddMinutes(1)),
                TurnsCompacted = 4,
            }));
        Assert.True(store.AppendCompaction(
            "poe2",
            ValidId,
            new ChatSessionCompactionRecord
            {
                Id = "",
                Summary = "Auto id",
                CreatedAt = Timestamp(BaseTime.AddMinutes(2)),
                TurnsCompacted = 1,
            }));

        ChatSessionRecord? record = store.LoadSession("poe2", ValidId);
        Assert.NotNull(record);
        Assert.Equal(3, record!.Entries.Count);
        Assert.Equal(1, record.TurnCount);
        IReadOnlyList<ChatSessionCompactionRecord> compactions = record.Compactions;
        Assert.Equal(2, compactions.Count);
        Assert.Equal("cmp-explicit", compactions[0].Id);
        Assert.Equal("Goal: Reach maps", compactions[0].Summary);
        Assert.Equal(4, compactions[0].TurnsCompacted);
        Assert.StartsWith("cmp-", compactions[1].Id, StringComparison.Ordinal);
        Assert.Equal(14, compactions[1].Id.Length);
        Assert.Equal("Auto id", compactions[1].Summary);
        Assert.Equal(1, compactions[1].TurnsCompacted);

        string raw = File.ReadAllText(SessionPath(store, "poe2", ValidId), Encoding.UTF8);
        string[] lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        JsonObject compactionLine = Assert.IsType<JsonObject>(JsonNode.Parse(lines[2]));
        Assert.Equal("compaction", (string?)compactionLine["kind"]);
        Assert.Equal("cmp-explicit", (string?)compactionLine["id"]);
        Assert.Equal(4, (int?)compactionLine["turns_compacted"]);
    }

    [Fact]
    public void LoadSession_returns_turns_and_compactions_in_file_order()
    {
        using var temp = new TempDirectory();
        var store = new FileChatSessionStore(temp.Combine(".backseat-sessions"));
        Assert.True(store.AppendTurn("poe2", ValidId, Turn("turn-1")));
        Assert.True(store.AppendCompaction(
            "poe2",
            ValidId,
            new ChatSessionCompactionRecord { Id = "cmp-1", Summary = "First", TurnsCompacted = 1 }));
        Assert.True(store.AppendTurn("poe2", ValidId, Turn("turn-2")));
        Assert.True(store.AppendCompaction(
            "poe2",
            ValidId,
            new ChatSessionCompactionRecord { Id = "cmp-2", Summary = "Second", TurnsCompacted = 1 }));

        ChatSessionRecord record = Assert.IsType<ChatSessionRecord>(store.LoadSession("poe2", ValidId));
        Assert.Equal(4, record.Entries.Count);
        Assert.IsType<ChatSessionTurnEntry>(record.Entries[0]);
        Assert.Equal("turn-1", ((ChatSessionTurnEntry)record.Entries[0]).Turn.TurnId);
        Assert.Equal("cmp-1", ((ChatSessionCompactionEntry)record.Entries[1]).Compaction.Id);
        Assert.Equal("turn-2", ((ChatSessionTurnEntry)record.Entries[2]).Turn.TurnId);
        Assert.Equal("cmp-2", ((ChatSessionCompactionEntry)record.Entries[3]).Compaction.Id);
        Assert.Equal(["turn-1", "turn-2"], record.Turns.Select(t => t.TurnId).ToArray());
        Assert.Equal(["cmp-1", "cmp-2"], record.Compactions.Select(c => c.Id).ToArray());
    }

    [Fact]
    public void Corrupt_trailing_and_middle_lines_skip_with_warning_logs()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var logger = new ListLogger();
        var store = new FileChatSessionStore(root, logger: logger);
        string content = string.Join(
            "\n",
            [
                MetaJson(ValidId),
                TurnJson("turn-1"),
                "{\"kind\":\"turn\",\"turn_id\":\"broken\"",
                TurnJson("turn-2"),
                "42",
                "{\"kind\":\"future-kind\",\"value\":1}",
                "{\"kind\":\"turn\",\"turn_id\":\"truncated",
            ]) + "\n";
        WriteRawSession(root, "poe2", ValidId, content);

        ChatSessionRecord? record = store.LoadSession("poe2", ValidId);

        Assert.NotNull(record);
        Assert.Equal(2, record!.TurnCount);
        Assert.Equal(["turn-1", "turn-2"], record.Turns.Select(t => t.TurnId).ToArray());
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("line 3", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("line 5", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("line 7", StringComparison.Ordinal));
        Assert.Contains(
            logger.Entries,
            e => e.Level == LogLevel.Warning
                && e.Message.Contains("line 3", StringComparison.Ordinal)
                && e.Message.Contains(ValidId, StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("line 6", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Debug && e.Message.Contains("future-kind", StringComparison.Ordinal));

        Assert.Single(store.ListSessions("poe2"));
        ChatSessionRecord? latest = store.LoadLatestActiveSession("poe2");
        Assert.NotNull(latest);
        Assert.Equal(2, latest!.TurnCount);
    }

    [Fact]
    public void Corrupt_meta_and_mismatched_id_files_are_skipped()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var logger = new ListLogger();
        var store = new FileChatSessionStore(root, logger: logger);

        string validA = "20261218-094512-aaaaaaa1";
        string validB = "20261218-094512-aaaaaaa2";
        string validC = "20261218-094512-aaaaaaa3";
        string validD = "20261218-094512-aaaaaaa4";
        string validE = "20261218-094512-aaaaaaa5";
        string validF = "20261218-094512-aaaaaaa6";

        WriteRawSession(root, "poe2", validA, TurnJson("turn-1") + "\n");
        WriteRawSession(root, "poe2", validB, "{\"kind\":\"turn\",\"turn_id\":\"turn-1\"}\n");
        WriteRawSession(root, "poe2", validC, MetaJson(validC, version: 2) + "\n" + TurnJson("turn-1") + "\n");
        WriteRawSession(root, "poe2", validD, MetaJson(validE) + "\n" + TurnJson("turn-1") + "\n");
        WriteRawSession(root, "poe2", validE, "not-json\n" + TurnJson("turn-1") + "\n");
        WriteRawSession(root, "poe2", validF, MetaJson("") + "\n" + TurnJson("turn-1") + "\n");

        Assert.Empty(store.ListSessions("poe2"));
        Assert.Null(store.LoadLatestActiveSession("poe2"));
        foreach (string id in new[] { validA, validB, validC, validD, validE, validF })
        {
            Assert.Null(store.LoadSession("poe2", id));
        }

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);

        string metaOnly = "20261218-094512-aaaaaaa7";
        WriteRawSession(root, "poe2", metaOnly, MetaJson(metaOnly, closed: false, title: "Meta only") + "\n");
        ChatSessionRecord? record = store.LoadSession("poe2", metaOnly);
        Assert.NotNull(record);
        Assert.Equal(0, record!.TurnCount);
        Assert.Empty(store.ListSessions("poe2"));
        Assert.Null(store.LoadLatestActiveSession("poe2"));
    }

    [Fact]
    public void Missing_directories_return_empty_without_creating_anything()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var store = new FileChatSessionStore(root);

        Assert.Null(store.LoadLatestActiveSession("poe2"));
        Assert.Empty(store.ListSessions("poe2"));
        Assert.Null(store.LoadSession("poe2", ValidId));
        Assert.False(store.DeleteSession("poe2", ValidId));
        Assert.False(store.AppendCompaction(
            "poe2",
            ValidId,
            new ChatSessionCompactionRecord { Id = "cmp-1" }));
        Assert.True(store.CloseSession("poe2", ValidId));
        Assert.False(Directory.Exists(root));
        Assert.False(Directory.Exists(ChatSessionPath.ProfileDirectory(root, "poe2")));

        Directory.CreateDirectory(root);
        Assert.Empty(store.ListSessions("general"));
        Assert.Null(store.LoadLatestActiveSession("general"));
        Assert.False(store.DeleteSession("general", ValidId));
        Assert.False(Directory.Exists(ChatSessionPath.ProfileDirectory(root, "general")));
    }

    [Fact]
    public void CloseSession_rewrites_meta_marks_closed_and_drops_corrupt_lines()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var clock = new FixedClock();
        var logger = new ListLogger();
        var store = new FileChatSessionStore(root, clock, logger: logger);

        Assert.True(store.AppendTurn("poe2", ValidId, Turn("turn-1", createdAt: Timestamp(BaseTime.AddSeconds(1)))));
        Assert.True(store.AppendCompaction(
            "poe2",
            ValidId,
            new ChatSessionCompactionRecord
            {
                Id = "cmp-1",
                Summary = "Compacted",
                CreatedAt = Timestamp(BaseTime.AddSeconds(2)),
                TurnsCompacted = 1,
            }));
        string path = SessionPath(store, "poe2", ValidId);
        File.AppendAllText(path, "{\"kind\":\"turn\",\"turn_id\":\"broken\"\n", new UTF8Encoding(false));
        File.AppendAllText(path, TurnJson("turn-2", createdAt: Timestamp(BaseTime.AddSeconds(3))) + "\n", new UTF8Encoding(false));

        DateTimeOffset closeTime = BaseTime.AddHours(1);
        clock.UtcNow = closeTime;

        Assert.True(store.CloseSession("poe2", ValidId));

        ChatSessionRecord? record = store.LoadSession("poe2", ValidId);
        Assert.NotNull(record);
        Assert.True(record!.Meta.Closed);
        Assert.Equal(Timestamp(closeTime), record.Meta.UpdatedAt);
        Assert.Equal(2, record.TurnCount);
        Assert.Equal(["turn-1", "turn-2"], record.Turns.Select(t => t.TurnId).ToArray());
        Assert.Single(record.Compactions);

        string raw = File.ReadAllText(path, Encoding.UTF8);
        Assert.DoesNotContain("broken", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", raw, StringComparison.Ordinal);
        string[] lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        JsonObject meta = Assert.IsType<JsonObject>(JsonNode.Parse(lines[0]));
        Assert.True((bool?)meta["closed"]);
        Assert.Equal(Timestamp(closeTime), (string?)meta["updated_at"]);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("line 4", StringComparison.Ordinal));

        clock.UtcNow = closeTime.AddHours(1);
        Assert.True(store.CloseSession("poe2", ValidId));
        Assert.Equal(raw, File.ReadAllText(path, Encoding.UTF8));
    }

    [Fact]
    public void CloseSession_rejects_corrupt_meta_and_invalid_ids_without_rewriting()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var logger = new ListLogger();
        var store = new FileChatSessionStore(root, logger: logger);
        string path = SessionPath(store, "poe2", ValidId);
        WriteRawSession(root, "poe2", ValidId, "not-json\n");

        Assert.False(store.CloseSession("poe2", ValidId));
        Assert.Equal("not-json\n", File.ReadAllText(path, Encoding.UTF8));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.False(store.CloseSession("poe2", "../bad"));
        Assert.False(store.CloseSession("", ValidId));
    }

    [Fact]
    public void LoadLatestActiveSession_picks_newest_unclosed_with_turns_and_breaks_ties()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var clock = new FixedClock();
        var store = new FileChatSessionStore(root, clock);
        string idA = "20261218-094512-aaaaaaaa";
        string idB = "20261218-094512-bbbbbbbb";
        string idC = "20261218-094512-cccccccc";
        string idD = "20261218-094512-dddddddd";
        string idE = "20261218-094512-eeeeeeee";
        string tieTime = Timestamp(BaseTime);

        Assert.True(store.AppendTurn("poe2", idA, Turn("turn-a", createdAt: tieTime)));
        Assert.True(store.AppendTurn("poe2", idB, Turn("turn-b", createdAt: tieTime)));
        ChatSessionRecord? latest = store.LoadLatestActiveSession("poe2");
        Assert.NotNull(latest);
        Assert.Equal(idB, latest!.Meta.Id);

        string newer = Timestamp(BaseTime.AddMinutes(5));
        Assert.True(store.AppendTurn("poe2", idC, Turn("turn-c", createdAt: newer)));
        Assert.Equal(idC, store.LoadLatestActiveSession("poe2")!.Meta.Id);

        clock.UtcNow = BaseTime.AddMinutes(10);
        Assert.True(store.CloseSession("poe2", idC));
        Assert.Equal(idB, store.LoadLatestActiveSession("poe2")!.Meta.Id);

        WriteRawSession(
            root,
            "poe2",
            idD,
            MetaJson(idD, createdAt: Timestamp(BaseTime.AddMinutes(20)), updatedAt: Timestamp(BaseTime.AddMinutes(20))) + "\n");
        Assert.Equal(idB, store.LoadLatestActiveSession("poe2")!.Meta.Id);

        WriteRawSession(root, "poe2", idE, "corrupt\n");
        Assert.Equal(idB, store.LoadLatestActiveSession("poe2")!.Meta.Id);

        clock.UtcNow = BaseTime.AddMinutes(30);
        Assert.True(store.CloseSession("poe2", idB));
        Assert.Equal(idA, store.LoadLatestActiveSession("poe2")!.Meta.Id);

        clock.UtcNow = BaseTime.AddMinutes(31);
        Assert.True(store.CloseSession("poe2", idA));
        Assert.Null(store.LoadLatestActiveSession("poe2"));
    }

    [Fact]
    public void ListSessions_sorts_limits_and_marks_latest_open_session_active()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var clock = new FixedClock();
        var store = new FileChatSessionStore(root, clock);
        string id1 = "20261218-094512-11111111";
        string id2 = "20261218-094512-22222222";
        string id3 = "20261218-094512-33333333";
        Assert.True(store.AppendTurn("poe2", id1, Turn("t1", "First question", createdAt: Timestamp(BaseTime.AddMinutes(1)))));
        Assert.True(store.AppendTurn("poe2", id2, Turn("t2", "Second question", createdAt: Timestamp(BaseTime.AddMinutes(2)))));
        Assert.True(store.AppendTurn("poe2", id3, Turn("t3", "Third question", createdAt: Timestamp(BaseTime.AddMinutes(3)))));

        IReadOnlyList<ChatSessionSummary> all = store.ListSessions("poe2");
        Assert.Equal([id3, id2, id1], all.Select(s => s.Id).ToArray());
        Assert.Equal([true, false, false], all.Select(s => s.IsActive).ToArray());
        Assert.Equal("Third question", all[0].Title);
        Assert.Equal("poe2", all[0].Profile);
        Assert.Equal("gemini-4-neon-low", all[0].Model);

        Assert.Equal([id3, id2], store.ListSessions("poe2", limit: 2).Select(s => s.Id).ToArray());
        Assert.Equal(3, store.ListSessions("poe2", limit: 999).Count);
        Assert.Empty(store.ListSessions("poe2", limit: 0));
        Assert.Empty(store.ListSessions("poe2", limit: -5));
        Assert.Empty(store.ListSessions("  "));

        clock.UtcNow = BaseTime.AddMinutes(10);
        Assert.True(store.CloseSession("poe2", id3));
        IReadOnlyList<ChatSessionSummary> afterClose = store.ListSessions("poe2");
        Assert.Equal([id3, id2, id1], afterClose.Select(s => s.Id).ToArray());
        Assert.Equal([false, true, false], afterClose.Select(s => s.IsActive).ToArray());
    }

    [Fact]
    public void ListSessions_search_matches_title_question_and_answer_with_snippets()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var store = new FileChatSessionStore(root);
        string idQuestion = "20261218-094512-11111111";
        string idAnswer = "20261218-094512-22222222";
        string idTitle = "20261218-094512-33333333";
        string idOther = "20261218-094512-44444444";
        string longAnswer = new string('a', 100) + " needle " + new string('b', 200);

        Assert.True(store.AppendTurn(
            "poe2",
            idQuestion,
            Turn("t1", "What is the Secret Cave?", "It is north.", createdAt: Timestamp(BaseTime.AddMinutes(1)))));
        Assert.True(store.AppendTurn(
            "poe2",
            idAnswer,
            Turn(
                "t2",
                "Where now?",
                "Look near the   Secret Cave\n\nby the river.",
                createdAt: Timestamp(BaseTime.AddMinutes(2)))));
        Assert.True(store.AppendTurn(
            "poe2",
            idTitle,
            Turn("t3", "Where is the camp?", "Follow the road.", createdAt: Timestamp(BaseTime.AddMinutes(3)))));
        WriteRawSession(
            root,
            "poe2",
            idTitle,
            MetaJson(idTitle, title: "Dragon Guide", createdAt: Timestamp(BaseTime.AddMinutes(3)), updatedAt: Timestamp(BaseTime.AddMinutes(3)))
                + "\n"
                + TurnJson("t3", "Where is the camp?", "Follow the road.", Timestamp(BaseTime.AddMinutes(3)))
                + "\n");
        Assert.True(store.AppendTurn(
            "poe2",
            idOther,
            Turn("t4", "Unrelated", longAnswer, createdAt: Timestamp(BaseTime.AddMinutes(4)))));

        IReadOnlyList<ChatSessionSummary> matches = store.ListSessions("poe2", "secret cave");
        Assert.Equal([idAnswer, idQuestion], matches.Select(s => s.Id).ToArray());
        Assert.All(matches, m => Assert.False(string.IsNullOrEmpty(m.MatchedSnippet)));
        string answerSnippet = matches[0].MatchedSnippet!;
        string questionSnippet = matches[1].MatchedSnippet!;
        Assert.Contains("Secret Cave", questionSnippet, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Secret Cave", answerSnippet, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("by the river", answerSnippet, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(matches, m => m.Id == idOther);

        IReadOnlyList<ChatSessionSummary> titleMatches = store.ListSessions("poe2", "DRAGON");
        ChatSessionSummary titleSummary = Assert.Single(titleMatches);
        Assert.Equal(idTitle, titleSummary.Id);
        Assert.Equal("Dragon Guide", titleSummary.MatchedSnippet);
        Assert.NotNull(titleSummary.MatchedSnippet);

        IReadOnlyList<ChatSessionSummary> answerMatches = store.ListSessions("poe2", "needle");
        ChatSessionSummary answerSummary = Assert.Single(answerMatches);
        Assert.Equal(idOther, answerSummary.Id);
        string? snippet = answerSummary.MatchedSnippet;
        Assert.NotNull(snippet);
        Assert.StartsWith("...", snippet, StringComparison.Ordinal);
        Assert.EndsWith("...", snippet, StringComparison.Ordinal);
        Assert.Contains("needle", snippet, StringComparison.Ordinal);
        Assert.True(snippet!.Length <= 126);

        IReadOnlyList<ChatSessionSummary> all = store.ListSessions("poe2", "   ");
        Assert.Equal(4, all.Count);
        Assert.All(all, s => Assert.Null(s.MatchedSnippet));

        Assert.Empty(store.ListSessions("poe2", "nothing-matches-this"));
    }

    [Fact]
    public void Retention_prunes_oldest_closed_by_effective_updated_and_protects_unclosed()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var store = new FileChatSessionStore(root);
        var closedIds = new List<string>();
        for (int i = 0; i < 50; i++)
        {
            DateTimeOffset created = BaseTime.AddMinutes(i);
            DateTimeOffset updated = i == 0 ? BaseTime.AddMinutes(200) : created;
            string id = created.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                + "-"
                + i.ToString("x8", CultureInfo.InvariantCulture);
            closedIds.Add(id);
            string meta = MetaJson(
                id,
                createdAt: Timestamp(created),
                updatedAt: Timestamp(updated),
                closed: true);
            string turn = TurnJson("turn-" + i, createdAt: Timestamp(created));
            WriteRawSession(root, "poe2", id, meta + "\n" + turn + "\n");
        }

        string oldUnclosedId = "20261217-000000-deadbeef";
        WriteRawSession(
            root,
            "poe2",
            oldUnclosedId,
            MetaJson(
                oldUnclosedId,
                createdAt: Timestamp(BaseTime.AddDays(-1)),
                updatedAt: Timestamp(BaseTime.AddDays(-1)),
                closed: false) + "\n"
                + TurnJson("turn-old", createdAt: Timestamp(BaseTime.AddDays(-1))) + "\n");
        string newId = "20261218-235959-ffffffff";

        Assert.True(store.AppendTurn(
            "poe2",
            newId,
            Turn("turn-new", createdAt: Timestamp(BaseTime.AddHours(3)))));

        Assert.False(File.Exists(SessionPath(store, "poe2", closedIds[1])));
        Assert.False(File.Exists(SessionPath(store, "poe2", closedIds[2])));
        Assert.True(File.Exists(SessionPath(store, "poe2", closedIds[0])));
        Assert.True(File.Exists(SessionPath(store, "poe2", closedIds[49])));
        Assert.True(File.Exists(SessionPath(store, "poe2", oldUnclosedId)));
        Assert.True(File.Exists(SessionPath(store, "poe2", newId)));
        Assert.Equal(50, store.ListSessions("poe2", limit: 100).Count);
        Assert.Equal(newId, store.LoadLatestActiveSession("poe2")!.Meta.Id);
    }

    [Fact]
    public async Task Concurrent_appends_serialize_under_store_lock()
    {
        using var temp = new TempDirectory();
        var store = new FileChatSessionStore(temp.Combine(".backseat-sessions"));
        Task<bool>[] tasks = Enumerable.Range(0, 8)
            .Select(index => Task.Run(() => store.AppendTurn(
                "poe2",
                ValidId,
                Turn($"turn-{index}", $"Question {index}", $"Answer {index}"))))
            .ToArray();

        bool[] results = await Task.WhenAll(tasks);

        Assert.All(results, Assert.True);
        ChatSessionRecord? record = store.LoadSession("poe2", ValidId);
        Assert.NotNull(record);
        Assert.Equal(8, record!.TurnCount);
        Assert.Equal(8, record.Turns.Select(t => t.TurnId).Distinct(StringComparer.Ordinal).Count());
        string raw = File.ReadAllText(SessionPath(store, "poe2", ValidId), Encoding.UTF8);
        string[] lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(9, lines.Length);
        foreach (string line in lines)
        {
            Assert.NotNull(JsonNode.Parse(line));
        }
    }

    [Fact]
    public void ExportSessionMarkdown_delegates_and_rejects_null()
    {
        using var temp = new TempDirectory();
        var store = new FileChatSessionStore(temp.Combine(".backseat-sessions"));
        Assert.True(store.AppendTurn("poe2", ValidId, Turn("turn-1", "Question", "Answer")));
        ChatSessionRecord record = Assert.IsType<ChatSessionRecord>(store.LoadSession("poe2", ValidId));

        string markdown = store.ExportSessionMarkdown(record);

        Assert.Equal(ChatSessionMarkdownExporter.Export(record), markdown);
        Assert.Contains("# Question", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain('\u2014', markdown);
        Assert.Throws<ArgumentNullException>(() => store.ExportSessionMarkdown(null!));
    }

    [Fact]
    public void AppendTurn_returns_false_and_logs_warning_when_atomic_write_fails()
    {
        using var temp = new TempDirectory();
        var logger = new ListLogger();
        var fileStore = new ThrowingFileStore
        {
            CreateError = (_, _) => new IOException("disk full"),
        };
        var store = new FileChatSessionStore(
            temp.Combine(".backseat-sessions"),
            logger: logger,
            fileStore: fileStore);

        Assert.False(store.AppendTurn("poe2", ValidId, Turn("turn-1")));

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Failed to append", StringComparison.Ordinal));
        Assert.Null(store.LoadSession("poe2", ValidId));
    }

    [Fact]
    public void AppendTurn_roundtrips_reserved_windows_device_profile_keys()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var store = new FileChatSessionStore(root);
        string id1 = "20261218-094512-aaaaaaa1";
        string id2 = "20261218-094512-aaaaaaa2";

        Assert.True(store.AppendTurn("nul", id1, Turn("turn-1", "Question one", "Answer one")));
        Assert.True(store.AppendTurn("NUL.", id2, Turn("turn-2", "Question two", "Answer two")));

        ChatSessionRecord recordOne = Assert.IsType<ChatSessionRecord>(store.LoadSession("nul", id1));
        Assert.Equal(1, recordOne.TurnCount);
        Assert.Equal("Question one", Assert.Single(recordOne.Turns).Question);
        ChatSessionRecord recordTwo = Assert.IsType<ChatSessionRecord>(store.LoadSession("NUL.", id2));
        Assert.Equal(1, recordTwo.TurnCount);
        Assert.Equal("Question two", Assert.Single(recordTwo.Turns).Question);
        Assert.Equal(2, store.ListSessions("nul").Count);
        Assert.Equal("nul-profile", Path.GetFileName(Path.GetDirectoryName(SessionPath(store, "nul", id1))));
    }

    [Fact]
    public void AppendTurn_reads_only_meta_line_and_does_not_repeat_corrupt_line_warnings()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var logger = new ListLogger();
        var store = new FileChatSessionStore(root, logger: logger);
        string path = SessionPath(store, "poe2", ValidId);
        string raw = MetaJson(ValidId) + "\n"
            + TurnJson("turn-1") + "\n"
            + "corrupt-middle-line\n"
            + TurnJson("turn-2") + "\n";
        WriteRawSession(root, "poe2", ValidId, raw);
        logger.Entries.Clear();

        Assert.True(store.AppendTurn("poe2", ValidId, Turn("turn-3")));
        Assert.True(store.AppendTurn("poe2", ValidId, Turn("turn-4")));

        Assert.DoesNotContain(
            logger.Entries,
            entry => entry.Message.Contains("corrupt", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(logger.Entries, entry => entry.Level >= LogLevel.Warning);

        logger.Entries.Clear();
        ChatSessionRecord record = Assert.IsType<ChatSessionRecord>(store.LoadSession("poe2", ValidId));
        Assert.Equal(4, record.TurnCount);
        Assert.Equal(
            ["turn-1", "turn-2", "turn-3", "turn-4"],
            record.Turns.Select(turn => turn.TurnId));
    }

    [Fact]
    public void AppendTurn_refuses_existing_file_with_mismatched_meta_id()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var logger = new ListLogger();
        var store = new FileChatSessionStore(root, logger: logger);
        string path = SessionPath(store, "poe2", ValidId);
        string raw = MetaJson("20261218-094512-ffffffff") + "\n" + TurnJson("turn-1") + "\n";
        WriteRawSession(root, "poe2", ValidId, raw);

        Assert.False(store.AppendTurn("poe2", ValidId, Turn("turn-2")));
        Assert.Equal(raw, File.ReadAllText(path, Encoding.UTF8));
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public void AppendTurn_refuses_existing_file_with_corrupt_meta()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine(".backseat-sessions");
        var logger = new ListLogger();
        var store = new FileChatSessionStore(root, logger: logger);
        string path = SessionPath(store, "poe2", ValidId);
        WriteRawSession(root, "poe2", ValidId, "not-json\n");

        Assert.False(store.AppendTurn("poe2", ValidId, Turn("turn-1")));
        Assert.Equal("not-json\n", File.ReadAllText(path, Encoding.UTF8));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public void ChatSessionPath_sanitizes_titles_ids_and_timestamps()
    {
        Assert.Equal("New chat", ChatSessionPath.BuildTitle(null));
        Assert.Equal("New chat", ChatSessionPath.BuildTitle("   \n\t "));
        Assert.Equal("Hello world", ChatSessionPath.BuildTitle("  Hello \n\n world \t "));

        string longQuestion = new string('x', 100);
        string title = ChatSessionPath.BuildTitle(longQuestion);
        Assert.Equal(new string('x', 80) + "...", title);
        Assert.Equal(83, title.Length);

        DateTimeOffset now = new(2026, 12, 18, 9, 45, 12, TimeSpan.FromHours(2));
        string id = ChatSessionPath.NewSessionId(now);
        Assert.StartsWith("20261218-074512-", id, StringComparison.Ordinal);
        Assert.True(ChatSessionPath.IsValidSessionId(id));
        Assert.Equal(24, id.Length);

        string formatted = ChatSessionPath.FormatTimestamp(now);
        Assert.Equal("2026-12-18T07:45:12.0000000+00:00", formatted);
        DateTimeOffset? parsed = ChatSessionPath.ParseTimestamp(formatted);
        Assert.NotNull(parsed);
        Assert.Equal(now.ToUniversalTime(), parsed!.Value);
        Assert.Null(ChatSessionPath.ParseTimestamp("not-a-timestamp"));
        Assert.Null(ChatSessionPath.ParseTimestamp(null));
        Assert.Null(ChatSessionPath.ParseTimestamp(""));

        Assert.Throws<ArgumentException>(() => new FileChatSessionStore(" "));
        Assert.Throws<ArgumentException>(() => new FileChatSessionStore(""));
    }
}
