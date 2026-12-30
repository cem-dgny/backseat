using System.Diagnostics;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class MemoryRecallServiceTests
{
    private static readonly DateTimeOffset FixedNow =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static (AppConfig Cfg, string Profiles) MakeCfg(TempDirectory temp)
    {
        string profiles = temp.CreateDirectory("profiles");
        var cfg = new AppConfig
        {
            ActiveProfileKey = "poe2",
            Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
            {
                ["poe2"] = new("poe2", "Path of Exile 2")
                {
                    MemorySchema = "poe2",
                },
            },
        };
        return (cfg, profiles);
    }

    [Fact]
    public void Service_search_and_recall_use_fts_index_and_keep_index_dir_hidden()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        temp.WriteFile(
            "profiles/memory/poe2/journal/2026-12-27.md",
            "- Beat Jamanra after learning his lightning storm pattern\n");
        temp.WriteFile(
            "profiles/memory/poe2/build.md",
            "# Build\nUse Cast on Freeze with lightning arrow\n");
        temp.WriteFile(
            "profiles/memory/poe2/MEMORY.md",
            "- 2026-12-20 Chaos res is capped at 75\n");

        using var service = new MemoryService(
            cfg,
            acquireLock: false,
            profilesDirectory: profiles,
            utcNow: () => FixedNow);

        IReadOnlyList<MemorySearchHit> hits = service.SearchMemory("poe2", "Jamanra");
        MemorySearchHit hit = Assert.Single(hits);
        Assert.Equal("journal/2026-12-27.md", hit.RelativePath);
        Assert.Equal("2026-12-27 Journal", hit.SourceLabel);
        Assert.Equal(new DateOnly(2026, 12, 27), hit.EntryDate);
        Assert.True(hit.Score > 0);

        IReadOnlyList<MemorySearchHit> journals = service.Search(
            "poe2",
            "Jamanra",
            new MemorySearchFilter(Scope: MemorySearchScope.JournalsOnly));
        Assert.Single(journals);
        Assert.Empty(service.Search(
            "poe2",
            "Jamanra",
            new MemorySearchFilter(Scope: MemorySearchScope.NotesOnly)));

        IReadOnlyList<MemorySearchHit> dated = service.Search(
            "poe2",
            "chaos",
            new MemorySearchFilter(
                FromDate: new DateOnly(2026, 12, 19),
                ToDate: new DateOnly(2026, 12, 21),
                Scope: MemorySearchScope.NotesOnly));
        Assert.Single(dated);
        Assert.Equal("MEMORY.md", dated[0].RelativePath);
        Assert.Equal("Saved Notes", dated[0].SourceLabel);

        MemoryRecallResult recall = service.RecallForPrompt(
            "poe2",
            "How do I beat Jamanra?",
            maxHits: 3,
            maxChars: 700);
        Assert.False(recall.IndexRebuilt);
        Assert.Contains(recall.Hits, entry => entry.RelPath == "journal/2026-12-27.md");
        Assert.Contains("[2026-12-27 Journal]", recall.PromptBlock, StringComparison.Ordinal);
        Assert.Contains("[RECALLED MEMORY]", recall.PromptBlock, StringComparison.Ordinal);
        Assert.DoesNotContain(".index", string.Join(
            "|",
            service.ListMemoryFiles("poe2").Select(entry => entry.RelativePath)), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(
            profiles,
            "memory",
            "poe2",
            ".index",
            "memory_index.sqlite")));
    }

    [Fact]
    public void Service_recall_stopwords_skip_sqlite_and_disabled_memory_returns_empty()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        temp.WriteFile(
            "profiles/memory/poe2/journal/2026-12-27.md",
            "- Jamanra weakness is cold\n");

        using (var service = new MemoryService(
                   cfg,
                   acquireLock: false,
                   profilesDirectory: profiles,
                   utcNow: () => FixedNow))
        {
            MemoryRecallResult idle = service.RecallForPrompt(
                "poe2",
                "what should I check about my gear and item ring for the best help please thanks");
            Assert.Empty(idle.Hits);
            Assert.Equal("", idle.PromptBlock);
            Assert.False(Directory.Exists(Path.Combine(
                profiles,
                "memory",
                "poe2",
                ".index")));
        }

        cfg.Memory.Enabled = false;
        using (var disabled = new MemoryService(
                   cfg,
                   acquireLock: false,
                   profilesDirectory: profiles,
                   utcNow: () => FixedNow))
        {
            MemoryRecallResult result = disabled.RecallForPrompt("poe2", "Jamanra");
            Assert.Empty(result.Hits);
            Assert.Equal("", result.PromptBlock);
        }
    }

    [Fact]
    public void Service_linear_fallback_applies_scope_and_date_filters()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        string realParent = temp.CreateDirectory("real-parent");
        temp.CreateDirectory("real-parent", "profiles");
        temp.WriteFile(
            "real-parent/profiles/memory/poe2/MEMORY.md",
            "- 2026-12-27 Jamanra saved note\n");
        temp.WriteFile(
            "real-parent/profiles/memory/poe2/boss-notes.md",
            "# Boss notes\nJamanra topic note\n");
        temp.WriteFile(
            "real-parent/profiles/memory/poe2/journal/2026-12.md",
            "- 2026-12-27 Jamanra recent journal\n- 2026-12-01 Jamanra old journal\n");
        string junction = temp.Combine("junction-profiles");
        Assert.True(TryCreateJunction(junction, realParent));
        try
        {
            string profilesViaJunction = Path.Combine(junction, "profiles");
            var cfg = new AppConfig
            {
                ActiveProfileKey = "poe2",
                Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
                {
                    ["poe2"] = new("poe2", "Path of Exile 2") { MemorySchema = "poe2" },
                },
            };
            using var service = new MemoryService(
                cfg,
                acquireLock: false,
                profilesDirectory: profilesViaJunction,
                utcNow: () => FixedNow);

            IReadOnlyList<MemorySearchHit> journals = service.Search(
                "poe2",
                "Jamanra",
                new MemorySearchFilter(Scope: MemorySearchScope.JournalsOnly));
            Assert.Equal(2, journals.Count);
            Assert.All(journals, hit => Assert.StartsWith("journal/", hit.RelativePath, StringComparison.Ordinal));

            IReadOnlyList<MemorySearchHit> recentJournal = service.Search(
                "poe2",
                "Jamanra",
                new MemorySearchFilter(
                    Scope: MemorySearchScope.JournalsOnly,
                    FromDate: new DateOnly(2026, 12, 27),
                    ToDate: new DateOnly(2026, 12, 27)));
            MemorySearchHit journalHit = Assert.Single(recentJournal);
            Assert.Equal("journal/2026-12.md", journalHit.RelativePath);
            Assert.Equal(new DateOnly(2026, 12, 27), journalHit.EntryDate);
            Assert.Equal("2026-12-27 Journal", journalHit.SourceLabel);

            IReadOnlyList<MemorySearchHit> notes = service.Search(
                "poe2",
                "Jamanra",
                new MemorySearchFilter(Scope: MemorySearchScope.NotesOnly));
            Assert.Equal(2, notes.Count);
            Assert.Contains(notes, hit => hit.RelativePath == "MEMORY.md" && hit.SourceLabel == "Saved Notes");
            Assert.Contains(notes, hit => hit.RelativePath == "boss-notes.md" && hit.SourceLabel == "Topic: Boss Notes");

            IReadOnlyList<MemorySearchHit> datedNotes = service.Search(
                "poe2",
                "Jamanra",
                new MemorySearchFilter(
                    Scope: MemorySearchScope.NotesOnly,
                    FromDate: new DateOnly(2026, 12, 27),
                    ToDate: new DateOnly(2026, 12, 27)));
            MemorySearchHit noteHit = Assert.Single(datedNotes);
            Assert.Equal("MEMORY.md", noteHit.RelativePath);
            Assert.Equal(new DateOnly(2026, 12, 27), noteHit.EntryDate);
            Assert.False(Directory.Exists(Path.Combine(realParent, "profiles", "memory", "poe2", ".index")));
        }
        finally
        {
            DeleteJunction(junction);
        }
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
}
