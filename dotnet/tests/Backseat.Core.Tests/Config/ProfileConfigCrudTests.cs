using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Profiles;
using Backseat.Core.Storage;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class ProfileConfigCrudTests
{
    [Fact]
    public void TomlTableData_Remove_removes_value_and_preserves_order()
    {
        var table = new TomlTableData();
        table.Set("a", 1L);
        table.Set("b", 2L);
        table.Set("c", 3L);

        Assert.True(table.Remove("b"));
        Assert.False(table.Remove("b"));
        Assert.False(table.Remove("missing"));
        Assert.Equal(["a", "c"], table.Keys);
        Assert.False(table.ContainsKey("b"));
        Assert.False(table.TryGetValue("b", out _));
        Assert.True(table.TryGetValue("a", out object? aValue));
        Assert.Equal(1L, aValue);
        Assert.True(table.TryGetValue("c", out object? cValue));
        Assert.Equal(3L, cValue);
        Assert.Throws<ArgumentNullException>(() => table.Remove(null!));
    }

    [Fact]
    public void TomlConfigDocument_RemoveTable_removes_exact_table_and_preserves_other_tables_comments_and_order()
    {
        const string original = """
            # top comment
            [audio]
            chimes_enabled = true # audio comment

            [profiles]
            active = "poe2"

            # poe2 table comment
            [profiles.poe2]
            display_name = "Path of Exile 2"
            prompt_file = "profiles/poe2.md"

            [profiles.general]
            display_name = "General Gaming" # keep inline
            prompt_file = "profiles/general.md"

            # footer comment
            """;
        TomlConfigDocument doc = TomlConfigCodec.Parse(original);

        Assert.True(doc.RemoveTable("profiles.poe2"));

        string updated = doc.ToToml();
        Assert.DoesNotContain("[profiles.poe2]", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("Path of Exile 2", updated, StringComparison.Ordinal);
        Assert.Contains("[audio]", updated, StringComparison.Ordinal);
        Assert.Contains("[profiles]", updated, StringComparison.Ordinal);
        Assert.Contains("active = \"poe2\"", updated, StringComparison.Ordinal);
        Assert.Contains("[profiles.general]", updated, StringComparison.Ordinal);
        Assert.Contains("display_name = \"General Gaming\" # keep inline", updated, StringComparison.Ordinal);
        Assert.Contains("# top comment", updated, StringComparison.Ordinal);
        Assert.Contains("# audio comment", updated, StringComparison.Ordinal);
        Assert.Contains("# footer comment", updated, StringComparison.Ordinal);
        Assert.True(updated.IndexOf("[profiles.general]", StringComparison.Ordinal) > updated.IndexOf("[profiles]", StringComparison.Ordinal));

        TomlConfigDocument reparsed = TomlConfigCodec.Parse(updated);
        Assert.Equal(updated, reparsed.ToToml());
        Assert.False(doc.HasTable("profiles.poe2"));
        Assert.True(doc.HasTable("profiles.general"));
        Assert.True(doc.Root.TryGetValue("profiles", out object? profilesValue));
        var profiles = Assert.IsType<TomlTableData>(profilesValue);
        Assert.False(profiles.ContainsKey("poe2"));
        Assert.True(profiles.ContainsKey("general"));
        Assert.True(profiles.TryGetValue("active", out object? activeValue));
        Assert.Equal("poe2", activeValue);

        string beforeMissing = doc.ToToml();
        Assert.False(doc.RemoveTable("profiles.missing"));
        Assert.Equal(beforeMissing, doc.ToToml());
    }

    [Fact]
    public void TomlConfigDocument_RemoveTable_preserves_comment_before_following_table()
    {
        const string original = """
            [profiles]
            active = "poe2"

            # comment-for-a
            [profiles.a]
            display_name = "A"

            # comment-for-b
            [profiles.b]
            display_name = "B"
            """;
        TomlConfigDocument doc = TomlConfigCodec.Parse(original);

        Assert.True(doc.RemoveTable("profiles.a"));

        string updated = doc.ToToml();
        Assert.DoesNotContain("[profiles.a]", updated, StringComparison.Ordinal);
        Assert.Contains("[profiles.b]", updated, StringComparison.Ordinal);
        Assert.Contains("# comment-for-a", updated, StringComparison.Ordinal);
        Assert.Contains("# comment-for-b", updated, StringComparison.Ordinal);
        Assert.True(
            updated.IndexOf("# comment-for-b", StringComparison.Ordinal)
            < updated.IndexOf("[profiles.b]", StringComparison.Ordinal),
            "The following table's leading comment was dropped or moved after its header.");
        Assert.Equal(updated, TomlConfigCodec.Parse(updated).ToToml());
    }

    [Fact]
    public void TomlConfigDocument_RemoveTable_requires_exact_name_match_and_preserves_crlf()
    {
        const string original = "[profiles.poe2]\r\ndisplay_name = \"PoE2\"\r\n\r\n[profiles.poe]\r\ndisplay_name = \"PoE\"\r\n";
        TomlConfigDocument doc = TomlConfigCodec.Parse(original);

        Assert.False(doc.RemoveTable("profiles.po"));
        Assert.True(doc.RemoveTable("profiles.poe2"));

        string updated = doc.ToToml();
        Assert.DoesNotContain("[profiles.poe2]", updated, StringComparison.Ordinal);
        Assert.Contains("[profiles.poe]", updated, StringComparison.Ordinal);
        Assert.Contains("display_name = \"PoE\"", updated, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', updated.Replace("\r\n", string.Empty, StringComparison.Ordinal));
        Assert.True(TomlConfigCodec.Parse(updated).HasTable("profiles.poe"));
    }

    [Fact]
    public async Task AddProfile_writes_relative_forward_slash_paths_preserves_comments_and_roundtrips()
    {
        using var temp = new TempDirectory();
        const string original = """
            # keep top comment
            [profiles]
            active = "poe2"

            [profiles.poe2]
            display_name = "Path of Exile 2" # keep inline comment
            prompt_file = "profiles/poe2.md"
            memory_schema = "poe2"
            """;
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);
        var profile = new GameProfile("souls", "  Souls / Action  ")
        {
            PromptFile = temp.Combine("profiles", "souls.md"),
            GearFile = temp.Combine("profiles", "souls_gear.md"),
            CharacterFile = temp.Combine("profiles", "souls_character.json"),
            HandoffFile = temp.Combine("profiles", "souls_handoff.md"),
            WhisperPrompt = "  boss, weapon  ",
            SystemPrompt = "   ",
            MemorySchema = "generic",
        };

        await service.AddProfileAsync(profile);

        Assert.Equal(Path.GetFullPath(path), service.ConfigPath);
        string updated = File.ReadAllText(path);
        Assert.Contains("# keep top comment", updated, StringComparison.Ordinal);
        Assert.Contains("# keep inline comment", updated, StringComparison.Ordinal);
        Assert.Contains("[profiles.souls]", updated, StringComparison.Ordinal);
        Assert.Contains("display_name = \"Souls / Action\"", updated, StringComparison.Ordinal);
        Assert.Contains("prompt_file = \"profiles/souls.md\"", updated, StringComparison.Ordinal);
        Assert.Contains("gear_file = \"profiles/souls_gear.md\"", updated, StringComparison.Ordinal);
        Assert.Contains("character_file = \"profiles/souls_character.json\"", updated, StringComparison.Ordinal);
        Assert.Contains("handoff_file = \"profiles/souls_handoff.md\"", updated, StringComparison.Ordinal);
        Assert.Contains("memory_schema = \"generic\"", updated, StringComparison.Ordinal);
        Assert.Contains("whisper_prompt = \"boss, weapon\"", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("system_prompt", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("\\\\", updated, StringComparison.Ordinal);
        Assert.DoesNotContain(temp.Root.Replace('\\', '/'), updated, StringComparison.Ordinal);
        Assert.DoesNotContain("C:", updated, StringComparison.OrdinalIgnoreCase);

        Assert.Same(profile, cfg.Profiles["souls"]);
        Assert.Equal("souls", profile.Key);
        Assert.Equal("Souls / Action", profile.DisplayName);
        Assert.Equal("boss, weapon", profile.WhisperPrompt);
        Assert.Equal("", profile.SystemPrompt);

        AppConfig reloaded = new ConfigLoader().Load(path);
        GameProfile loaded = reloaded.Profiles["souls"];
        Assert.Equal(profile.Key, loaded.Key);
        Assert.Equal(profile.DisplayName, loaded.DisplayName);
        Assert.Equal(profile.MemorySchema, loaded.MemorySchema);
        Assert.Equal(profile.PromptFile, loaded.PromptFile);
        Assert.Equal(profile.GearFile, loaded.GearFile);
        Assert.Equal(profile.CharacterFile, loaded.CharacterFile);
        Assert.Equal(profile.HandoffFile, loaded.HandoffFile);
        Assert.Equal(profile.WhisperPrompt, loaded.WhisperPrompt);
        Assert.Equal("", loaded.SystemPrompt);
    }

    [Fact]
    public async Task AddProfile_preserves_comments_and_ensures_profiles_active_when_missing()
    {
        using var temp = new TempDirectory();
        const string original = """
            # keep comment
            [profiles.poe2]
            display_name = "Path of Exile 2"
            prompt_file = "profiles/poe2.md"
            memory_schema = "poe2"
            """;
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        Assert.Equal("poe2", cfg.ActiveProfileKey);
        var service = new ConfigService(path, cfg);
        var profile = new GameProfile("general", "General Gaming")
        {
            PromptFile = temp.Combine("profiles", "general.md"),
            CharacterFile = temp.Combine("profiles", "general_character.json"),
            HandoffFile = temp.Combine("profiles", "general_handoff.md"),
            MemorySchema = "generic",
        };

        await service.AddProfileAsync(profile);

        string updated = File.ReadAllText(path);
        Assert.Contains("# keep comment", updated, StringComparison.Ordinal);
        Assert.Contains("active = \"poe2\"", updated, StringComparison.Ordinal);
        Assert.Contains("[profiles.general]", updated, StringComparison.Ordinal);
        TomlConfigDocument doc = TomlConfigCodec.Parse(updated);
        Assert.True(doc.Root.TryGetValue("profiles", out object? profilesValue));
        var profilesTable = Assert.IsType<TomlTableData>(profilesValue);
        Assert.True(profilesTable.TryGetValue("active", out object? activeValue));
        Assert.Equal("poe2", activeValue);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal(["poe2", "general"], reloaded.Profiles.Keys.ToArray());
        Assert.Equal("poe2", reloaded.ActiveProfileKey);
    }

    [Fact]
    public async Task AddProfile_from_missing_file_creates_profiles_active_and_table()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("config.toml");
        var cfg = new AppConfig();
        var service = new ConfigService(path, cfg);
        var profile = new GameProfile("solo", "Solo")
        {
            PromptFile = temp.Combine("profiles", "solo.md"),
            CharacterFile = temp.Combine("profiles", "solo_character.json"),
            HandoffFile = temp.Combine("profiles", "solo_handoff.md"),
            MemorySchema = "generic",
        };

        await service.AddProfileAsync(profile);

        Assert.True(File.Exists(path));
        string text = File.ReadAllText(path);
        Assert.Contains("[profiles]", text, StringComparison.Ordinal);
        Assert.Contains("active = \"poe2\"", text, StringComparison.Ordinal);
        Assert.Contains("[profiles.solo]", text, StringComparison.Ordinal);
        Assert.Contains("prompt_file = \"profiles/solo.md\"", text, StringComparison.Ordinal);
        TomlConfigDocument doc = TomlConfigCodec.Parse(text);
        Assert.True(doc.HasTable("profiles"));
        Assert.True(doc.HasTable("profiles.solo"));
        Assert.Same(profile, cfg.Profiles["solo"]);
    }

    [Fact]
    public async Task AddProfile_accepts_inline_system_prompt_without_prompt_file()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[profiles]\nactive = \"poe2\"\n\n[profiles.poe2]\ndisplay_name = \"PoE2\"\nprompt_file = \"profiles/poe2.md\"\nmemory_schema = \"poe2\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);
        var profile = new GameProfile("inline", "Inline")
        {
            SystemPrompt = "  Inline system prompt  ",
            CharacterFile = temp.Combine("profiles", "inline_character.json"),
            HandoffFile = temp.Combine("profiles", "inline_handoff.md"),
            MemorySchema = "generic",
        };

        await service.AddProfileAsync(profile);

        string text = File.ReadAllText(path);
        Assert.Contains("system_prompt = \"Inline system prompt\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("prompt_file = \"\"", text, StringComparison.Ordinal);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("Inline system prompt", reloaded.Profiles["inline"].SystemPrompt);
        Assert.Equal("", reloaded.Profiles["inline"].PromptFile);
    }

    [Fact]
    public async Task AddProfile_rejects_invalid_profile_fields_without_changing_disk_or_memory()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "# keep\n[profiles]\nactive = \"poe2\"\n\n[profiles.poe2]\ndisplay_name = \"PoE2\"\nprompt_file = \"profiles/poe2.md\"\nmemory_schema = \"poe2\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);
        string original = File.ReadAllText(path);
        string promptPath = temp.Combine("profiles", "new.md");

        await Assert.ThrowsAsync<ArgumentNullException>(() => service.AddProfileAsync(null!));

        var invalidCases = new (string Name, GameProfile Profile, string ExpectedMessage)[]
        {
            ("bad key", new GameProfile("Bad Key", "Display") { PromptFile = promptPath, MemorySchema = "generic" }, "Profile key must start with a lowercase letter or digit and use only lowercase letters, digits, - or _ (max 32 characters)."),
            ("reserved", new GameProfile("con", "Display") { PromptFile = promptPath, MemorySchema = "generic" }, "Profile key is a reserved Windows device name."),
            ("duplicate", new GameProfile("poe2", "Display") { PromptFile = promptPath, MemorySchema = "generic" }, "A profile with key 'poe2' already exists."),
            ("empty display", new GameProfile("new", "   ") { PromptFile = promptPath, MemorySchema = "generic" }, "Profile display name is required."),
            ("long display", new GameProfile("new", new string('d', 61)) { PromptFile = promptPath, MemorySchema = "generic" }, "Profile display name must be 60 characters or fewer."),
            ("control display", new GameProfile("new", "Bad\u0001Name") { PromptFile = promptPath, MemorySchema = "generic" }, "Profile display name cannot contain control characters."),
            ("bad schema", new GameProfile("new", "Display") { PromptFile = promptPath, MemorySchema = "other" }, "Profile memory schema must be 'generic' or 'poe2'."),
            ("no prompt", new GameProfile("new", "Display") { PromptFile = "", SystemPrompt = "", MemorySchema = "generic" }, "Profile prompt is required."),
        };

        foreach ((string name, GameProfile profile, string expectedMessage) in invalidCases)
        {
            ProfileValidationException ex = await Assert.ThrowsAsync<ProfileValidationException>(
                () => service.AddProfileAsync(profile));
            Assert.True(expectedMessage == ex.Message, $"{name}: expected '{expectedMessage}' got '{ex.Message}'");
            Assert.Equal(original, File.ReadAllText(path));
            Assert.Equal(["poe2"], cfg.Profiles.Keys.ToArray());
        }
    }

    [Fact]
    public async Task AddProfile_write_failure_leaves_file_and_memory_unchanged()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[profiles]\nactive = \"poe2\"\n\n[profiles.poe2]\ndisplay_name = \"PoE2\"\nprompt_file = \"profiles/poe2.md\"\nmemory_schema = \"poe2\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        string original = File.ReadAllText(path);
        var store = new ConditionalFileStore { FailWhen = p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase) };
        var service = new ConfigService(path, cfg, store);
        var profile = new GameProfile("souls", "Souls")
        {
            PromptFile = temp.Combine("profiles", "souls.md"),
            CharacterFile = temp.Combine("profiles", "souls_character.json"),
            HandoffFile = temp.Combine("profiles", "souls_handoff.md"),
            MemorySchema = "generic",
        };

        await Assert.ThrowsAsync<IOException>(() => service.AddProfileAsync(profile));

        Assert.Equal(original, File.ReadAllText(path));
        Assert.Equal(["poe2"], cfg.Profiles.Keys.ToArray());
        Assert.Equal(1, store.CallCount);
    }

    [Fact]
    public async Task UpdateProfileDisplayName_writes_comments_mutates_after_success_and_rejects_bad_input()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "# top\n[profiles]\nactive = \"poe2\"\n\n[profiles.poe2]\ndisplay_name = \"Old Name\"\nprompt_file = \"profiles/poe2.md\" # inline\nmemory_schema = \"poe2\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        await service.UpdateProfileDisplayNameAsync("poe2", "  New Name  ");

        string updated = File.ReadAllText(path);
        Assert.Contains("display_name = \"New Name\"", updated, StringComparison.Ordinal);
        Assert.Contains("# top", updated, StringComparison.Ordinal);
        Assert.Contains("# inline", updated, StringComparison.Ordinal);
        Assert.Equal("New Name", cfg.Profiles["poe2"].DisplayName);
        Assert.Equal("New Name", new ConfigLoader().Load(path).Profiles["poe2"].DisplayName);

        string before = File.ReadAllText(path);
        ProfileValidationException unknown = await Assert.ThrowsAsync<ProfileValidationException>(
            () => service.UpdateProfileDisplayNameAsync("missing", "Name"));
        Assert.Equal("Unknown profile: 'missing'", unknown.Message);
        await Assert.ThrowsAsync<ProfileValidationException>(
            () => service.UpdateProfileDisplayNameAsync("poe2", " "));
        await Assert.ThrowsAsync<ProfileValidationException>(
            () => service.UpdateProfileDisplayNameAsync("poe2", new string('n', 61)));
        Assert.Equal(before, File.ReadAllText(path));
        Assert.Equal("New Name", cfg.Profiles["poe2"].DisplayName);

        var store = new ConditionalFileStore { FailWhen = p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase) };
        var failing = new ConfigService(path, cfg, store);
        await Assert.ThrowsAsync<IOException>(() => failing.UpdateProfileDisplayNameAsync("poe2", "Will Fail"));
        Assert.Equal("New Name", cfg.Profiles["poe2"].DisplayName);
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public async Task RemoveProfile_removes_table_writes_active_and_preserves_other_content()
    {
        using var temp = new TempDirectory();
        const string original = """
            # keep top comment
            [profiles]
            active = "poe2"

            [profiles.poe2]
            display_name = "Path of Exile 2"
            prompt_file = "profiles/poe2.md"
            memory_schema = "poe2"

            [profiles.general]
            display_name = "General Gaming" # keep general
            prompt_file = "profiles/general.md"
            memory_schema = "generic"

            [profiles.extra]
            display_name = "Extra"
            prompt_file = "profiles/extra.md"
            memory_schema = "generic"
            """;
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        await service.RemoveProfileAsync("general", "poe2");

        string updated = File.ReadAllText(path);
        Assert.DoesNotContain("[profiles.general]", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("General Gaming", updated, StringComparison.Ordinal);
        Assert.Contains("[profiles.poe2]", updated, StringComparison.Ordinal);
        Assert.Contains("[profiles.extra]", updated, StringComparison.Ordinal);
        Assert.Contains("# keep top comment", updated, StringComparison.Ordinal);
        Assert.Contains("active = \"poe2\"", updated, StringComparison.Ordinal);
        Assert.False(cfg.Profiles.ContainsKey("general"));
        Assert.Equal(["poe2", "extra"], cfg.Profiles.Keys.ToArray());
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal(["poe2", "extra"], reloaded.Profiles.Keys.ToArray());
        Assert.Equal("poe2", reloaded.ActiveProfileKey);

        await service.RemoveProfileAsync("poe2", "extra");

        string afterActiveRemoval = File.ReadAllText(path);
        Assert.DoesNotContain("[profiles.poe2]", afterActiveRemoval, StringComparison.Ordinal);
        Assert.Contains("active = \"extra\"", afterActiveRemoval, StringComparison.Ordinal);
        Assert.Equal(["extra"], cfg.Profiles.Keys.ToArray());
        Assert.Equal("extra", cfg.ActiveProfileKey);
        AppConfig reloadedActive = new ConfigLoader().Load(path);
        Assert.Equal(["extra"], reloadedActive.Profiles.Keys.ToArray());
        Assert.Equal("extra", reloadedActive.ActiveProfileKey);
    }

    [Fact]
    public async Task RemoveProfile_validates_last_profile_next_active_and_unknown_key()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[profiles]\nactive = \"poe2\"\n\n[profiles.poe2]\ndisplay_name = \"PoE2\"\nprompt_file = \"profiles/poe2.md\"\nmemory_schema = \"poe2\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);
        string original = File.ReadAllText(path);

        ProfileValidationException last = await Assert.ThrowsAsync<ProfileValidationException>(
            () => service.RemoveProfileAsync("poe2", "other"));
        Assert.Equal("At least one profile must remain.", last.Message);

        ProfileValidationException unknown = await Assert.ThrowsAsync<ProfileValidationException>(
            () => service.RemoveProfileAsync("missing", "poe2"));
        Assert.Equal("Unknown profile: 'missing'", unknown.Message);
        Assert.Equal(original, File.ReadAllText(path));
        Assert.Equal(["poe2"], cfg.Profiles.Keys.ToArray());

        await service.AddProfileAsync(new GameProfile("general", "General")
        {
            PromptFile = temp.Combine("profiles", "general.md"),
            CharacterFile = temp.Combine("profiles", "general_character.json"),
            HandoffFile = temp.Combine("profiles", "general_handoff.md"),
            MemorySchema = "generic",
        });
        string beforeInvalidNext = File.ReadAllText(path);

        foreach (string nextKey in new[] { "", "   ", "general-bad" })
        {
            ProfileValidationException next = await Assert.ThrowsAsync<ProfileValidationException>(
                () => service.RemoveProfileAsync("general", nextKey));
            Assert.Equal("Next active profile must be an existing profile.", next.Message);
        }

        ProfileValidationException same = await Assert.ThrowsAsync<ProfileValidationException>(
            () => service.RemoveProfileAsync("general", "general"));
        Assert.Equal("Next active profile must be an existing profile.", same.Message);
        Assert.Equal(beforeInvalidNext, File.ReadAllText(path));
        Assert.True(cfg.Profiles.ContainsKey("general"));
    }

    [Fact]
    public async Task RemoveProfile_write_failure_leaves_memory_and_file_unchanged()
    {
        using var temp = new TempDirectory();
        const string original = "[profiles]\nactive = \"poe2\"\n\n[profiles.poe2]\ndisplay_name = \"PoE2\"\nprompt_file = \"profiles/poe2.md\"\nmemory_schema = \"poe2\"\n\n[profiles.general]\ndisplay_name = \"General\"\nprompt_file = \"profiles/general.md\"\nmemory_schema = \"generic\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var store = new ConditionalFileStore { FailWhen = p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase) };
        var service = new ConfigService(path, cfg, store);

        await Assert.ThrowsAsync<IOException>(() => service.RemoveProfileAsync("general", "poe2"));

        Assert.Equal(original, File.ReadAllText(path));
        Assert.Equal(["poe2", "general"], cfg.Profiles.Keys.ToArray());
        Assert.Equal("poe2", cfg.ActiveProfileKey);
    }

    private sealed class ConditionalFileStore : IAtomicFileStore
    {
        private readonly AtomicFileStore _inner = new();

        public Func<string, bool> FailWhen { get; set; } = static _ => false;

        public int CallCount { get; private set; }

        public void WriteText(string path, string content)
        {
            CallCount++;
            if (FailWhen(path))
            {
                throw new IOException("simulated write failure");
            }

            _inner.WriteText(path, content);
        }
    }
}
