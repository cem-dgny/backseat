using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class HistoryTests
{
    private static Dictionary<string, string> Paths(TempDirectory temp)
    {
        string profiles = temp.CreateDirectory("profiles");
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["character"] = Path.Combine(profiles, "poe2_character.json"),
            ["gear"] = Path.Combine(profiles, "poe2_gear.md"),
            ["handoff"] = Path.Combine(profiles, "poe2_handoff.md"),
        };
    }

    private static HistoryStore Store(
        Dictionary<string, string> paths,
        int limit = 50,
        Action<string, string>? atomicWrite = null)
    {
        var store = new HistoryStore(
            Path.Combine(Path.GetDirectoryName(paths["character"])!, ".backseat-history"),
            "poe2",
            paths,
            historyLimit: limit,
            atomicWrite: atomicWrite);
        store.Initialize();
        return store;
    }

    private static HistoryEntry Commit(
        HistoryStore store,
        IReadOnlyDictionary<string, string?> updates,
        string origin = "agent",
        string summary = "Updated memory",
        IReadOnlyList<string>? kinds = null)
    {
        return store.Commit(
            updates,
            new HistoryCommitMeta
            {
                Origin = origin,
                Kinds = kinds ?? ["character"],
                Summary = summary,
                Reason = "test",
                Ops =
                [
                    new JsonObject
                    {
                        ["op"] = "notes.add",
                        ["text"] = "x",
                    },
                ],
            });
    }

    [Fact]
    public void Baseline_captured_from_existing_live_files()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        File.WriteAllText(paths["character"], "{\"existing\": true}\n");
        File.WriteAllText(paths["gear"], "# Equipped PoE2 Gear Snapshot\n");
        HistoryStore store = Store(paths);

        IReadOnlyList<HistoryEntry> entries = store.Entries();
        Assert.Equal([0], entries.Select(entry => entry.Rev).ToArray());
        Assert.Equal("baseline", entries[0].Origin);
        Assert.Equal(["poe2_character.json", "poe2_gear.md"], entries[0].Files);
        string baseline = store.RevDir(0);
        Assert.Equal("{\"existing\": true}\n", File.ReadAllText(Path.Combine(baseline, "poe2_character.json")));
        Assert.True(File.Exists(Path.Combine(baseline, "poe2_gear.md")));
        Assert.False(File.Exists(Path.Combine(baseline, "poe2_handoff.md")));
        Assert.Equal(1, store.NextRev());
    }

    [Fact]
    public void Commit_replaces_live_files_and_writes_post_images()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        HistoryStore store = Store(paths);
        HistoryEntry line = Commit(
            store,
            new Dictionary<string, string?>
            {
                ["character"] = "{\"rev\": 1}\n",
                ["gear"] = "# gear\n",
            },
            summary: "Updated Weapon -> Blight Spire",
            kinds: ["gear"]);

        Assert.Equal(1, line.Rev);
        Assert.Equal(["poe2_character.json", "poe2_gear.md"], line.Files);
        Assert.Equal("{\"rev\": 1}\n", File.ReadAllText(paths["character"]));
        Assert.Equal("# gear\n", File.ReadAllText(paths["gear"]));
        string revDir = store.RevDir(1);
        Assert.Equal("{\"rev\": 1}\n", File.ReadAllText(Path.Combine(revDir, "poe2_character.json")));
        Assert.Equal("# gear\n", File.ReadAllText(Path.Combine(revDir, "poe2_gear.md")));
        HistoryEntry stored = store.Entries()[^1];
        Assert.Equal("agent", stored.Origin);
        Assert.Equal("Updated Weapon -> Blight Spire", stored.Summary);
        Assert.Equal(["gear"], stored.Kinds);
        Assert.Single(stored.Ops);
        Assert.Equal("notes.add", stored.Ops[0]["op"]!.GetValue<string>());
        Assert.Equal("x", stored.Ops[0]["text"]!.GetValue<string>());
    }

    [Fact]
    public void Rollback_on_second_file_replace_failure()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        File.WriteAllText(paths["character"], "{\"old\": \"character\"}\n");
        File.WriteAllText(paths["gear"], "# old gear\n");
        string fullGear = Path.GetFullPath(paths["gear"]);

        static void RealWrite(string path, string text) => MemoryAtomicFile.WriteText(path, text);

        void Flaky(string path, string text)
        {
            if (string.Equals(Path.GetFullPath(path), fullGear, StringComparison.Ordinal))
            {
                throw new IOException("gear locked");
            }

            RealWrite(path, text);
        }

        HistoryStore store = Store(paths, atomicWrite: Flaky);
        MemoryOpError error = Assert.Throws<MemoryOpError>(() =>
            Commit(
                store,
                new Dictionary<string, string?>
                {
                    ["character"] = "{\"new\": 1}\n",
                    ["gear"] = "# new gear\n",
                },
                summary: "Break second file"));

        Assert.Equal(MemoryErrorCodes.IoError, error.Code);
        Assert.Equal(ExitCodes.Io, error.ExitCode);
        Assert.Equal("{\"old\": \"character\"}\n", File.ReadAllText(paths["character"]));
        Assert.Equal("# old gear\n", File.ReadAllText(paths["gear"]));
        Assert.False(Directory.Exists(store.RevDir(1)));
        Assert.Equal([0], store.Entries().Select(entry => entry.Rev).ToArray());
    }

    [Fact]
    public void Crash_recovery_appends_recovered_entry_for_orphan_rev()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        HistoryStore store = Store(paths);
        string orphanDir = store.RevDir(5);
        Directory.CreateDirectory(orphanDir);
        File.WriteAllText(Path.Combine(orphanDir, "poe2_character.json"), "{\"recovered\": true}\n");

        var reloaded = new HistoryStore(
            Path.Combine(Path.GetDirectoryName(paths["character"])!, ".backseat-history"),
            "poe2",
            paths,
            historyLimit: 50);
        IReadOnlyList<HistoryEntry> recovered = reloaded.Initialize();
        Assert.Single(recovered);
        Assert.Equal(5, recovered[0].Rev);
        Assert.Equal("recovered", recovered[0].Origin);
        Assert.Equal(["poe2_character.json"], recovered[0].Files);
        Assert.Contains(
            reloaded.Entries(),
            entry => entry.Rev == 5 && entry.Origin == "recovered");
        Assert.Empty(reloaded.Initialize());
        Assert.Equal(1, reloaded.Entries().Count(entry => entry.Rev == 5));
    }

    [Fact]
    public void Undo_restores_previous_image_and_marks_original_undone()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        HistoryStore store = Store(paths);
        Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 1}\n" });
        Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 2}\n" });

        HistoryUndoResult undo = store.Undo();
        Assert.Equal(3, undo.Line.Rev);
        Assert.Equal("undo", undo.Line.Origin);
        Assert.Equal(2, undo.Line.Undoes);
        Assert.Equal("{\"rev\": 1}\n", undo.Updates["character"]);
        Assert.Equal("{\"rev\": 1}\n", File.ReadAllText(paths["character"]));
        Assert.True(store.IsUndone(2));
        Assert.False(store.IsUndone(1));

        using var temp2 = new TempDirectory();
        Dictionary<string, string> paths2 = Paths(temp2);
        HistoryStore store2 = Store(paths2);
        Commit(store2, new Dictionary<string, string?> { ["gear"] = "# gear\n" });
        Assert.True(File.Exists(paths2["gear"]));
        HistoryUndoResult undo2 = store2.Undo();
        Assert.Equal(1, undo2.Line.Undoes);
        Assert.False(File.Exists(paths2["gear"]));
    }

    [Fact]
    public void Undo_conflict_when_newer_revision_touched_same_file()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        HistoryStore store = Store(paths);
        Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 1}\n" });
        Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 2}\n" });

        MemoryOpError error = Assert.Throws<MemoryOpError>(() => store.Undo(1));
        Assert.Equal(MemoryErrorCodes.HistoryConflict, error.Code);
        Assert.Contains("newer", error.Message, StringComparison.OrdinalIgnoreCase);

        HistoryUndoResult line = store.Undo(2);
        Assert.Equal("undo", line.Line.Origin);
        Assert.Equal("{\"rev\": 1}\n", File.ReadAllText(paths["character"]));
        Assert.True(store.IsUndone(2));
    }

    [Fact]
    public void Undo_returns_history_pruned_when_earlier_image_missing()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        HistoryStore store = Store(paths, limit: 1);
        Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 1}\n" });
        Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 2}\n" });
        Assert.True(Directory.Exists(store.RevDir(1)));

        Directory.Delete(store.RevDir(1), recursive: true);
        MemoryOpError error = Assert.Throws<MemoryOpError>(() => store.Undo(2));
        Assert.Equal(MemoryErrorCodes.HistoryPruned, error.Code);
    }

    [Fact]
    public void Retention_keeps_predecessor_image_needed_to_undo_newest_file_change()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        HistoryStore store = Store(paths, limit: 2);
        Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 1}\n" });
        Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 2}\n" });
        for (int rev = 3; rev <= 7; rev++)
        {
            Commit(
                store,
                new Dictionary<string, string?> { ["gear"] = $"# gear {rev}\n" },
                kinds: ["gear"],
                summary: $"Updated gear {rev}");
        }

        Assert.True(Directory.Exists(store.RevDir(1)));
        HistoryUndoResult undo = store.Undo(2);
        Assert.Equal("{\"rev\": 1}\n", undo.Updates["character"]);
        Assert.Equal("{\"rev\": 1}\n", File.ReadAllText(paths["character"]));
    }

    [Fact]
    public void Undo_itself_is_undoable()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        HistoryStore store = Store(paths);
        Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 1}\n" });
        Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 2}\n" });
        HistoryUndoResult undoLine = store.Undo(2);
        Assert.Equal("{\"rev\": 1}\n", File.ReadAllText(paths["character"]));

        HistoryUndoResult secondUndo = store.Undo(undoLine.Line.Rev);
        Assert.Equal(3, secondUndo.Line.Undoes);
        Assert.Equal("{\"rev\": 2}\n", secondUndo.Updates["character"]);
        Assert.Equal("{\"rev\": 2}\n", File.ReadAllText(paths["character"]));
    }

    [Fact]
    public void Retention_keeps_last_n_revs_and_newest_image_of_each_file()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        HistoryStore store = Store(paths, limit: 2);
        Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 1}\n" });
        Commit(store, new Dictionary<string, string?> { ["gear"] = "# gear 2\n" });
        Commit(store, new Dictionary<string, string?> { ["handoff"] = "# handoff 3\n" });
        Assert.True(Directory.Exists(store.RevDir(1)));
        Assert.True(Directory.Exists(store.RevDir(2)));
        Assert.True(Directory.Exists(store.RevDir(3)));

        string orphan = store.RevDir(99);
        Directory.CreateDirectory(orphan);
        Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 4}\n" });
        Assert.True(Directory.Exists(store.RevDir(1)));
        Assert.True(Directory.Exists(store.RevDir(2)));
        Assert.True(Directory.Exists(store.RevDir(3)));
        Assert.True(Directory.Exists(store.RevDir(4)));
        Assert.False(Directory.Exists(orphan));
        Assert.Equal(5, store.Entries().Count);
        Assert.Equal(5, store.NextRev());
    }

    [Fact]
    public void Ops_jsonl_trimmed_to_500_lines()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        HistoryStore store = Store(paths);
        var lines = new List<string>();
        for (int index = 1; index <= 505; index++)
        {
            lines.Add(
                $"{{\"rev\":{index},\"origin\":\"agent\",\"files\":[],\"kinds\":[],\"summary\":\"s\",\"ops\":[],\"undoes\":null}}");
        }

        File.WriteAllText(store.OpsPath, string.Join("\n", lines) + "\n");
        HistoryEntry line = Commit(store, new Dictionary<string, string?> { ["character"] = "{\"rev\": 506}\n" });
        Assert.Equal(506, line.Rev);
        IReadOnlyList<HistoryEntry> entries = store.Entries();
        Assert.Equal(500, entries.Count);
        Assert.Equal(7, entries[0].Rev);
        Assert.Equal(506, entries[^1].Rev);
    }

    private sealed class PromptSectionAdapter : IHistorySectionAdapter
    {
        private readonly string _promptPath;

        public PromptSectionAdapter(string promptPath)
        {
            _promptPath = promptPath;
        }

        public string SnapshotFileName => "player-profile.md";

        public string? ReadSection()
        {
            if (!File.Exists(_promptPath))
            {
                return null;
            }

            IReadOnlyList<string> bullets = PlayerProfileSection.ExtractBullets(
                File.ReadAllText(_promptPath));
            if (bullets.Count == 0)
            {
                return null;
            }

            return string.Join("\n", bullets.Select(bullet => "- " + bullet)) + "\n";
        }

        public void WriteSection(string? text)
        {
            string fileText = File.Exists(_promptPath)
                ? File.ReadAllText(_promptPath)
                : "";
            IReadOnlyList<string> bullets = string.IsNullOrWhiteSpace(text)
                ? []
                : PlayerProfileSection.ValidateBullets(
                    text.Replace("\r\n", "\n", StringComparison.Ordinal)
                        .Split('\n')
                        .Where(line => line.Trim().Length > 0)
                        .ToArray());
            File.WriteAllText(_promptPath, PlayerProfileSection.Replace(fileText, bullets));
        }
    }

    private static (HistoryStore Store, string PromptPath) StoreWithProfile(
        TempDirectory temp,
        Dictionary<string, string> paths,
        string? promptText = null)
    {
        string promptPath = Path.Combine(Path.GetDirectoryName(paths["character"])!, "poe2.md");
        if (promptText is not null)
        {
            File.WriteAllText(promptPath, promptText);
        }

        var adapter = new PromptSectionAdapter(promptPath);
        var store = new HistoryStore(
            Path.Combine(Path.GetDirectoryName(paths["character"])!, ".backseat-history"),
            "poe2",
            paths,
            historyLimit: 50,
            sectionAdapters: new Dictionary<string, IHistorySectionAdapter>(StringComparer.Ordinal)
            {
                ["player_profile"] = adapter,
            });
        store.Initialize();
        return (store, promptPath);
    }

    [Fact]
    public void Baseline_captures_absent_or_present_player_profile_section()
    {
        using (var temp = new TempDirectory())
        {
            Dictionary<string, string> paths = Paths(temp);
            string prompt =
                "# Profile\n\n## Player Profile\n"
                + PlayerProfileSection.StartMarker + "\n"
                + "- Existing bullet\n"
                + PlayerProfileSection.EndMarker + "\n";
            (HistoryStore store, _) = StoreWithProfile(temp, paths, prompt);

            HistoryEntry baseline = store.Entries()[0];
            Assert.Equal(0, baseline.Rev);
            Assert.Contains("player-profile.md", baseline.Files);
            Assert.Equal(
                "- Existing bullet\n",
                File.ReadAllText(Path.Combine(store.RevDir(0), "player-profile.md")));
        }

        using (var temp = new TempDirectory())
        {
            Dictionary<string, string> paths = Paths(temp);
            (HistoryStore store, _) = StoreWithProfile(temp, paths, "# Profile\n");
            Assert.DoesNotContain("player-profile.md", store.Entries()[0].Files);
        }
    }

    [Fact]
    public void Section_scoped_commit_and_undo_preserve_manual_build_guide_edits()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        string initialPrompt =
            "# Profile\n\n## Player Profile\n"
            + PlayerProfileSection.StartMarker + "\n"
            + "- Original bullet\n"
            + PlayerProfileSection.EndMarker + "\n";
        (HistoryStore store, string promptPath) = StoreWithProfile(temp, paths, initialPrompt);

        HistoryEntry save = store.Commit(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["player_profile"] = "- Saved bullet\n- Second bullet\n",
            },
            new HistoryCommitMeta
            {
                Origin = "agent",
                Kinds = ["player_profile"],
                Summary = "Saved player profile",
            });
        Assert.Equal(1, save.Rev);
        Assert.Equal(["player-profile.md"], save.Files);
        Assert.Equal(
            "- Saved bullet\n- Second bullet\n",
            File.ReadAllText(Path.Combine(store.RevDir(1), "player-profile.md")));
        string afterSave = File.ReadAllText(promptPath);
        Assert.Contains("- Saved bullet", afterSave, StringComparison.Ordinal);
        Assert.Contains("- Second bullet", afterSave, StringComparison.Ordinal);

        string manualEdit = afterSave + "\n## Act 1\n- Player added this build note.\n";
        File.WriteAllText(promptPath, manualEdit);

        HistoryUndoResult undo = store.Undo();
        Assert.Equal("undo", undo.Line.Origin);
        Assert.Equal(1, undo.Line.Undoes);
        Assert.True(undo.Updates.ContainsKey("player_profile"));
        Assert.Equal("- Original bullet\n", undo.Updates["player_profile"]);

        string afterUndo = File.ReadAllText(promptPath);
        Assert.Contains("- Original bullet", afterUndo, StringComparison.Ordinal);
        Assert.DoesNotContain("- Saved bullet", afterUndo, StringComparison.Ordinal);
        Assert.Contains(
            "## Act 1\n- Player added this build note.\n",
            afterUndo,
            StringComparison.Ordinal);
        Assert.Contains("# Profile\n\n## Player Profile\n", afterUndo, StringComparison.Ordinal);
    }

    [Fact]
    public void Undo_past_first_player_profile_save_clears_section_only()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        (HistoryStore store, string promptPath) = StoreWithProfile(
            temp,
            paths,
            "# Profile\n\n## Build\n- Stay\n");

        store.Commit(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["player_profile"] = "- First bullet\n",
            },
            new HistoryCommitMeta
            {
                Origin = "ui",
                Kinds = ["player_profile"],
                Summary = "Saved player profile",
            });
        string manualEdit = File.ReadAllText(promptPath)
            .Replace("# Profile\n", "# Profile\n\n## Manual Build Note\n- Kept.\n", StringComparison.Ordinal);
        File.WriteAllText(promptPath, manualEdit);

        HistoryUndoResult undo = store.Undo();
        Assert.Null(undo.Updates["player_profile"]);
        string result = File.ReadAllText(promptPath);
        Assert.DoesNotContain("## Player Profile", result, StringComparison.Ordinal);
        Assert.DoesNotContain("First bullet", result, StringComparison.Ordinal);
        Assert.Contains("## Build\n- Stay\n", result, StringComparison.Ordinal);
        Assert.Contains("## Manual Build Note\n- Kept.\n", result, StringComparison.Ordinal);
    }

    private sealed class MemorySectionAdapter : IHistorySectionAdapter
    {
        private readonly string _path;

        public MemorySectionAdapter(string path)
        {
            _path = path;
        }

        public string SnapshotFileName => "memory.md";

        public string? ReadSection()
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            string text = File.ReadAllText(_path);
            return text.Length == 0 ? null : text;
        }

        public void WriteSection(string? text) => File.WriteAllText(_path, text ?? "");
    }

    private sealed class MemoryFileAdapter : IHistoryFileAdapter
    {
        private readonly string _path;

        public MemoryFileAdapter(string path, string snapshotFileName)
        {
            _path = path;
            SnapshotFileName = snapshotFileName;
        }

        public string SnapshotFileName { get; }

        public string? ReadFile() => File.Exists(_path) ? File.ReadAllText(_path) : null;

        public void WriteFile(string? content)
        {
            if (content is null)
            {
                if (File.Exists(_path))
                {
                    File.Delete(_path);
                }
            }
            else
            {
                File.WriteAllText(_path, content);
            }
        }
    }

    [Fact]
    public void Dynamic_file_adapter_roles_and_snapshot_names_are_strictly_validated()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        HistoryStore store = Store(paths);
        string topicPath = Path.Combine(Path.GetDirectoryName(paths["character"])!, "boss-notes.md");

        foreach (string role in new[]
                 {
                     "memory_topic:../escape",
                     "memory_topic:Upper",
                     "memory_topic:memory",
                     "memory_topic:journal",
                     "memory_topic:con",
                     "memory_topic:boss.md",
                     "memory_journal:2026-13",
                     "memory_journal:2026-00",
                     "memory_journal:../2026-12",
                     "bogus:role",
                 })
        {
            MemoryOpError error = Assert.Throws<MemoryOpError>(() =>
                store.RegisterFileAdapter(role, new MemoryFileAdapter(topicPath, "mem-topic-boss-notes.md")));
            Assert.Equal(MemoryErrorCodes.IoError, error.Code);
        }

        MemoryOpError mismatch = Assert.Throws<MemoryOpError>(() =>
            store.RegisterFileAdapter(
                "memory_topic:boss-notes",
                new MemoryFileAdapter(topicPath, "other.md")));
        Assert.Equal(MemoryErrorCodes.IoError, mismatch.Code);

        store.RegisterFileAdapter(
            "memory_topic:boss-notes",
            new MemoryFileAdapter(topicPath, "mem-topic-boss-notes.md"));
        store.RegisterFileAdapter(
            "memory_journal:2026-12",
            new MemoryFileAdapter(
                Path.Combine(Path.GetDirectoryName(paths["character"])!, "journal.md"),
                "mem-journal-2026-12.md"));

        Assert.True(HistoryStore.TryParseDynamicSnapshotFileName("mem-topic-boss-notes.md", out string topicRole));
        Assert.Equal("memory_topic:boss-notes", topicRole);
        Assert.True(HistoryStore.TryParseDynamicSnapshotFileName("mem-journal-2026-12.md", out string journalRole));
        Assert.Equal("memory_journal:2026-12", journalRole);
        Assert.False(HistoryStore.TryParseDynamicSnapshotFileName("../mem-topic-boss-notes.md", out _));
        Assert.False(HistoryStore.TryParseDynamicSnapshotFileName("mem-topic-Boss.md", out _));
        Assert.False(HistoryStore.TryParseDynamicSnapshotFileName("memory.md", out _));
    }

    [Fact]
    public void Memory_and_dynamic_topic_history_undo_isolated_and_creation_deleted()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        string profiles = Path.GetDirectoryName(paths["character"])!;
        string memoryPath = Path.Combine(profiles, "memory.md");
        string topicPath = Path.Combine(profiles, "boss-notes.md");
        File.WriteAllText(memoryPath, "- 2026-12-18 Old fact\n");

        var memoryAdapter = new MemorySectionAdapter(memoryPath);
        var topicAdapter = new MemoryFileAdapter(topicPath, "mem-topic-boss-notes.md");
        var store = new HistoryStore(
            Path.Combine(profiles, ".backseat-history"),
            "poe2",
            paths,
            historyLimit: 50,
            sectionAdapters: new Dictionary<string, IHistorySectionAdapter>(StringComparer.Ordinal)
            {
                ["memory"] = memoryAdapter,
            },
            fileAdapters: new Dictionary<string, IHistoryFileAdapter>(StringComparer.Ordinal)
            {
                ["memory_topic:boss-notes"] = topicAdapter,
            });
        store.Initialize();
        HistoryEntry baseline = store.Entries()[0];
        Assert.Contains("memory.md", baseline.Files);

        HistoryEntry memoryRev = store.Commit(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["memory"] = "- 2026-12-19 New fact\n- 2026-12-18 Old fact\n",
            },
            new HistoryCommitMeta
            {
                Origin = "agent",
                Kinds = ["memory"],
                Summary = "Saved memory",
            });
        HistoryEntry topicRev = store.Commit(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["memory_topic:boss-notes"] = "# Boss notes\n",
            },
            new HistoryCommitMeta
            {
                Origin = "agent",
                Kinds = ["memory_topic"],
                Summary = "Saved topic -> boss-notes",
            });

        Assert.Equal(["memory.md"], memoryRev.Files);
        Assert.Equal(["mem-topic-boss-notes.md"], topicRev.Files);
        Assert.Equal("# Boss notes\n", File.ReadAllText(topicPath));

        HistoryUndoResult undoMemory = store.Undo(memoryRev.Rev);
        Assert.Equal("- 2026-12-18 Old fact\n", undoMemory.Updates["memory"]);
        Assert.Equal("- 2026-12-18 Old fact\n", File.ReadAllText(memoryPath));
        Assert.Equal("# Boss notes\n", File.ReadAllText(topicPath));

        HistoryUndoResult undoTopic = store.Undo(topicRev.Rev);
        Assert.Null(undoTopic.Updates["memory_topic:boss-notes"]);
        Assert.False(File.Exists(topicPath));
        Assert.Equal("- 2026-12-18 Old fact\n", File.ReadAllText(memoryPath));
    }

    [Fact]
    public void Dynamic_history_undo_conflict_only_when_newer_revision_touches_same_file()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string> paths = Paths(temp);
        string profiles = Path.GetDirectoryName(paths["character"])!;
        string memoryPath = Path.Combine(profiles, "memory.md");
        string topicPath = Path.Combine(profiles, "boss-notes.md");
        File.WriteAllText(memoryPath, "- 2026-12-18 Old fact\n");
        File.WriteAllText(topicPath, "# Old topic\n");

        var store = new HistoryStore(
            Path.Combine(profiles, ".backseat-history"),
            "poe2",
            paths,
            historyLimit: 50,
            sectionAdapters: new Dictionary<string, IHistorySectionAdapter>(StringComparer.Ordinal)
            {
                ["memory"] = new MemorySectionAdapter(memoryPath),
            },
            fileAdapters: new Dictionary<string, IHistoryFileAdapter>(StringComparer.Ordinal)
            {
                ["memory_topic:boss-notes"] = new MemoryFileAdapter(topicPath, "mem-topic-boss-notes.md"),
            });
        store.Initialize();

        HistoryEntry memoryRev = store.Commit(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["memory"] = "- 2026-12-19 New fact\n",
            },
            new HistoryCommitMeta { Origin = "agent", Kinds = ["memory"], Summary = "Saved memory" });
        HistoryEntry topicRev = store.Commit(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["memory_topic:boss-notes"] = "# New topic\n",
            },
            new HistoryCommitMeta { Origin = "agent", Kinds = ["memory_topic"], Summary = "Saved topic" });

        HistoryUndoResult undoMemory = store.Undo(memoryRev.Rev);
        Assert.Equal("- 2026-12-18 Old fact\n", undoMemory.Updates["memory"]);
        Assert.Equal("# New topic\n", File.ReadAllText(topicPath));

        HistoryUndoResult undoTopic = store.Undo(topicRev.Rev);
        Assert.Equal("# Old topic\n", undoTopic.Updates["memory_topic:boss-notes"]);
        Assert.Equal("# Old topic\n", File.ReadAllText(topicPath));
        Assert.True(store.IsUndone(topicRev.Rev));
        Assert.True(store.IsUndone(memoryRev.Rev));
    }
}
