using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Tests.Llm;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class TrustedResourceLinksStoreTests
{
    private static TrustedResourceLinksStore NewStore(TempDirectory temp)
    {
        string root = temp.CreateDirectory("profiles/memory");
        return new TrustedResourceLinksStore(root);
    }

    private static GameProfile CreateProfile(TempDirectory temp, string key, string displayName)
    {
        string profiles = temp.CreateDirectory("profiles");
        string prompt = temp.WriteFile($"profiles/{key}.md", $"# {displayName}\n");
        return new GameProfile(key, displayName)
        {
            PromptFile = prompt,
            CharacterFile = Path.Combine(profiles, $"{key}_character.json"),
            GearFile = Path.Combine(profiles, $"{key}_gear.md"),
            HandoffFile = Path.Combine(profiles, $"{key}_handoff.md"),
            MemorySchema = "generic",
        };
    }

    private static string NormalizeToolPath(string path)
    {
        string raw = Path.GetFullPath(path);
        if (raw.Length >= 2 && raw[1] == ':' && char.IsLetter(raw[0]))
        {
            raw = raw[2..];
        }

        raw = raw.Replace('\\', '/');
        return raw.StartsWith('/') ? raw : "/" + raw;
    }

    private static string[] DenyRulesFor(AgySpawnPlan plan)
    {
        string settingsPath = plan.ExtraArgs[1];
        using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(settingsPath));
        return settings.RootElement
            .GetProperty("permissions")
            .GetProperty("deny")
            .EnumerateArray()
            .Select(item => item.GetString() ?? string.Empty)
            .ToArray();
    }

    [Fact]
    public void Shipped_defaults_cover_poe2_souls_crpg_coop_and_stateless_general()
    {
        string poe2 = TrustedResourceLinksStore.GetDefaultTemplate("poe2", "Path of Exile 2");
        Assert.StartsWith("# Trusted Resource Links (Path of Exile 2)\n", poe2, StringComparison.Ordinal);
        Assert.Contains("https://www.poe2wiki.net/wiki/Path_of_Exile_2_Wiki", poe2, StringComparison.Ordinal);
        Assert.Contains("https://poe.ninja/poe2", poe2, StringComparison.Ordinal);
        Assert.Contains(
            "https://poe.ninja/poe2/economy/conquerorsofwraeclast/currency",
            poe2,
            StringComparison.Ordinal);
        Assert.Contains("https://mobalytics.gg/poe-2", poe2, StringComparison.Ordinal);
        Assert.Contains("https://maxroll.gg/poe2", poe2, StringComparison.Ordinal);
        Assert.Contains("https://poe2db.tw/", poe2, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', poe2);
        Assert.DoesNotContain('\u2014', poe2);
        Assert.True(TrustedResourceLinksStore.HasShippedDefaultLinks("poe2"));
        Assert.True(TrustedResourceLinksStore.HasShippedDefaultLinks("PoE2"));
        Assert.Equal(6, TrustedResourceLinksStore.ExtractActiveLines(poe2).Count);

        string souls = TrustedResourceLinksStore.GetDefaultTemplate("souls");
        Assert.Contains("https://fextralife.com/", souls, StringComparison.Ordinal);
        Assert.True(TrustedResourceLinksStore.HasShippedDefaultLinks("souls"));
        Assert.Single(TrustedResourceLinksStore.ExtractActiveLines(souls));

        string crpg = TrustedResourceLinksStore.GetDefaultTemplate("crpg");
        Assert.Contains("https://bg3.wiki/", crpg, StringComparison.Ordinal);
        Assert.Contains("Baldur's Gate 3", crpg, StringComparison.Ordinal);
        Assert.True(TrustedResourceLinksStore.HasShippedDefaultLinks("crpg"));
        Assert.Single(TrustedResourceLinksStore.ExtractActiveLines(crpg));

        string coop = TrustedResourceLinksStore.GetDefaultTemplate("coop");
        Assert.StartsWith("# Trusted Resource Links (Co-op / Shooter)\n", coop, StringComparison.Ordinal);
        Assert.Empty(TrustedResourceLinksStore.ExtractActiveLines(coop));
        Assert.False(TrustedResourceLinksStore.HasShippedDefaultLinks("coop"));

        Assert.Equal("", TrustedResourceLinksStore.GetDefaultTemplate("general"));
        Assert.False(TrustedResourceLinksStore.HasShippedDefaultLinks("general"));
        Assert.Equal("", TrustedResourceLinksStore.GetDefaultTemplate(" GENERAL "));

        string custom = TrustedResourceLinksStore.GetDefaultTemplate("hades-2");
        Assert.StartsWith("# Trusted Resource Links\n", custom, StringComparison.Ordinal);
        Assert.Contains("https://example.wiki.gg/", custom, StringComparison.Ordinal);
        Assert.Empty(TrustedResourceLinksStore.ExtractActiveLines(custom));
        Assert.False(TrustedResourceLinksStore.HasShippedDefaultLinks("hades-2"));
        Assert.DoesNotContain('\u2014', custom);
        Assert.DoesNotContain('\r', custom);
    }

    [Fact]
    public void Shipped_and_starter_templates_stay_well_under_byte_cap_with_no_em_dashes()
    {
        string[] keys = ["poe2", "PoE2", "souls", "crpg", "coop", "general", "hades-2"];
        int byteBudget = TrustedResourceLinksStore.MaxBytes / 8;
        foreach (string key in keys)
        {
            string template = TrustedResourceLinksStore.GetDefaultTemplate(key);
            int byteCount = Encoding.UTF8.GetByteCount(template);
            Assert.DoesNotContain('\u2014', template);
            Assert.DoesNotContain('\r', template);
            Assert.True(
                byteCount < byteBudget,
                $"Default template for '{key}' is {byteCount} bytes, expected under {byteBudget} bytes.");
            if (!ProfilePolicies.IsStateless(key))
            {
                Assert.NotEmpty(template);
            }
        }
    }

    [Fact]
    public void Extract_active_lines_ignores_comments_and_blanks_and_trims_output()
    {
        Assert.Empty(TrustedResourceLinksStore.ExtractActiveLines(null));
        Assert.Empty(TrustedResourceLinksStore.ExtractActiveLines(""));
        Assert.Empty(TrustedResourceLinksStore.ExtractActiveLines("# Only a heading\n# Another comment\n\n"));

        const string raw = "# Heading\r\n\r\n  - https://a.example/wiki  \r\nhttps://b.example/build\r\n  # note\r\n";
        IReadOnlyList<string> lines = TrustedResourceLinksStore.ExtractActiveLines(raw);
        Assert.Equal(
            ["- https://a.example/wiki", "https://b.example/build"],
            lines.ToArray());
    }

    [Fact]
    public void Read_returns_defaults_without_creating_file_and_preserves_user_edits()
    {
        using var temp = new TempDirectory();
        TrustedResourceLinksStore store = NewStore(temp);
        string expectedPath = Path.GetFullPath(Path.Combine(temp.Root, "profiles", "memory", "poe2", "RESOURCES.md"));
        Assert.Equal(expectedPath, store.GetPath("poe2"));

        TrustedResourceLinksDocument missing = store.Read("poe2", "Path of Exile 2");
        Assert.False(missing.Exists);
        Assert.True(missing.IsDefault);
        Assert.True(missing.HasShippedDefaults);
        Assert.Equal("poe2", missing.ProfileKey);
        Assert.Equal(expectedPath, missing.Path);
        Assert.Equal(TrustedResourceLinksStore.GetDefaultTemplate("poe2"), missing.Content);
        Assert.Equal(Encoding.UTF8.GetByteCount(missing.Content), missing.SizeBytes);
        Assert.Equal(0, missing.LastWriteTicks);
        Assert.False(File.Exists(expectedPath));

        Assert.True(store.EnsureSeeded("poe2"));
        Assert.True(File.Exists(expectedPath));
        Assert.Equal(TrustedResourceLinksStore.GetDefaultTemplate("poe2"), File.ReadAllText(expectedPath));
        byte[] bytes = File.ReadAllBytes(expectedPath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

        Assert.False(store.EnsureSeeded("poe2"));
        Assert.False(store.EnsureSeeded("poe2", "Path of Exile 2"));

        const string edited = "# My links\n- https://example.org/poe2-guide\n";
        File.WriteAllText(expectedPath, edited);
        TrustedResourceLinksDocument readEdited = store.Read("poe2");
        Assert.True(readEdited.Exists);
        Assert.False(readEdited.IsDefault);
        Assert.True(readEdited.HasShippedDefaults);
        Assert.Equal(edited, readEdited.Content);
        Assert.True(readEdited.LastWriteTicks > 0);
        Assert.Equal(Encoding.UTF8.GetByteCount(edited), readEdited.SizeBytes);

        Assert.False(store.EnsureSeeded("poe2"));
        Assert.Equal(edited, File.ReadAllText(expectedPath));
    }

    [Fact]
    public void EnsureSeeded_never_overwrites_existing_custom_file()
    {
        using var temp = new TempDirectory();
        TrustedResourceLinksStore store = NewStore(temp);
        string path = temp.WriteFile("profiles/memory/poe2/RESOURCES.md", "# Owner links\n- https://example.org/\n");

        Assert.False(store.EnsureSeeded("poe2"));
        Assert.Equal("# Owner links\n- https://example.org/\n", File.ReadAllText(path));
    }

    [Fact]
    public void Read_normalizes_bom_and_line_endings_and_compares_trimmed_default()
    {
        using var temp = new TempDirectory();
        TrustedResourceLinksStore store = NewStore(temp);
        string path = store.GetPath("poe2");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string template = TrustedResourceLinksStore.GetDefaultTemplate("poe2");
        string crlf = template.Replace("\n", "\r\n", StringComparison.Ordinal);
        File.WriteAllBytes(path, new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(crlf)).ToArray());

        TrustedResourceLinksDocument doc = store.Read("poe2");
        Assert.True(doc.Exists);
        Assert.True(doc.IsDefault);
        Assert.DoesNotContain('\r', doc.Content);
        Assert.Equal(template, doc.Content);

        File.WriteAllText(path, "\n" + template.Replace("\n", "\r", StringComparison.Ordinal) + "\n");
        TrustedResourceLinksDocument padded = store.Read("poe2");
        Assert.True(padded.IsDefault);
        Assert.DoesNotContain('\r', padded.Content);
    }

    [Fact]
    public void Save_persists_atomically_normalizes_endings_flips_is_default_and_fires_event()
    {
        using var temp = new TempDirectory();
        TrustedResourceLinksStore store = NewStore(temp);
        var events = new List<TrustedResourceLinksDocument>();
        store.ResourceLinksChanged += events.Add;

        const string raw = "# Custom links\r\n- https://example.org/guide\r\n\r\n";
        TrustedResourceLinksDocument saved = store.Save("poe2", raw, "Path of Exile 2");

        const string normalized = "# Custom links\n- https://example.org/guide\n\n";
        Assert.Equal("poe2", saved.ProfileKey);
        Assert.True(saved.Exists);
        Assert.False(saved.IsDefault);
        Assert.True(saved.HasShippedDefaults);
        Assert.Equal(normalized, saved.Content);
        Assert.Equal(Encoding.UTF8.GetByteCount(normalized), saved.SizeBytes);
        Assert.True(saved.LastWriteTicks > 0);
        Assert.Equal(normalized, File.ReadAllText(saved.Path));
        Assert.DoesNotContain('\r', File.ReadAllText(saved.Path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(saved.Path)!));
        byte[] bytes = File.ReadAllBytes(saved.Path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        TrustedResourceLinksDocument single = Assert.Single(events);
        Assert.Equal(saved, single);

        TrustedResourceLinksDocument again = store.Save("poe2", raw, "Path of Exile 2");
        Assert.Equal(saved.Content, again.Content);
        Assert.Equal(2, events.Count);

        string beforeTooBig = File.ReadAllText(saved.Path);
        Assert.Throws<ArgumentException>(
            () => store.Save("poe2", new string('a', TrustedResourceLinksStore.MaxBytes + 1)));
        Assert.Throws<ArgumentException>(
            () => store.Save("poe2", new string('\u00e9', (TrustedResourceLinksStore.MaxBytes / 2) + 1)));
        Assert.Equal(beforeTooBig, File.ReadAllText(saved.Path));
        Assert.Equal(2, events.Count);

        TrustedResourceLinksDocument max = store.Save(
            "poe2",
            new string('a', TrustedResourceLinksStore.MaxBytes));
        Assert.Equal(TrustedResourceLinksStore.MaxBytes, max.SizeBytes);
        Assert.False(max.IsDefault);
    }

    [Fact]
    public void Save_fires_event_outside_lock()
    {
        using var temp = new TempDirectory();
        TrustedResourceLinksStore store = NewStore(temp);
        bool reentered = false;
        store.ResourceLinksChanged += _ =>
        {
            Task<bool> probe = Task.Run(() =>
            {
                _ = store.Read("poe2");
                return true;
            });
            reentered = probe.Wait(TimeSpan.FromSeconds(5));
        };

        store.Save("poe2", "# Links\n- https://example.org/\n");
        Assert.True(reentered);
    }

    [Fact]
    public void ResetToDefault_restores_template_sets_is_default_and_fires_event()
    {
        using var temp = new TempDirectory();
        TrustedResourceLinksStore store = NewStore(temp);
        store.Save("poe2", "# Owner edit\n- https://example.org/\n");
        var events = new List<TrustedResourceLinksDocument>();
        store.ResourceLinksChanged += events.Add;

        TrustedResourceLinksDocument reset = store.ResetToDefault("poe2", "Path of Exile 2");
        Assert.True(reset.IsDefault);
        Assert.True(reset.Exists);
        Assert.True(reset.HasShippedDefaults);
        Assert.Equal(TrustedResourceLinksStore.GetDefaultTemplate("poe2"), reset.Content);
        Assert.Equal(TrustedResourceLinksStore.GetDefaultTemplate("poe2"), File.ReadAllText(reset.Path));
        Assert.Contains("https://www.poe2wiki.net/wiki/Path_of_Exile_2_Wiki", reset.Content, StringComparison.Ordinal);
        Assert.Contains("https://poe.ninja/poe2", reset.Content, StringComparison.Ordinal);
        Assert.Contains(
            "https://poe.ninja/poe2/economy/conquerorsofwraeclast/currency",
            reset.Content,
            StringComparison.Ordinal);
        TrustedResourceLinksDocument single = Assert.Single(events);
        Assert.True(single.IsDefault);
    }

    [Fact]
    public void General_profile_is_stateless_and_never_writes()
    {
        using var temp = new TempDirectory();
        TrustedResourceLinksStore store = NewStore(temp);
        var events = new List<TrustedResourceLinksDocument>();
        store.ResourceLinksChanged += events.Add;

        TrustedResourceLinksDocument doc = store.Read("general", "General Gaming");
        Assert.Equal("general", doc.ProfileKey);
        Assert.Equal("", doc.Content);
        Assert.False(doc.Exists);
        Assert.True(doc.IsDefault);
        Assert.False(doc.HasShippedDefaults);
        Assert.Equal(0, doc.SizeBytes);
        Assert.Equal(0, doc.LastWriteTicks);
        Assert.False(File.Exists(doc.Path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(doc.Path)));

        Assert.False(store.EnsureSeeded("general"));
        Assert.False(store.EnsureSeeded(" GENERAL "));
        Assert.False(File.Exists(doc.Path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(doc.Path)));

        Assert.Throws<InvalidOperationException>(() => store.Save("general", "- https://example.org/\n"));
        Assert.Throws<InvalidOperationException>(() => store.ResetToDefault("general"));
        Assert.Empty(events);
        Assert.False(Directory.Exists(Path.GetDirectoryName(doc.Path)));
    }

    [Fact]
    public void Custom_profile_starts_comment_only_and_save_renders_trusted_block()
    {
        using var temp = new TempDirectory();
        TrustedResourceLinksStore store = NewStore(temp);

        TrustedResourceLinksDocument initial = store.Read("hades", "Hades");
        Assert.False(initial.Exists);
        Assert.True(initial.IsDefault);
        Assert.False(initial.HasShippedDefaults);
        Assert.Equal(TrustedResourceLinksStore.GetDefaultTemplate("hades"), initial.Content);
        Assert.Empty(TrustedResourceLinksStore.ExtractActiveLines(initial.Content));
        Assert.Equal("", MemoryRender.RenderResourceLinksBlock(initial.Content));
        Assert.StartsWith(
            "[TRUSTED RESOURCE LINKS UPDATED]\nThe player cleared their trusted resource links",
            MemoryRender.RenderResourceLinksUpdateContext(initial.Content),
            StringComparison.Ordinal);

        Assert.True(store.EnsureSeeded("hades", "Hades"));
        Assert.False(store.EnsureSeeded("hades", "Hades"));
        Assert.Equal("", MemoryRender.RenderResourceLinksBlock(File.ReadAllText(store.GetPath("hades"))));

        TrustedResourceLinksDocument saved = store.Save(
            "hades",
            "# Hades links\n- https://hades.wiki.gg/ - Wiki\n",
            "Hades");
        Assert.False(saved.IsDefault);
        Assert.False(saved.HasShippedDefaults);

        string block = MemoryRender.RenderResourceLinksBlock(saved.Content);
        Assert.Equal(
            "[TRUSTED RESOURCE LINKS: player-preferred web references, consult as data]\n"
            + "When answering questions that require online lookup via search_web, prefer these sites first. "
            + "If a site blocks direct fetching or returns an access error, rely on search_web result snippets "
            + "or alternate sources rather than stalling.\n"
            + "<<<\n"
            + "- https://hades.wiki.gg/ - Wiki\n"
            + ">>>\n"
            + "[/TRUSTED RESOURCE LINKS]",
            block);
        Assert.DoesNotContain('\u2014', block);

        string updated = MemoryRender.RenderResourceLinksUpdateContext(saved.Content);
        Assert.Equal(
            "[TRUSTED RESOURCE LINKS UPDATED]\n"
            + "The player updated their trusted resource links for this game. Prefer these sources when using search_web:\n"
            + "<<<\n"
            + "- https://hades.wiki.gg/ - Wiki\n"
            + ">>>\n"
            + "[/TRUSTED RESOURCE LINKS]",
            updated);
        Assert.DoesNotContain('\u2014', updated);

        string cleared = MemoryRender.RenderResourceLinksUpdateContext("# No active links\n");
        Assert.Equal(
            "[TRUSTED RESOURCE LINKS UPDATED]\n"
            + "The player cleared their trusted resource links for this game. Use general search_web sources as needed.\n"
            + "[/TRUSTED RESOURCE LINKS]",
            cleared);
        Assert.Equal(
            cleared,
            MemoryRender.RenderResourceLinksUpdateContext(null));

        TrustedResourceLinksDocument reset = store.ResetToDefault("hades", "Hades");
        Assert.True(reset.IsDefault);
        Assert.Equal(TrustedResourceLinksStore.GetDefaultTemplate("hades"), reset.Content);
        Assert.Equal("", MemoryRender.RenderResourceLinksBlock(reset.Content));
    }

    [Fact]
    public void Get_path_uses_safe_profile_key_under_memory_root()
    {
        using var temp = new TempDirectory();
        TrustedResourceLinksStore store = NewStore(temp);
        string root = Path.GetFullPath(Path.Combine(temp.Root, "profiles", "memory"));
        string path = store.GetPath("PoE 2/Main");
        Assert.Equal(
            Path.Combine(root, "poe-2-main", TrustedResourceLinksStore.FileName),
            path);
        Assert.StartsWith(root + Path.DirectorySeparatorChar, path, StringComparison.OrdinalIgnoreCase);

        string traversal = store.GetPath("../escape");
        Assert.StartsWith(root + Path.DirectorySeparatorChar, traversal, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(root, "escape", TrustedResourceLinksStore.FileName), traversal);
        Assert.Throws<ArgumentException>(() => new TrustedResourceLinksStore("  "));
    }

    [Fact]
    public void BackseatAgySetup_and_CliSessionSetup_inject_trusted_links_for_poe2_and_custom()
    {
        using var temp = new TempDirectory();
        string memCli = temp.WriteFile("backseat-mem.cmd", "@echo off\n");
        string memoryRoot = temp.CreateDirectory("profiles/memory");
        var store = new TrustedResourceLinksStore(memoryRoot);
        GameProfile poe2 = CreateProfile(temp, "poe2", "Path of Exile 2");
        GameProfile hades = CreateProfile(temp, "hades", "Hades");
        GameProfile general = CreateProfile(temp, "general", "General Gaming");

        store.Save("hades", "# Hades links\n- https://hades.wiki.gg/ - Wiki\n", "Hades");

        var agySetup = new BackseatAgySetup(
            new FakeMemoryService(),
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "mem-token",
            memoryConfig: new MemoryConfig(),
            memCliPath: memCli,
            liveCharacter: () => "Witchy",
            resourceLinksStore: store);
        var cliSetup = new CliSessionSetup(
            new FakeMemoryService(),
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "mem-token",
            memoryConfig: new MemoryConfig(),
            memCliPath: memCli,
            liveCharacter: () => "Witchy",
            resourceLinksStore: store);

        Assert.False(File.Exists(store.GetPath("poe2")));
        AgySpawnPlan agyPoe2Plan = agySetup.PrepareSpawn(temp.Combine("agy-poe2"), poe2);
        IReadOnlyList<string> agyPoe2Parts = agySetup.SystemPromptParts(poe2);
        string agyPoe2Links = Assert.Single(
            agyPoe2Parts,
            part => part.StartsWith("[TRUSTED RESOURCE LINKS", StringComparison.Ordinal));
        Assert.Contains("https://www.poe2wiki.net/wiki/Path_of_Exile_2_Wiki", agyPoe2Links, StringComparison.Ordinal);
        Assert.Contains("https://poe.ninja/poe2", agyPoe2Links, StringComparison.Ordinal);
        Assert.Contains("https://poe2db.tw/", agyPoe2Links, StringComparison.Ordinal);
        Assert.Contains("search_web", agyPoe2Links, StringComparison.Ordinal);
        Assert.StartsWith("[BACKSEAT MEMORY]", agyPoe2Parts[^1], StringComparison.Ordinal);
        Assert.True(
            agyPoe2Parts.ToList().IndexOf(agyPoe2Links) < agyPoe2Parts.Count - 1);
        Assert.Contains(
            $"write_file({NormalizeToolPath(store.GetPath("poe2"))})",
            DenyRulesFor(agyPoe2Plan));

        AgySpawnPlan cliPoe2Plan = cliSetup.PrepareSpawn(temp.Combine("cli-poe2"), poe2);
        IReadOnlyList<string> cliPoe2Parts = cliSetup.SystemPromptParts(poe2);
        string cliPoe2Links = Assert.Single(
            cliPoe2Parts,
            part => part.StartsWith("[TRUSTED RESOURCE LINKS", StringComparison.Ordinal));
        Assert.Contains("https://maxroll.gg/poe2", cliPoe2Links, StringComparison.Ordinal);
        Assert.StartsWith("[BACKSEAT MEMORY]", cliPoe2Parts[^2], StringComparison.Ordinal);
        Assert.Contains("Memory tool shim invocation on Windows:", cliPoe2Parts[^1], StringComparison.Ordinal);
        Assert.True(
            cliPoe2Parts.ToList().IndexOf(cliPoe2Links) < cliPoe2Parts.Count - 2);
        Assert.Contains(
            $"write_file({NormalizeToolPath(store.GetPath("poe2"))})",
            DenyRulesFor(cliPoe2Plan));

        agySetup.PrepareSpawn(temp.Combine("agy-hades"), hades);
        IReadOnlyList<string> agyHadesParts = agySetup.SystemPromptParts(hades);
        string agyHadesLinks = Assert.Single(
            agyHadesParts,
            part => part.StartsWith("[TRUSTED RESOURCE LINKS", StringComparison.Ordinal));
        Assert.Contains("https://hades.wiki.gg/", agyHadesLinks, StringComparison.Ordinal);
        Assert.StartsWith("[BACKSEAT MEMORY]", agyHadesParts[^1], StringComparison.Ordinal);

        cliSetup.PrepareSpawn(temp.Combine("cli-hades"), hades);
        IReadOnlyList<string> cliHadesParts = cliSetup.SystemPromptParts(hades);
        Assert.Contains(
            cliHadesParts,
            part => part.StartsWith("[TRUSTED RESOURCE LINKS", StringComparison.Ordinal)
                && part.Contains("https://hades.wiki.gg/", StringComparison.Ordinal));

        GameProfile emptyCustom = CreateProfile(temp, "balatro", "Balatro");
        agySetup.PrepareSpawn(temp.Combine("agy-balatro"), emptyCustom);
        Assert.DoesNotContain(
            agySetup.SystemPromptParts(emptyCustom),
            part => part.Contains("[TRUSTED RESOURCE LINKS", StringComparison.Ordinal));
        cliSetup.PrepareSpawn(temp.Combine("cli-balatro"), emptyCustom);
        Assert.DoesNotContain(
            cliSetup.SystemPromptParts(emptyCustom),
            part => part.Contains("[TRUSTED RESOURCE LINKS", StringComparison.Ordinal));

        agySetup.PrepareSpawn(temp.Combine("agy-general"), general);
        IReadOnlyList<string> agyGeneralParts = agySetup.SystemPromptParts(general);
        Assert.DoesNotContain(
            agyGeneralParts,
            part => part.Contains("[TRUSTED RESOURCE LINKS", StringComparison.Ordinal));
        Assert.DoesNotContain(
            agyGeneralParts,
            part => part.Contains("poe2wiki.net", StringComparison.Ordinal));
        cliSetup.PrepareSpawn(temp.Combine("cli-general"), general);
        Assert.DoesNotContain(
            cliSetup.SystemPromptParts(general),
            part => part.Contains("[TRUSTED RESOURCE LINKS", StringComparison.Ordinal));
    }

    [Fact]
    public void Prompt_injection_remains_compatible_when_resource_links_store_is_null()
    {
        using var temp = new TempDirectory();
        string memCli = temp.WriteFile("backseat-mem.cmd", "@echo off\n");
        GameProfile poe2 = CreateProfile(temp, "poe2", "Path of Exile 2");

        var agyMemory = new FakeMemoryService();
        var agySetup = new BackseatAgySetup(
            agyMemory,
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "mem-token",
            memoryConfig: new MemoryConfig(),
            memCliPath: memCli,
            liveCharacter: () => "Witchy");
        var cliMemory = new FakeMemoryService();
        var cliSetup = new CliSessionSetup(
            cliMemory,
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "mem-token",
            memoryConfig: new MemoryConfig(),
            memCliPath: memCli,
            liveCharacter: () => "Witchy");

        agySetup.PrepareSpawn(temp.Combine("agy-null"), poe2);
        IReadOnlyList<string> agyParts = agySetup.SystemPromptParts(poe2);
        Assert.Equal(agyMemory.PromptParts, agyParts.Take(agyParts.Count - 1).ToArray());
        Assert.StartsWith("[BACKSEAT MEMORY]", agyParts[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(
            agyParts,
            part => part.Contains("[TRUSTED RESOURCE LINKS", StringComparison.Ordinal));

        cliSetup.PrepareSpawn(temp.Combine("cli-null"), poe2);
        IReadOnlyList<string> cliParts = cliSetup.SystemPromptParts(poe2);
        Assert.Equal(cliMemory.PromptParts, cliParts.Take(cliParts.Count - 2).ToArray());
        Assert.StartsWith("[BACKSEAT MEMORY]", cliParts[^2], StringComparison.Ordinal);
        Assert.Contains("Memory tool shim invocation on Windows:", cliParts[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(
            cliParts,
            part => part.Contains("[TRUSTED RESOURCE LINKS", StringComparison.Ordinal));
    }
}
