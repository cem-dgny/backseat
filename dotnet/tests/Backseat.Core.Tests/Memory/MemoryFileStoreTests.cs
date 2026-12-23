using System.Diagnostics;
using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class MemoryFileStoreTests
{
    private static readonly DateTimeOffset FixedNow =
        new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    private static MemoryFileStore NewStore(TempDirectory temp, string key = "poe2")
    {
        string root = temp.CreateDirectory("profiles/memory");
        return new MemoryFileStore(root, key, utcNow: () => FixedNow);
    }

    [Fact]
    public void Profile_directory_uses_safe_key_under_memory_root()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp, "PoE 2/Main");
        string root = Path.GetFullPath(Path.Combine(temp.Root, "profiles", "memory"));
        Assert.StartsWith(root + Path.DirectorySeparatorChar, store.ProfileDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(store.ProfileDirectory, "MEMORY.md"), store.IndexPath);
        Assert.Equal(Path.Combine(store.ProfileDirectory, "journal"), store.JournalDirectory);
        Assert.False(store.IndexExists());
        Assert.Null(store.ReadIndexRaw());
        Assert.Empty(store.ReadFacts());
    }

    [Fact]
    public void Facts_parse_and_serialize_newest_first_format()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);
        string content = "- 2026-12-19 Prefers light hints\n- 2026-12-18 New to PoE2\n";
        store.WriteIndexRaw(content);

        IReadOnlyList<MemoryFactLine> facts = store.ReadFacts();
        Assert.Equal(2, facts.Count);
        Assert.Equal("2026-12-19", facts[0].Date);
        Assert.Equal("Prefers light hints", facts[0].Text);
        Assert.Equal("- 2026-12-19 Prefers light hints", facts[0].RawLine);
        Assert.Equal(content, MemoryFileStore.SerializeFacts(facts));
        Assert.Equal("", MemoryFileStore.SerializeFacts([]));
        Assert.Single(
            MemoryFileStore.ParseFacts("- 2026-12-19 Good\nnot a fact\n- bad-date oops\n- 2026-02-30 nope\n"));
    }

    [Fact]
    public void Resolve_confined_target_accepts_canonical_targets()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);
        Assert.Equal(store.IndexPath, store.ResolveConfinedTarget("MEMORY.md"));
        Assert.Equal(store.IndexPath, store.ResolveConfinedTarget("memory.md"));
        Assert.Equal(
            Path.Combine(store.ProfileDirectory, "boss-notes.md"),
            store.ResolveConfinedTarget("boss-notes"));
        Assert.Equal(
            Path.Combine(store.ProfileDirectory, "boss-notes.md"),
            store.ResolveConfinedTarget("boss-notes.md"));
        Assert.Equal(
            Path.Combine(store.JournalDirectory, "2026-12.md"),
            store.ResolveConfinedTarget("journal/2026-12"));
        Assert.Equal(
            Path.Combine(store.JournalDirectory, "2026-12.md"),
            store.ResolveConfinedTarget("journal/2026-12.md"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../escape")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("memory")]
    [InlineData("journal")]
    [InlineData("journal/../2026-12")]
    [InlineData("journal/2026-13")]
    [InlineData("journal/bogus")]
    [InlineData("BOSS")]
    [InlineData("boss.md.md")]
    [InlineData("con")]
    public void Resolve_confined_target_rejects_traversal_and_invalid_targets(string target)
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);
        MemoryOpError error = Assert.Throws<MemoryOpError>(() => store.ResolveConfinedTarget(target));
        Assert.Equal(MemoryErrorCodes.ValidationError, error.Code);
    }

    [Fact]
    public void Confine_rejects_reparse_points_on_profile_journal_and_target()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();

        string rootProfile = temp.CreateDirectory("case-profile/memory");
        string profileLink = Path.Combine(rootProfile, "poe2");
        string outsideProfile = temp.CreateDirectory("case-profile/outside");
        Assert.True(TryCreateJunction(profileLink, outsideProfile));
        try
        {
            var store = new MemoryFileStore(rootProfile, "poe2", utcNow: () => FixedNow);
            AssertReparseRejected(() => store.ResolveConfinedTarget("MEMORY.md"));
            AssertReparseRejected(() => store.WriteIndexRaw("- 2026-12-19 Escaped fact\n"));
            Assert.False(File.Exists(Path.Combine(outsideProfile, "MEMORY.md")));
        }
        finally
        {
            DeleteJunction(profileLink);
        }

        string rootJournal = temp.CreateDirectory("case-journal/memory");
        string profileDir = temp.CreateDirectory("case-journal/memory/poe2");
        string journalLink = Path.Combine(profileDir, "journal");
        string outsideJournal = temp.CreateDirectory("case-journal/outside-journal");
        Assert.True(TryCreateJunction(journalLink, outsideJournal));
        try
        {
            var store = new MemoryFileStore(rootJournal, "poe2", utcNow: () => FixedNow);
            AssertReparseRejected(() => store.ResolveConfinedTarget("journal/2026-12"));
            AssertReparseRejected(() => store.WriteJournalRaw("2026-12", "- 2026-12-19 Escaped\n"));
            Assert.False(File.Exists(Path.Combine(outsideJournal, "2026-12.md")));
        }
        finally
        {
            DeleteJunction(journalLink);
        }

        string rootTarget = temp.CreateDirectory("case-target/memory");
        string targetProfileDir = temp.CreateDirectory("case-target/memory/poe2");
        string targetLink = Path.Combine(targetProfileDir, "boss-notes.md");
        string outsideTarget = temp.CreateDirectory("case-target/outside-target");
        Assert.True(TryCreateJunction(targetLink, outsideTarget));
        try
        {
            var store = new MemoryFileStore(rootTarget, "poe2", utcNow: () => FixedNow);
            AssertReparseRejected(() => store.ResolveConfinedTarget("boss-notes"));
            AssertReparseRejected(() => store.WriteTopic("boss-notes", "# Escaped\n"));
            Assert.Empty(Directory.EnumerateFileSystemEntries(outsideTarget));
        }
        finally
        {
            DeleteJunction(targetLink);
        }
    }

    private static void AssertReparseRejected(Action action)
    {
        MemoryOpError error = Assert.Throws<MemoryOpError>(action);
        Assert.Equal(MemoryErrorCodes.ValidationError, error.Code);
        Assert.Contains("reparse", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryCreateJunction(string link, string target)
    {
        var startInfo = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using Process? process = Process.Start(startInfo);
        if (process is null)
        {
            return false;
        }

        process.WaitForExit();
        return process.ExitCode == 0 && Directory.Exists(link);
    }

    private static void DeleteJunction(string link)
    {
        if (!Directory.Exists(link))
        {
            return;
        }

        var startInfo = new ProcessStartInfo("cmd.exe", $"/c rmdir \"{link}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using Process? process = Process.Start(startInfo);
        process?.WaitForExit();
    }

    [Fact]
    public void Index_write_null_keeps_zero_byte_file_for_migration_guard()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);
        store.WriteIndexRaw("- 2026-12-19 One\n");
        store.WriteIndexRaw(null);
        Assert.True(store.IndexExists());
        Assert.Equal("", File.ReadAllText(store.IndexPath));
        Assert.Equal(0, new FileInfo(store.IndexPath).Length);
        Assert.Empty(store.ReadFacts());
    }

    [Fact]
    public void Tier2_topics_and_journals_list_read_write_remove()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);
        store.WriteIndexRaw("- 2026-12-19 Root fact\n");
        store.WriteTopic("boss-notes", "# Boss notes\nDodge the slam.\n");
        store.WriteJournalRaw("2026-12", "- 2026-12-18 First milestone\n");

        IReadOnlyList<MemoryFileEntry> files = store.ListFiles();
        Assert.Equal(3, files.Count);

        MemoryFileEntry index = files[0];
        Assert.Equal("MEMORY.md", index.RelativePath);
        Assert.Equal("index", index.Kind);
        Assert.Equal("MEMORY.md", index.DisplayName);
        Assert.Equal(1, index.LineCount);

        MemoryFileEntry topic = files[1];
        Assert.Equal("boss-notes.md", topic.RelativePath);
        Assert.Equal("topic", topic.Kind);
        Assert.Equal("boss-notes", topic.DisplayName);
        Assert.Equal(2, topic.LineCount);

        MemoryFileEntry journal = files[2];
        Assert.Equal("journal/2026-12.md", journal.RelativePath);
        Assert.Equal("journal", journal.Kind);
        Assert.Equal("2026-12", journal.DisplayName);
        Assert.Equal(1, journal.LineCount);

        Assert.Equal("# Boss notes\nDodge the slam.\n", store.ReadFile("boss-notes"));
        Assert.Equal("# Boss notes\nDodge the slam.\n", store.ReadFile("boss-notes.md"));
        Assert.Equal("- 2026-12-18 First milestone\n", store.ReadFile("journal/2026-12"));
        Assert.Equal("# Boss notes\nDodge the slam.\n", store.ReadTopic("boss-notes"));
        Assert.Equal("- 2026-12-18 First milestone\n", store.ReadJournalRaw("2026-12"));

        Assert.True(store.RemoveTopic("boss-notes"));
        Assert.False(store.RemoveTopic("boss-notes"));
        Assert.Null(store.ReadTopic("boss-notes"));
        Assert.Equal(2, store.ListFiles().Count);

        store.WriteJournalRaw("2026-12", null);
        Assert.Null(store.ReadJournalRaw("2026-12"));
        Assert.Single(store.ListFiles());
    }

    [Fact]
    public void Read_file_errors_on_missing_target()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);
        MemoryOpError error = Assert.Throws<MemoryOpError>(() => store.ReadFile("boss-notes"));
        Assert.Equal(MemoryErrorCodes.ValidationError, error.Code);
    }

    [Fact]
    public void Topic_write_validates_slug_content_and_32_topic_cap()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);
        Assert.Throws<MemoryOpError>(() => store.WriteTopic("../bad", "x"));
        Assert.Throws<MemoryOpError>(() => store.WriteTopic("boss-notes", "bad \u2014 dash"));
        Assert.Throws<MemoryOpError>(() => store.WriteTopic("boss-notes", "bad <<< fence"));
        Assert.Throws<MemoryOpError>(() => store.WriteTopic("boss-notes", "token ghp_abcdefghijklmnop"));
        Assert.Throws<MemoryOpError>(() =>
            store.WriteTopic("boss-notes", new string('a', MemoryGuardrails.MaxTopicBytes + 1)));

        for (int index = 0; index < MemoryGuardrails.MaxTopicsPerProfile; index++)
        {
            store.WriteTopic($"topic-{index}", $"# Topic {index}\n");
        }

        MemoryOpError capError = Assert.Throws<MemoryOpError>(() => store.WriteTopic("topic-extra", "x"));
        Assert.Equal(MemoryErrorCodes.ValidationError, capError.Code);
        Assert.Contains("32", capError.Message, StringComparison.Ordinal);
        Assert.Contains("Remove an unused topic first.", capError.Hint, StringComparison.Ordinal);

        store.WriteTopic("topic-0", "# Updated topic 0\n");
        Assert.Equal("# Updated topic 0\n", store.ReadTopic("topic-0"));
    }

    [Fact]
    public void Append_journal_entry_appends_chronologically_and_dedupes_same_day()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);

        (bool Changed, string YearMonth, string CanonicalContent) first =
            store.AppendJournalEntry("Beat Count Geonor", "2026-12-18");
        Assert.True(first.Changed);
        Assert.Equal("2026-12", first.YearMonth);
        Assert.Equal("- 2026-12-18 Beat Count Geonor\n", first.CanonicalContent);

        (bool dupChanged, string _, string duplicateContent) =
            store.AppendJournalEntry("Beat Count Geonor", "2026-12-18");
        Assert.False(dupChanged);
        Assert.Equal("- 2026-12-18 Beat Count Geonor\n", duplicateContent);

        (bool secondChanged, string _, string secondContent) =
            store.AppendJournalEntry("Reached Act 2", "2026-12-19");
        Assert.True(secondChanged);
        Assert.Equal(
            "- 2026-12-18 Beat Count Geonor\n- 2026-12-19 Reached Act 2\n",
            secondContent);

        (bool thirdChanged, string _, string thirdContent) =
            store.AppendJournalEntry("Beat Count Geonor", "2026-12-19");
        Assert.True(thirdChanged);
        Assert.Equal(
            "- 2026-12-18 Beat Count Geonor\n- 2026-12-19 Reached Act 2\n- 2026-12-19 Beat Count Geonor\n",
            thirdContent);
        Assert.Equal(thirdContent, store.ReadJournalRaw("2026-12"));

        Assert.Equal(3, store.ListFiles().Single().LineCount);
    }

    [Fact]
    public void Append_journal_entry_defaults_date_and_validates_input()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);
        (bool Changed, string YearMonth, string Content) = store.AppendJournalEntry("Default date milestone");
        Assert.True(Changed);
        Assert.Equal("2026-12", YearMonth);
        Assert.Equal("- 2026-12-19 Default date milestone\n", Content);

        Assert.Throws<MemoryOpError>(() => store.AppendJournalEntry("bad\nline"));
        Assert.Throws<MemoryOpError>(() => store.AppendJournalEntry("bad \u2014 dash"));
        Assert.Throws<MemoryOpError>(() => store.AppendJournalEntry("ok", "2026-13-01"));
    }

    [Fact]
    public void Append_journal_entry_enforces_month_entry_cap()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);
        var builder = new StringBuilder();
        for (int index = 0; index < MemoryGuardrails.MaxJournalEntriesPerMonth; index++)
        {
            builder.Append("- 2026-12-01 Entry ").Append(index).Append('\n');
        }

        store.WriteJournalRaw("2026-12", builder.ToString());
        MemoryOpError error = Assert.Throws<MemoryOpError>(() => store.AppendJournalEntry("One too many", "2026-12-02"));
        Assert.Equal(MemoryErrorCodes.ValidationError, error.Code);
        Assert.Contains("500", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Search_is_case_insensitive_literal_with_line_numbers_and_snippets()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);
        store.WriteIndexRaw("- 2026-12-19 BOSS fight tips\n");
        store.WriteTopic("boss-notes", "# Boss notes\nDodge the slam.\nboss phase two\n");
        store.WriteJournalRaw("2026-12", "- 2026-12-18 Beat the Boss\n");

        IReadOnlyList<MemorySearchHit> hits = store.Search("boss");
        Assert.Equal(4, hits.Count);
        Assert.Equal("MEMORY.md", hits[0].RelativePath);
        Assert.Equal(1, hits[0].LineNumber);
        Assert.Equal("- 2026-12-19 BOSS fight tips", hits[0].Snippet);
        Assert.Equal("boss-notes.md", hits[1].RelativePath);
        Assert.Equal(1, hits[1].LineNumber);
        Assert.Equal("boss-notes.md", hits[2].RelativePath);
        Assert.Equal(3, hits[2].LineNumber);
        Assert.Equal("journal/2026-12.md", hits[3].RelativePath);
        Assert.Equal(1, hits[3].LineNumber);
    }

    [Fact]
    public void Search_treats_regex_metacharacters_literally_and_caps_snippet_and_limit()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);
        var builder = new StringBuilder();
        for (int index = 0; index < 60; index++)
        {
            builder.Append("- 2026-12-19 hit ").Append(index).Append(' ').Append(new string('x', 240)).Append('\n');
        }

        store.WriteIndexRaw(builder.ToString());
        Assert.Empty(store.Search("hit.*0"));
        Assert.Empty(store.Search("hit.0"));
        Assert.Single(store.Search("hit 0"));
        Assert.Empty(store.Search("h.t"));
        Assert.Equal(MemoryGuardrails.MaxSearchLimit, store.Search("hit", 999).Count);
        Assert.Equal(MemoryGuardrails.DefaultSearchLimit, store.Search("hit").Count);
        Assert.All(store.Search("hit", 5), hit => Assert.True(hit.Snippet.Length <= MemoryGuardrails.MaxSnippetChars));
        Assert.Throws<MemoryOpError>(() => store.Search("hit", 0));
        Assert.Throws<MemoryOpError>(() => store.Search("  "));
    }

    [Fact]
    public void Search_uses_literal_substring_matching_for_special_characters()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);
        store.WriteIndexRaw("- 2026-12-19 Node a.b and abc here\n");
        IReadOnlyList<MemorySearchHit> hits = store.Search("a.b");
        MemorySearchHit hit = Assert.Single(hits);
        Assert.Equal(1, hit.LineNumber);
    }

    [Fact]
    public void Migrate_legacy_entries_deduplicates_filters_secrets_orders_newest_first_and_caps_at_40()
    {
        using var temp = new TempDirectory();
        MemoryFileStore store = NewStore(temp);

        var profileBullets = new[]
        {
            "Prefers short callouts",
            "New to PoE2",
            "sk-1234567890abcdefghijklmnop",
            "Bad \u2014 dash bullet",
        };
        var legacyNotes = new[]
        {
            new LegacyMemoryNote("Older note", "2026-12-10T08:00:00Z"),
            new LegacyMemoryNote("prefers short callouts", "2026-12-18T12:00:00Z"),
            new LegacyMemoryNote("ghp_abcdefghijklmnopqrstuvwxyz123456", "2026-12-18T13:00:00Z"),
            new LegacyMemoryNote("Newest note", "2026-12-18T14:00:00Z"),
            new LegacyMemoryNote("Undated note"),
        };

        Assert.True(store.MigrateLegacyEntries(profileBullets, legacyNotes));
        Assert.True(store.IndexExists());

        IReadOnlyList<MemoryFactLine> facts = store.ReadFacts();
        Assert.Equal(5, facts.Count);
        Assert.Equal(("2026-12-19", "Prefers short callouts"), (facts[0].Date, facts[0].Text));
        Assert.Equal(("2026-12-19", "New to PoE2"), (facts[1].Date, facts[1].Text));
        Assert.Equal(("2026-12-19", "Undated note"), (facts[2].Date, facts[2].Text));
        Assert.Equal(("2026-12-18", "Newest note"), (facts[3].Date, facts[3].Text));
        Assert.Equal(("2026-12-10", "Older note"), (facts[4].Date, facts[4].Text));

        // Never resurrect once MEMORY.md exists (even after clearing to 0 bytes).
        store.WriteIndexRaw("");
        Assert.True(store.IndexExists());
        Assert.Equal(0, new FileInfo(store.IndexPath).Length);
        Assert.False(store.MigrateLegacyEntries(profileBullets, legacyNotes));
        Assert.Empty(store.ReadFacts());

        // Enforce 40-line cap on fresh profile.
        MemoryFileStore capped = NewStore(temp, "capped");
        var manyNotes = Enumerable.Range(1, 50)
            .Select(i => new LegacyMemoryNote($"Legacy note {i}", "2026-12-15T10:00:00Z"))
            .ToList();
        Assert.True(capped.MigrateLegacyEntries([], manyNotes));
        IReadOnlyList<MemoryFactLine> cappedFacts = capped.ReadFacts();
        Assert.Equal(MemoryGuardrails.MaxMemoryLines, cappedFacts.Count);
        Assert.Equal("Legacy note 50", cappedFacts[0].Text);
    }

    [Fact]
    public void MemoryService_migrates_character_json_notes_once_without_modifying_character_json_or_resurrecting()
    {
        using var temp = new TempDirectory();
        string profiles = temp.CreateDirectory("profiles");
        string charPath = Path.Combine(profiles, "character.json");
        string promptPath = Path.Combine(profiles, "poe2.md");
        File.WriteAllText(promptPath, "# PoE2\n\n## Player Profile\n- Likes short answers\n");
        string charJson = """
            {
              "schema_version": 1,
              "profile": "poe2",
              "notes": [
                { "id": "n1", "text": "Old resistance note", "created_at": "2026-12-10T08:00:00Z" },
                { "id": "n2", "text": "LIKES SHORT ANSWERS", "created_at": "2026-12-12T08:00:00Z" },
                { "id": "n3", "text": "token ghp_abcdefghijklmnopqrstuvwx", "created_at": "2026-12-14T08:00:00Z" },
                { "id": "n4", "text": "Save chaos orbs", "created_at": "2026-12-18T08:00:00Z" }
              ]
            }
            """;
        File.WriteAllText(charPath, charJson);
        byte[] originalCharBytes = File.ReadAllBytes(charPath);

        var cfg = new AppConfig
        {
            Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
            {
                ["poe2"] = new GameProfile("poe2", "Path of Exile 2")
                {
                    MemorySchema = "poe2",
                    PromptFile = promptPath,
                    CharacterFile = charPath,
                },
            },
        };
        var clock = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

        using (var service = new MemoryService(cfg, utcNow: () => clock))
        {
            Assert.Equal(originalCharBytes, File.ReadAllBytes(charPath));
            IReadOnlyList<MemoryFactLine> facts = service.GetMemoryFacts("poe2");
            Assert.Equal(
                ["Likes short answers", "Save chaos orbs", "Old resistance note"],
                facts.Select(fact => fact.Text).ToArray());

            service.ForgetMemoryFact("poe2", "Likes short answers");
            service.ForgetMemoryFact("poe2", "Save chaos orbs");
            service.ForgetMemoryFact("poe2", "Old resistance note");
        }

        string memoryPath = Path.Combine(profiles, "memory", "poe2", "MEMORY.md");
        Assert.True(File.Exists(memoryPath));
        Assert.Equal(0, new FileInfo(memoryPath).Length);

        using (var reopened = new MemoryService(cfg, utcNow: () => clock))
        {
            Assert.Empty(reopened.GetMemoryFacts("poe2"));
            Assert.Equal(originalCharBytes, File.ReadAllBytes(charPath));
        }
    }
}
