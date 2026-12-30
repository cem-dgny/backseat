using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Memory;
using Backseat.Core.Profiles;
using Backseat.Core.Storage;
using Backseat.Core.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.Profiles;

public sealed class ProfileManagerServiceTests
{
    private const string DefaultConfig = """
        # keep this comment
        [profiles]
        active = "poe2"

        [profiles.poe2]
        display_name = "Path of Exile 2"
        prompt_file = "profiles/poe2.md"
        gear_file = "profiles/poe2_gear.md"
        character_file = "profiles/poe2_character.json"
        handoff_file = "profiles/poe2_handoff.md"
        memory_schema = "poe2"

        [profiles.general]
        display_name = "General Gaming"
        prompt_file = "profiles/general.md"
        character_file = "profiles/general_character.json"
        handoff_file = "profiles/general_handoff.md"
        memory_schema = "generic"
        """;

    private const string ThreeProfileConfig = """
        # keep this comment
        [profiles]
        active = "poe2"

        [profiles.poe2]
        display_name = "Path of Exile 2"
        prompt_file = "profiles/poe2.md"
        gear_file = "profiles/poe2_gear.md"
        character_file = "profiles/poe2_character.json"
        handoff_file = "profiles/poe2_handoff.md"
        memory_schema = "poe2"
        whisper_prompt = "PoE2, Exalted Orb"

        [profiles.general]
        display_name = "General Gaming"
        prompt_file = "profiles/general.md"
        character_file = "profiles/general_character.json"
        handoff_file = "profiles/general_handoff.md"
        memory_schema = "generic"

        [profiles.extra]
        display_name = "Extra Profile"
        prompt_file = "profiles/extra.md"
        character_file = "profiles/extra_character.json"
        handoff_file = "profiles/extra_handoff.md"
        memory_schema = "generic"
        """;

    private sealed class ProfileHarness : IDisposable
    {
        public ProfileHarness(
            string? configText = null,
            PredicateFileStore? fileStore = null,
            bool memory = false,
            ILogger? logger = null)
        {
            Temp = new TempDirectory();
            Temp.CreateDirectory("profiles");
            Temp.WriteFile("profiles/poe2.md", "# Path of Exile 2\n## Act 1\n- Goal\n");
            Temp.WriteFile("profiles/general.md", "# General\n## Voice & Response Style\n- Short\n");
            Temp.WriteFile("profiles/extra.md", "# Extra\n- Goal\n");
            ConfigPath = Temp.WriteFile("config.toml", configText ?? DefaultConfig);
            Config = new ConfigLoader().Load(ConfigPath);
            Store = fileStore ?? new PredicateFileStore();
            ConfigStore = new ConfigService(ConfigPath, Config, Store);
            Orchestrator = new RecordingOrchestrator(Config);
            Memory = memory ? new MemoryService(Config, acquireLock: false) : null;
            Manager = new ProfileManagerService(
                ConfigStore,
                Orchestrator,
                Temp.Root,
                Memory,
                Guides,
                Sink,
                Store,
                logger);
        }

        public TempDirectory Temp { get; }

        public string ConfigPath { get; }

        public AppConfig Config { get; }

        public PredicateFileStore Store { get; }

        public ConfigService ConfigStore { get; }

        public RecordingOrchestrator Orchestrator { get; }

        public RecordingGuides Guides { get; } = new();

        public RecordingSink Sink { get; } = new();

        public MemoryService? Memory { get; }

        public ProfileManagerService Manager { get; }

        public string PromptPath(string key) => Temp.Combine("profiles", $"{key}.md");

        public void Dispose()
        {
            Manager.Dispose();
            Memory?.Dispose();
            Temp.Dispose();
        }
    }

    [Fact]
    public void List_returns_profiles_in_config_order_with_active_flag_and_schema_labels()
    {
        using var h = new ProfileHarness();

        IReadOnlyList<ProfileRecord> profiles = h.Manager.List();

        Assert.Equal(["poe2", "general"], profiles.Select(p => p.Key).ToArray());
        Assert.Equal("Path of Exile 2", profiles[0].DisplayName);
        Assert.Equal("poe2", profiles[0].MemorySchema);
        Assert.Equal("PoE2", profiles[0].SchemaLabel);
        Assert.True(profiles[0].IsActive);
        Assert.Equal(h.Config.Profiles["poe2"].PromptFile, profiles[0].PromptFile);
        Assert.Equal(h.Config.Profiles["poe2"].GearFile, profiles[0].GearFile);
        Assert.Equal("general", profiles[1].Key);
        Assert.Equal("Generic", profiles[1].SchemaLabel);
        Assert.False(profiles[1].IsActive);
        Assert.Equal(5, h.Manager.Templates.Count);
    }

    [Theory]
    [InlineData("abc", null)]
    [InlineData("a1", null)]
    [InlineData("a_b-c9", null)]
    [InlineData("abcdefghijklmnopqrstuvwxyz012345", null)]
    [InlineData("  fresh  ", null)]
    [InlineData("", "Profile key is required.")]
    [InlineData("   ", "Profile key is required.")]
    [InlineData(null, "Profile key is required.")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456", "Profile key must start with a lowercase letter or digit and use only lowercase letters, digits, - or _ (max 32 characters).")]
    [InlineData("Abc", "Profile key must start with a lowercase letter or digit and use only lowercase letters, digits, - or _ (max 32 characters).")]
    [InlineData("-abc", "Profile key must start with a lowercase letter or digit and use only lowercase letters, digits, - or _ (max 32 characters).")]
    [InlineData("_abc", "Profile key must start with a lowercase letter or digit and use only lowercase letters, digits, - or _ (max 32 characters).")]
    [InlineData("bad.key", "Profile key must start with a lowercase letter or digit and use only lowercase letters, digits, - or _ (max 32 characters).")]
    [InlineData("bad key", "Profile key must start with a lowercase letter or digit and use only lowercase letters, digits, - or _ (max 32 characters).")]
    [InlineData("con", "Profile key is a reserved Windows device name.")]
    [InlineData("CON", "Profile key must start with a lowercase letter or digit and use only lowercase letters, digits, - or _ (max 32 characters).")]
    [InlineData("nul", "Profile key is a reserved Windows device name.")]
    [InlineData("com1", "Profile key is a reserved Windows device name.")]
    [InlineData("lpt9", "Profile key is a reserved Windows device name.")]
    [InlineData("poe2", "A profile with key 'poe2' already exists.")]
    public void ValidateKey_enforces_shape_reserved_names_and_uniqueness(string? key, string? expectedError)
    {
        using var h = new ProfileHarness();

        Assert.Equal(expectedError, h.Manager.ValidateKey(key));
    }

    [Fact]
    public void ValidateKey_supports_case_insensitive_uniqueness_and_ignore_existing_key()
    {
        using var h = new ProfileHarness();

        Assert.Equal("A profile with key 'poe2' already exists.", h.Manager.ValidateKey("poe2"));
        Assert.Null(h.Manager.ValidateKey("poe2", ignoreExistingKey: "poe2"));
        Assert.Null(h.Manager.ValidateKey("poe2", ignoreExistingKey: " POE2 "));
        Assert.Equal("A profile with key 'poe2' already exists.", h.Manager.ValidateKey("poe2", ignoreExistingKey: "general"));
        Assert.Equal(
            "Profile key must start with a lowercase letter or digit and use only lowercase letters, digits, - or _ (max 32 characters).",
            h.Manager.ValidateKey("General", ignoreExistingKey: "general"));
        Assert.Equal("A profile with key 'general' already exists.", h.Manager.ValidateKey(" general "));
    }

    [Theory]
    [InlineData("Path of Exile 2", "path-of-exile-2")]
    [InlineData("Café Build!", "cafe-build")]
    [InlineData("  ", "profile")]
    [InlineData("!!!", "profile")]
    [InlineData("CON", "profile")]
    [InlineData("nul", "profile")]
    [InlineData("poe2", "poe2-2")]
    [InlineData("general", "general-2")]
    public void SuggestKey_normalizes_names_and_avoids_reserved_and_duplicate_keys(string displayName, string expected)
    {
        using var h = new ProfileHarness();

        Assert.Equal(expected, h.Manager.SuggestKey(displayName));
    }

    [Fact]
    public void SuggestKey_truncates_long_names_and_stays_unique_under_collision()
    {
        using var h = new ProfileHarness();
        string longName = new('a', 50);

        string first = h.Manager.SuggestKey(longName);
        Assert.Equal(32, first.Length);
        Assert.Equal(new string('a', 32), first);
        Assert.Null(h.Manager.ValidateKey(first));

        h.Config.Profiles[first] = new GameProfile(first, "Taken");
        string second = h.Manager.SuggestKey(longName);
        Assert.NotEqual(first, second);
        Assert.True(second.Length <= 32);
        Assert.Null(h.Manager.ValidateKey(second));
        Assert.StartsWith("a", second, StringComparison.Ordinal);
        Assert.EndsWith("-2", second, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", second, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadPrompt_returns_content_for_existing_and_empty_for_missing_file_and_maps_errors()
    {
        using var h = new ProfileHarness();

        ProfilePromptSnapshot snapshot = await h.Manager.ReadPromptAsync("poe2");
        Assert.Equal("poe2", snapshot.Key);
        Assert.Equal("Path of Exile 2", snapshot.DisplayName);
        Assert.Equal(h.Config.Profiles["poe2"].PromptFile, snapshot.PromptFile);
        Assert.Equal("# Path of Exile 2\n## Act 1\n- Goal\n", snapshot.Content);

        File.Delete(h.Temp.Combine("profiles", "general.md"));
        ProfilePromptSnapshot missing = await h.Manager.ReadPromptAsync("general");
        Assert.Equal("", missing.Content);

        await Assert.ThrowsAsync<ProfileValidationException>(() => h.Manager.ReadPromptAsync("missing"));

        File.WriteAllBytes(h.Temp.Combine("profiles", "general.md"), [0xFF, 0xFE, 0xFD]);
        ProfileValidationException invalidUtf8 = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.ReadPromptAsync("general"));
        Assert.StartsWith("Could not read profile prompt:", invalidUtf8.Message, StringComparison.Ordinal);

        h.Config.Profiles["general"].PromptFile = h.Temp.Combine("profiles", "gone.md");
        File.WriteAllBytes(h.Temp.Combine("profiles", "general.md"), Encoding.UTF8.GetBytes("valid"));
        string outside = Path.Combine(Path.GetDirectoryName(h.Temp.Root)!, "outside-" + Guid.NewGuid().ToString("N") + ".md");
        h.Config.Profiles["general"].PromptFile = outside;
        ProfileValidationException escape = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.ReadPromptAsync("general"));
        Assert.Equal("Profile path is outside the workspace", escape.Message);
    }

    [Fact]
    public async Task ReadPrompt_rejects_blank_prompt_file_path()
    {
        using var h = new ProfileHarness();
        h.Config.Profiles["general"].PromptFile = "";

        ProfileValidationException ex = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.ReadPromptAsync("general"));

        Assert.Equal("Profile has no prompt_file configured", ex.Message);
    }

    [Fact]
    public async Task Create_with_template_writes_utf8_no_bom_prompt_and_relative_toml_and_roundtrips()
    {
        using var h = new ProfileHarness();
        string beforeConfig = File.ReadAllText(h.ConfigPath);

        ProfileRecord record = await h.Manager.CreateAsync(new ProfileCreateRequest
        {
            DisplayName = "  Souls Run  ",
            Key = "souls-run",
            TemplateId = "souls",
            PromptContent = "",
            MemorySchema = "",
            Activate = false,
        });

        Assert.Equal("souls-run", record.Key);
        Assert.Equal("Souls Run", record.DisplayName);
        Assert.Equal("generic", record.MemorySchema);
        Assert.Equal("Generic", record.SchemaLabel);
        Assert.Equal(h.PromptPath("souls-run"), record.PromptFile);
        Assert.Equal("", record.GearFile);
        Assert.False(record.IsActive);

        string promptPath = h.PromptPath("souls-run");
        Assert.True(File.Exists(promptPath));
        byte[] bytes = File.ReadAllBytes(promptPath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal(ProfileTemplateCatalog.Find("souls")!.StarterPrompt, Encoding.UTF8.GetString(bytes));

        string updated = File.ReadAllText(h.ConfigPath);
        Assert.Contains("# keep this comment", updated, StringComparison.Ordinal);
        Assert.Contains("[profiles.souls-run]", updated, StringComparison.Ordinal);
        Assert.Contains("display_name = \"Souls Run\"", updated, StringComparison.Ordinal);
        Assert.Contains("prompt_file = \"profiles/souls-run.md\"", updated, StringComparison.Ordinal);
        Assert.Contains("memory_schema = \"generic\"", updated, StringComparison.Ordinal);
        Assert.Contains("whisper_prompt = \"boss, build, weapon, parry, dodge, stamina, posture, upgrade, shortcut, phase\"", updated, StringComparison.Ordinal);
        TomlConfigDocument parsedConfig = TomlConfigCodec.Parse(updated);
        Assert.DoesNotContain("gear_file", parsedConfig.Keys("profiles.souls-run"));
        Assert.Contains("prompt_file", parsedConfig.Keys("profiles.souls-run"));
        Assert.DoesNotContain(h.Temp.Root.Replace('\\', '/'), updated, StringComparison.Ordinal);
        Assert.Contains("profiles/poe2.md", beforeConfig, StringComparison.Ordinal);

        GameProfile stored = h.Config.Profiles["souls-run"];
        AppConfig reloaded = new ConfigLoader().Load(h.ConfigPath);
        GameProfile loaded = reloaded.Profiles["souls-run"];
        Assert.Equal(stored.Key, loaded.Key);
        Assert.Equal(stored.DisplayName, loaded.DisplayName);
        Assert.Equal(stored.MemorySchema, loaded.MemorySchema);
        Assert.Equal(stored.PromptFile, loaded.PromptFile);
        Assert.Equal(stored.GearFile, loaded.GearFile);
        Assert.Equal(stored.CharacterFile, loaded.CharacterFile);
        Assert.Equal(stored.HandoffFile, loaded.HandoffFile);
        Assert.Equal(stored.WhisperPrompt, loaded.WhisperPrompt);
        Assert.Equal("", loaded.SystemPrompt);
        Assert.True(File.Exists(stored.CharacterFile) == false);

        Assert.Empty(h.Orchestrator.SwitchCalls);
        Assert.Single(h.Sink.ProfilesUpdates);
        Assert.Contains(h.Sink.ProfilesUpdates[0], summary => summary.Key == "souls-run");
    }

    [Fact]
    public async Task Create_with_poe2_template_sets_schema_gear_path_and_custom_prompt()
    {
        using var h = new ProfileHarness();

        ProfileRecord record = await h.Manager.CreateAsync(new ProfileCreateRequest
        {
            DisplayName = "PoE2 Run",
            Key = "poe2-run",
            TemplateId = "poe2",
            PromptContent = "# Custom prompt\n",
        });

        Assert.Equal("poe2", record.MemorySchema);
        Assert.Equal("PoE2", record.SchemaLabel);
        Assert.Equal(h.Temp.Combine("profiles", "poe2-run_gear.md"), record.GearFile);
        Assert.Equal("# Custom prompt\n", await File.ReadAllTextAsync(record.PromptFile));
        GameProfile stored = h.Config.Profiles["poe2-run"];
        Assert.Equal(h.Temp.Combine("profiles", "poe2-run_gear.md"), stored.GearFile);
        Assert.Equal(h.Temp.Combine("profiles", "poe2-run_character.json"), stored.CharacterFile);
        Assert.Equal(h.Temp.Combine("profiles", "poe2-run_handoff.md"), stored.HandoffFile);
        Assert.Equal(ProfileTemplateCatalog.Find("poe2")!.WhisperPrompt, stored.WhisperPrompt);
        string text = File.ReadAllText(h.ConfigPath);
        Assert.Contains("gear_file = \"profiles/poe2-run_gear.md\"", text, StringComparison.Ordinal);
        Assert.Contains("character_file = \"profiles/poe2-run_character.json\"", text, StringComparison.Ordinal);
        Assert.Contains("handoff_file = \"profiles/poe2-run_handoff.md\"", text, StringComparison.Ordinal);
        Assert.Contains("memory_schema = \"poe2\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_with_blank_template_defaults_to_general_template()
    {
        using var h = new ProfileHarness();

        ProfileRecord record = await h.Manager.CreateAsync(new ProfileCreateRequest
        {
            DisplayName = "Default Game",
            Key = "default-game",
            TemplateId = "   ",
        });

        Assert.Equal("generic", record.MemorySchema);
        Assert.Equal(
            ProfileTemplateCatalog.Find("general")!.StarterPrompt,
            await File.ReadAllTextAsync(record.PromptFile));
        Assert.Equal(ProfileTemplateCatalog.Find("general")!.WhisperPrompt, h.Config.Profiles["default-game"].WhisperPrompt);
    }

    [Fact]
    public async Task Create_activate_switches_profile_and_switch_failure_leaves_created_profile_and_emits()
    {
        using var h = new ProfileHarness();

        ProfileRecord activated = await h.Manager.CreateAsync(new ProfileCreateRequest
        {
            DisplayName = "Activated",
            Key = "activated",
            TemplateId = "general",
            Activate = true,
        });

        Assert.True(activated.IsActive);
        Assert.Equal(["activated"], h.Orchestrator.SwitchCalls);
        Assert.Equal("activated", h.Config.ActiveProfileKey);
        Assert.Single(h.Sink.ProfilesUpdates);

        h.Orchestrator.SwitchCalls.Clear();
        h.Orchestrator.SwitchError = new InvalidOperationException("switch failed");
        int updatesBefore = h.Sink.ProfilesUpdates.Count;

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "Broken Switch",
                Key = "broken-switch",
                TemplateId = "general",
                Activate = true,
            }));

        Assert.Equal("switch failed", ex.Message);
        Assert.True(h.Config.Profiles.ContainsKey("broken-switch"));
        Assert.True(File.Exists(h.PromptPath("broken-switch")));
        Assert.Equal(updatesBefore + 1, h.Sink.ProfilesUpdates.Count);
        Assert.Contains(h.Sink.ProfilesUpdates[^1], summary => summary.Key == "broken-switch");
    }

    [Fact]
    public async Task Create_rejects_invalid_template_key_display_schema_and_prompt_file_without_disk_changes()
    {
        using var h = new ProfileHarness();
        string beforeConfig = File.ReadAllText(h.ConfigPath);

        ProfileValidationException template = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "X",
                Key = "x-template",
                TemplateId = "unknown",
            }));
        Assert.Equal("Unknown profile template: 'unknown'.", template.Message);

        await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "",
                Key = "x-display",
                TemplateId = "general",
            }));
        await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = new string('d', 61),
                Key = "x-long",
                TemplateId = "general",
            }));
        await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "Bad\u0001Name",
                Key = "x-control",
                TemplateId = "general",
            }));
        ProfileValidationException keyError = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "Bad Key",
                Key = "Bad Key",
                TemplateId = "general",
            }));
        Assert.Equal(
            "Profile key must start with a lowercase letter or digit and use only lowercase letters, digits, - or _ (max 32 characters).",
            keyError.Message);
        ProfileValidationException duplicate = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "Dup",
                Key = "poe2",
                TemplateId = "general",
            }));
        Assert.Equal("A profile with key 'poe2' already exists.", duplicate.Message);
        ProfileValidationException schema = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "Bad Schema",
                Key = "bad-schema",
                TemplateId = "general",
                MemorySchema = "other",
            }));
        Assert.Equal("Profile memory schema must be 'generic' or 'poe2'.", schema.Message);

        string existingPrompt = h.PromptPath("taken");
        File.WriteAllText(existingPrompt, "# Existing prompt");
        ProfileValidationException promptExists = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "Taken",
                Key = "taken",
                TemplateId = "general",
            }));
        Assert.Equal("A prompt file already exists for key 'taken'.", promptExists.Message);
        Assert.Equal("# Existing prompt", File.ReadAllText(existingPrompt));
        Assert.Equal(beforeConfig, File.ReadAllText(h.ConfigPath));
        Assert.Equal(2, h.Config.Profiles.Count);
        Assert.False(File.Exists(h.PromptPath("x-display")));
        Assert.False(File.Exists(h.PromptPath("x-template")));
        Assert.Empty(h.Orchestrator.SwitchCalls);
        Assert.Empty(h.Sink.ProfilesUpdates);
    }

    [Fact]
    public async Task Create_rolls_back_new_prompt_file_when_config_write_fails()
    {
        var store = new PredicateFileStore
        {
            FailWhen = path => path.EndsWith("config.toml", StringComparison.Ordinal),
        };
        using var h = new ProfileHarness(fileStore: store);
        string beforeConfig = File.ReadAllText(h.ConfigPath);

        await Assert.ThrowsAsync<IOException>(
            () => h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "Rollback",
                Key = "rollback",
                TemplateId = "general",
            }));

        Assert.False(File.Exists(h.PromptPath("rollback")));
        Assert.False(h.Config.Profiles.ContainsKey("rollback"));
        Assert.Equal(beforeConfig, File.ReadAllText(h.ConfigPath));
        Assert.Empty(h.Sink.ProfilesUpdates);
    }

    [Fact]
    public async Task Duplicate_copies_prompt_schema_and_whisper_but_not_gear_character_handoff_history_or_sessions()
    {
        using var h = new ProfileHarness(ThreeProfileConfig);
        string sourceCode = "# Source PoE2 Prompt\n- Goal\n";
        File.WriteAllText(h.PromptPath("poe2"), sourceCode);
        string sourceGear = h.Temp.WriteFile("profiles/poe2_gear.md", "# Source gear\n");
        string sourceCharacter = h.Temp.WriteFile("profiles/poe2_character.json", "{\"rev\":1}");
        string sourceHandoff = h.Temp.WriteFile("profiles/poe2_handoff.md", "# Handoff");
        string historyFile = h.Temp.WriteFile("profiles/.backseat-history/poe2.jsonl", "{\"rev\":1}\n");
        string sessionFile = h.Temp.WriteFile("profiles/.backseat-sessions/s1.json", "{\"id\":\"s1\"}");

        ProfileRecord record = await h.Manager.DuplicateAsync(new ProfileDuplicateRequest
        {
            SourceKey = "poe2",
            Key = "poe2-copy",
            DisplayName = "PoE2 Copy",
            Activate = false,
        });

        Assert.Equal("poe2-copy", record.Key);
        Assert.Equal("PoE2 Copy", record.DisplayName);
        Assert.Equal("poe2", record.MemorySchema);
        Assert.Equal(h.PromptPath("poe2-copy"), record.PromptFile);
        Assert.Equal(h.Temp.Combine("profiles", "poe2-copy_gear.md"), record.GearFile);
        Assert.Equal(sourceCode, File.ReadAllText(record.PromptFile));

        GameProfile created = h.Config.Profiles["poe2-copy"];
        Assert.Equal(h.Temp.Combine("profiles", "poe2-copy_character.json"), created.CharacterFile);
        Assert.Equal(h.Temp.Combine("profiles", "poe2-copy_handoff.md"), created.HandoffFile);
        Assert.Equal(h.Config.Profiles["poe2"].WhisperPrompt, created.WhisperPrompt);
        Assert.Equal("", created.SystemPrompt);

        Assert.False(File.Exists(created.GearFile));
        Assert.False(File.Exists(created.CharacterFile));
        Assert.False(File.Exists(created.HandoffFile));
        Assert.True(File.Exists(sourceGear));
        Assert.True(File.Exists(sourceCharacter));
        Assert.True(File.Exists(sourceHandoff));
        Assert.True(File.Exists(historyFile));
        Assert.True(File.Exists(sessionFile));
        Assert.DoesNotContain("poe2-copy", File.ReadAllText(historyFile), StringComparison.Ordinal);
        Assert.DoesNotContain("poe2-copy", File.ReadAllText(sessionFile), StringComparison.Ordinal);

        string configText = File.ReadAllText(h.ConfigPath);
        Assert.Contains("[profiles.poe2-copy]", configText, StringComparison.Ordinal);
        Assert.Contains("prompt_file = \"profiles/poe2-copy.md\"", configText, StringComparison.Ordinal);
        Assert.Contains("gear_file = \"profiles/poe2-copy_gear.md\"", configText, StringComparison.Ordinal);
        Assert.Equal("PoE2, Exalted Orb", created.WhisperPrompt);

        AppConfig reloaded = new ConfigLoader().Load(h.ConfigPath);
        Assert.Equal("PoE2 Copy", reloaded.Profiles["poe2-copy"].DisplayName);
        Assert.Equal(sourceCode, File.ReadAllText(reloaded.Profiles["poe2-copy"].PromptFile));
        Assert.Single(h.Sink.ProfilesUpdates);
    }

    [Fact]
    public async Task Duplicate_uses_inline_system_prompt_when_source_prompt_file_is_missing()
    {
        using var h = new ProfileHarness();
        GameProfile source = h.Config.Profiles["poe2"];
        source.PromptFile = h.Temp.Combine("profiles", "missing-source.md");
        source.SystemPrompt = "Inline source prompt";

        ProfileRecord record = await h.Manager.DuplicateAsync(new ProfileDuplicateRequest
        {
            SourceKey = "poe2",
            Key = "copy-inline",
            DisplayName = "Copy Inline",
        });

        Assert.Equal("Inline source prompt", File.ReadAllText(record.PromptFile));
        Assert.Equal("poe2", record.MemorySchema);
    }

    [Fact]
    public async Task Duplicate_rejects_unknown_invalid_existing_target_and_rolls_back_config_failure()
    {
        using var h = new ProfileHarness();
        string beforeConfig = File.ReadAllText(h.ConfigPath);

        await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.DuplicateAsync(new ProfileDuplicateRequest
            {
                SourceKey = "missing",
                Key = "copy-missing",
                DisplayName = "Copy",
            }));
        await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.DuplicateAsync(new ProfileDuplicateRequest
            {
                SourceKey = "poe2",
                Key = "poe2",
                DisplayName = "Copy",
            }));

        string targetPrompt = h.PromptPath("copy-taken");
        File.WriteAllText(targetPrompt, "# Taken");
        ProfileValidationException exists = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.DuplicateAsync(new ProfileDuplicateRequest
            {
                SourceKey = "poe2",
                Key = "copy-taken",
                DisplayName = "Copy Taken",
            }));
        Assert.Equal("A prompt file already exists for key 'copy-taken'.", exists.Message);
        Assert.Equal("# Taken", File.ReadAllText(targetPrompt));
        Assert.Equal(beforeConfig, File.ReadAllText(h.ConfigPath));

        h.Store.FailWhen = path => path.EndsWith("config.toml", StringComparison.Ordinal);
        await Assert.ThrowsAsync<IOException>(
            () => h.Manager.DuplicateAsync(new ProfileDuplicateRequest
            {
                SourceKey = "poe2",
                Key = "copy-rollback",
                DisplayName = "Copy Rollback",
            }));
        Assert.False(File.Exists(h.PromptPath("copy-rollback")));
        Assert.False(h.Config.Profiles.ContainsKey("copy-rollback"));
        Assert.Equal(beforeConfig, File.ReadAllText(h.ConfigPath));
    }

    [Fact]
    public async Task Update_display_name_only_writes_toml_mutates_emits_and_does_not_reload_prompt()
    {
        using var h = new ProfileHarness();

        ProfileRecord record = await h.Manager.UpdateAsync(
            "poe2",
            new ProfileUpdateRequest { DisplayName = "  New PoE2 Name  " });

        Assert.Equal("New PoE2 Name", record.DisplayName);
        Assert.Equal("New PoE2 Name", h.Config.Profiles["poe2"].DisplayName);
        string text = File.ReadAllText(h.ConfigPath);
        Assert.Contains("display_name = \"New PoE2 Name\"", text, StringComparison.Ordinal);
        Assert.Contains("# keep this comment", text, StringComparison.Ordinal);
        Assert.Empty(h.Orchestrator.ReloadCalls);
        Assert.Empty(h.Guides.SyncCalls);
        Assert.Single(h.Sink.ProfilesUpdates);
        Assert.Contains(h.Sink.ProfilesUpdates[0], summary => summary.DisplayName == "New PoE2 Name");
        Assert.Null(h.Orchestrator.SwitchError);
        Assert.Equal("New PoE2 Name", new ConfigLoader().Load(h.ConfigPath).Profiles["poe2"].DisplayName);
    }

    [Fact]
    public async Task Update_prompt_only_writes_file_syncs_guide_and_reloads_without_config_write_or_profiles_event()
    {
        using var h = new ProfileHarness();
        string beforeConfig = File.ReadAllText(h.ConfigPath);

        ProfileRecord record = await h.Manager.UpdateAsync(
            "poe2",
            new ProfileUpdateRequest { PromptContent = "# New Prompt\n- Goal\n" });

        Assert.Equal("Path of Exile 2", record.DisplayName);
        Assert.Equal("# New Prompt\n- Goal\n", File.ReadAllText(h.PromptPath("poe2")));
        Assert.Equal(beforeConfig, File.ReadAllText(h.ConfigPath));
        Assert.Equal([("poe2", "# New Prompt\n- Goal\n")], h.Guides.SyncCalls);
        Assert.Equal([("poe2", "# New Prompt\n- Goal\n")], h.Orchestrator.ReloadCalls);
        Assert.Empty(h.Sink.ProfilesUpdates);
        Assert.Empty(h.Orchestrator.SwitchCalls);
    }

    [Fact]
    public async Task Update_both_display_name_and_prompt_applies_both_surfaces()
    {
        using var h = new ProfileHarness();

        ProfileRecord record = await h.Manager.UpdateAsync(
            "poe2",
            new ProfileUpdateRequest
            {
                DisplayName = "Renamed",
                PromptContent = "Updated body",
            });

        Assert.Equal("Renamed", record.DisplayName);
        Assert.Equal("Updated body", File.ReadAllText(h.PromptPath("poe2")));
        Assert.Equal([("poe2", "Updated body")], h.Guides.SyncCalls);
        Assert.Equal([("poe2", "Updated body")], h.Orchestrator.ReloadCalls);
        Assert.Single(h.Sink.ProfilesUpdates);
        Assert.Contains("display_name = \"Renamed\"", File.ReadAllText(h.ConfigPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_unknown_key_escape_path_and_empty_request_behave_safely()
    {
        using var h = new ProfileHarness();
        string beforeConfig = File.ReadAllText(h.ConfigPath);

        ProfileValidationException unknown = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.UpdateAsync("missing", new ProfileUpdateRequest { DisplayName = "X" }));
        Assert.Equal("Unknown profile: 'missing'", unknown.Message);

        await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.UpdateAsync(null!, new ProfileUpdateRequest()));
        await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.UpdateAsync("poe2", null!));

        ProfileUpdateRequest noopRequest = new();
        ProfileRecord noop = await h.Manager.UpdateAsync("poe2", noopRequest);
        Assert.Equal("Path of Exile 2", noop.DisplayName);
        Assert.Equal(beforeConfig, File.ReadAllText(h.ConfigPath));
        Assert.Empty(h.Orchestrator.ReloadCalls);
        Assert.Empty(h.Guides.SyncCalls);
        Assert.Empty(h.Sink.ProfilesUpdates);

        string promptBefore = File.ReadAllText(h.PromptPath("poe2"));
        string outside = Path.Combine(Path.GetDirectoryName(h.Temp.Root)!, "outside-" + Guid.NewGuid().ToString("N") + ".md");
        h.Config.Profiles["poe2"].PromptFile = outside;
        ProfileValidationException escape = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.UpdateAsync("poe2", new ProfileUpdateRequest { PromptContent = "Escaped" }));
        Assert.Equal("Profile path is outside the workspace", escape.Message);
        Assert.Equal(beforeConfig, File.ReadAllText(h.ConfigPath));
        Assert.Equal(promptBefore, File.ReadAllText(h.PromptPath("poe2")));
    }

    [Theory]
    [InlineData("io")]
    [InlineData("guide")]
    public async Task Update_prompt_survives_guide_sync_failures(string kind)
    {
        using var h = new ProfileHarness();
        h.Guides.SyncError = kind == "io"
            ? new IOException("guide disk error")
            : new GuidePathException("guide path error");

        ProfileRecord record = await h.Manager.UpdateAsync(
            "poe2",
            new ProfileUpdateRequest { PromptContent = "Resilient prompt" });

        Assert.Equal("Path of Exile 2", record.DisplayName);
        Assert.Equal("Resilient prompt", File.ReadAllText(h.PromptPath("poe2")));
        Assert.Equal([("poe2", "Resilient prompt")], h.Guides.SyncCalls);
        Assert.Equal([("poe2", "Resilient prompt")], h.Orchestrator.ReloadCalls);
    }

    [Fact]
    public async Task Update_prompt_write_failure_leaves_config_and_display_name_unchanged()
    {
        using var h = new ProfileHarness();
        string promptBefore = File.ReadAllText(h.PromptPath("poe2"));
        string configBefore = File.ReadAllText(h.ConfigPath);
        h.Store.FailWhen = path => string.Equals(path, h.PromptPath("poe2"), StringComparison.OrdinalIgnoreCase);

        await Assert.ThrowsAsync<IOException>(
            () => h.Manager.UpdateAsync(
                "poe2",
                new ProfileUpdateRequest
                {
                    DisplayName = "Should Not Stick",
                    PromptContent = "Should not write",
                }));

        Assert.Equal("Path of Exile 2", h.Config.Profiles["poe2"].DisplayName);
        Assert.Equal(promptBefore, File.ReadAllText(h.PromptPath("poe2")));
        Assert.Equal(configBefore, File.ReadAllText(h.ConfigPath));
        Assert.Empty(h.Orchestrator.ReloadCalls);
        Assert.Empty(h.Sink.ProfilesUpdates);
    }

    [Fact]
    public async Task Update_display_config_failure_leaves_name_and_config_unchanged()
    {
        using var h = new ProfileHarness();
        string configBefore = File.ReadAllText(h.ConfigPath);
        h.Store.FailWhen = path => path.EndsWith("config.toml", StringComparison.Ordinal);

        await Assert.ThrowsAsync<IOException>(
            () => h.Manager.UpdateAsync("poe2", new ProfileUpdateRequest { DisplayName = "New Name" }));

        Assert.Equal("Path of Exile 2", h.Config.Profiles["poe2"].DisplayName);
        Assert.Equal(configBefore, File.ReadAllText(h.ConfigPath));
        Assert.Empty(h.Sink.ProfilesUpdates);
    }

    [Fact]
    public async Task Delete_non_active_removes_table_prompt_and_leaves_other_files_and_skips_switch()
    {
        using var h = new ProfileHarness(ThreeProfileConfig);
        string gearMarker = h.Temp.WriteFile("profiles/extra_gear.md", "# gear");
        string characterMarker = h.Temp.WriteFile("profiles/extra_character.json", "{}");
        string handoffMarker = h.Temp.WriteFile("profiles/extra_handoff.md", "# handoff");
        string historyMarker = h.Temp.WriteFile("profiles/.backseat-history/extra.jsonl", "{}\n");
        string sessionMarker = h.Temp.WriteFile("profiles/.backseat-sessions/session.json", "{}");

        ProfileDeleteResult result = await h.Manager.DeleteAsync("extra");

        Assert.Equal("extra", result.DeletedKey);
        Assert.Equal("poe2", result.ActiveProfileKey);
        Assert.True(result.PromptFileDeleted);
        Assert.Equal(2, result.RemainingCount);
        Assert.Empty(h.Orchestrator.SwitchCalls);
        Assert.False(h.Config.Profiles.ContainsKey("extra"));
        Assert.Equal("poe2", h.Config.ActiveProfileKey);
        Assert.False(File.Exists(h.PromptPath("extra")));
        Assert.True(File.Exists(h.PromptPath("poe2")));
        Assert.True(File.Exists(h.PromptPath("general")));
        Assert.True(File.Exists(gearMarker));
        Assert.True(File.Exists(characterMarker));
        Assert.True(File.Exists(handoffMarker));
        Assert.True(File.Exists(historyMarker));
        Assert.True(File.Exists(sessionMarker));
        Assert.Single(h.Sink.ProfilesUpdates);
        Assert.DoesNotContain(h.Sink.ProfilesUpdates[0], summary => summary.Key == "extra");

        string configText = File.ReadAllText(h.ConfigPath);
        Assert.DoesNotContain("[profiles.extra]", configText, StringComparison.Ordinal);
        Assert.Contains("# keep this comment", configText, StringComparison.Ordinal);
        Assert.Contains("[profiles.general]", configText, StringComparison.Ordinal);
        AppConfig reloaded = new ConfigLoader().Load(h.ConfigPath);
        Assert.Equal(["poe2", "general"], reloaded.Profiles.Keys.ToArray());
        Assert.Equal("poe2", reloaded.ActiveProfileKey);
    }

    [Fact]
    public async Task Delete_active_switches_to_first_remaining_profile_before_removal()
    {
        using var h = new ProfileHarness(ThreeProfileConfig);
        string gearMarker = h.Temp.WriteFile("profiles/poe2_gear.md", "# gear");
        string characterMarker = h.Temp.WriteFile("profiles/poe2_character.json", "{}");
        string handoffMarker = h.Temp.WriteFile("profiles/poe2_handoff.md", "# handoff");

        ProfileDeleteResult result = await h.Manager.DeleteAsync("poe2");

        Assert.Equal(["general"], h.Orchestrator.SwitchCalls);
        Assert.Equal("general", result.ActiveProfileKey);
        Assert.Equal("general", h.Config.ActiveProfileKey);
        Assert.True(result.PromptFileDeleted);
        Assert.Equal(2, result.RemainingCount);
        Assert.False(File.Exists(h.PromptPath("poe2")));
        Assert.True(File.Exists(h.PromptPath("general")));
        Assert.True(File.Exists(h.PromptPath("extra")));
        Assert.True(File.Exists(gearMarker));
        Assert.True(File.Exists(characterMarker));
        Assert.True(File.Exists(handoffMarker));
        Assert.DoesNotContain("[profiles.poe2]", File.ReadAllText(h.ConfigPath), StringComparison.Ordinal);
        AppConfig reloaded = new ConfigLoader().Load(h.ConfigPath);
        Assert.Equal("general", reloaded.ActiveProfileKey);
        Assert.Equal(["general", "extra"], reloaded.Profiles.Keys.ToArray());
        Assert.Single(h.Sink.ProfilesUpdates);
    }

    [Fact]
    public async Task Delete_active_switch_failure_aborts_with_config_and_files_unchanged()
    {
        using var h = new ProfileHarness(ThreeProfileConfig);
        string configBefore = File.ReadAllText(h.ConfigPath);
        h.Orchestrator.SwitchError = new InvalidOperationException("switch failed");

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => h.Manager.DeleteAsync("poe2"));

        Assert.Equal("switch failed", ex.Message);
        Assert.Equal(["general"], h.Orchestrator.SwitchCalls);
        Assert.Equal("poe2", h.Config.ActiveProfileKey);
        Assert.True(h.Config.Profiles.ContainsKey("poe2"));
        Assert.True(File.Exists(h.PromptPath("poe2")));
        Assert.Equal(configBefore, File.ReadAllText(h.ConfigPath));
        Assert.Empty(h.Sink.ProfilesUpdates);
    }

    [Fact]
    public async Task Delete_refuses_last_profile_unknown_key_and_unknown_display_rules()
    {
        using var h = new ProfileHarness();
        await h.Manager.DeleteAsync("general");

        ProfileValidationException last = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.DeleteAsync("poe2"));
        Assert.Equal("At least one profile must remain.", last.Message);
        Assert.True(h.Config.Profiles.ContainsKey("poe2"));
        Assert.True(File.Exists(h.PromptPath("poe2")));

        ProfileValidationException unknown = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.DeleteAsync("missing"));
        Assert.Equal("Unknown profile: 'missing'", unknown.Message);
        await Assert.ThrowsAsync<ProfileValidationException>(() => h.Manager.DeleteAsync(null!));
    }

    [Fact]
    public async Task Delete_keeps_prompt_file_outside_profiles_shared_missing_protected_or_hidden()
    {
        using var h = new ProfileHarness(ThreeProfileConfig);
        string outside = h.Temp.WriteFile("outside-prompt.md", "# outside");
        h.Config.Profiles["extra"].PromptFile = outside;

        ProfileDeleteResult outsideResult = await h.Manager.DeleteAsync("extra");
        Assert.False(outsideResult.PromptFileDeleted);
        Assert.True(File.Exists(outside));

        using var h2 = new ProfileHarness(ThreeProfileConfig);
        string sharedPath = h2.Config.Profiles["general"].PromptFile;
        h2.Config.Profiles["extra"].PromptFile = sharedPath;
        ProfileDeleteResult sharedResult = await h2.Manager.DeleteAsync("extra");
        Assert.False(sharedResult.PromptFileDeleted);
        Assert.True(File.Exists(sharedPath));

        using var h3 = new ProfileHarness(ThreeProfileConfig);
        h3.Config.Profiles["extra"].PromptFile = h3.Temp.Combine("profiles", "missing-extra.md");
        ProfileDeleteResult missingResult = await h3.Manager.DeleteAsync("extra");
        Assert.False(missingResult.PromptFileDeleted);
        Assert.True(h3.Config.Profiles.ContainsKey("general"));

        foreach ((string relative, string expectedStays) in new[]
                 {
                     ("profiles/extra_gear.md", "gear"),
                     ("profiles/extra_character.json", "character"),
                     ("profiles/extra_handoff.md", "handoff"),
                     ("profiles/.backseat-history/extra-note.md", "history"),
                     ("profiles/.backseat-sessions/extra-note.md", "sessions"),
                 })
        {
            using var h4 = new ProfileHarness(ThreeProfileConfig);
            string protectedPath = h4.Temp.WriteFile(relative, expectedStays);
            h4.Config.Profiles["extra"].PromptFile = protectedPath;
            ProfileDeleteResult protectedResult = await h4.Manager.DeleteAsync("extra");
            Assert.False(protectedResult.PromptFileDeleted, relative);
            Assert.True(File.Exists(protectedPath), relative);
            Assert.Equal(expectedStays, File.ReadAllText(protectedPath));
        }
    }

    [Fact]
    public async Task Delete_continues_when_prompt_file_delete_fails()
    {
        using var h = new ProfileHarness(ThreeProfileConfig);
        string extraPrompt = h.PromptPath("extra");
        using (var hold = new FileStream(extraPrompt, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ProfileDeleteResult result = await h.Manager.DeleteAsync("extra");

            Assert.Equal("extra", result.DeletedKey);
            Assert.Equal(2, result.RemainingCount);
            if (OperatingSystem.IsWindows())
            {
                Assert.False(result.PromptFileDeleted);
            }

            Assert.False(h.Config.Profiles.ContainsKey("extra"));
        }

        AppConfig reloaded = new ConfigLoader().Load(h.ConfigPath);
        Assert.Equal(["poe2", "general"], reloaded.Profiles.Keys.ToArray());
    }

    [Fact]
    public async Task Create_and_delete_register_and_unregister_profile_with_memory()
    {
        using var h = new ProfileHarness(memory: true);

        ProfileRecord created = await h.Manager.CreateAsync(new ProfileCreateRequest
        {
            DisplayName = "Memory Profile",
            Key = "memory-profile",
            TemplateId = "poe2",
        });

        Assert.Equal("memory-profile", created.Key);
        MemoryView view = h.Memory!.View("memory-profile");
        Assert.Equal("memory-profile", view.Profile);
        Assert.Equal("poe2", view.SchemaKey);

        ProfileDeleteResult deleted = await h.Manager.DeleteAsync("memory-profile");
        Assert.Equal("memory-profile", deleted.DeletedKey);
        MemoryOpError error = Assert.Throws<MemoryOpError>(() => h.Memory.View("memory-profile"));
        Assert.Equal(MemoryErrorCodes.ValidationError, error.Code);
    }

    [Fact]
    public async Task Concurrent_create_and_delete_serialize_and_leave_valid_config()
    {
        using var h = new ProfileHarness();

        Task<ProfileRecord>[] creates =
        [
            h.Manager.CreateAsync(new ProfileCreateRequest { DisplayName = "Alpha", Key = "alpha", TemplateId = "general" }),
            h.Manager.CreateAsync(new ProfileCreateRequest { DisplayName = "Beta", Key = "beta", TemplateId = "souls" }),
            h.Manager.CreateAsync(new ProfileCreateRequest { DisplayName = "Gamma", Key = "gamma", TemplateId = "coop" }),
            h.Manager.CreateAsync(new ProfileCreateRequest { DisplayName = "Delta", Key = "delta", TemplateId = "crpg" }),
        ];
        ProfileRecord[] created = await Task.WhenAll(creates);
        Assert.Equal(
            ["alpha", "beta", "delta", "gamma"],
            created.Select(r => r.Key).Order(StringComparer.Ordinal).ToArray());

        await Task.WhenAll(
            h.Manager.DeleteAsync("alpha"),
            h.Manager.DeleteAsync("gamma"));

        Assert.True(h.Config.Profiles.ContainsKey("poe2"));
        Assert.True(h.Config.Profiles.ContainsKey("beta"));
        Assert.True(h.Config.Profiles.ContainsKey("delta"));
        Assert.False(File.Exists(h.PromptPath("alpha")));
        Assert.False(File.Exists(h.PromptPath("gamma")));
        Assert.True(File.Exists(h.PromptPath("beta")));
        Assert.True(File.Exists(h.PromptPath("delta")));
        AppConfig reloaded = new ConfigLoader().Load(h.ConfigPath);
        Assert.Equal(
            ["beta", "delta", "general", "poe2"],
            reloaded.Profiles.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("poe2", reloaded.ActiveProfileKey);
        Assert.True(reloaded.Profiles.ContainsKey(reloaded.ActiveProfileKey));
    }

    [Theory]
    [InlineData("poe2_gear", "poe2_gear.md")]
    [InlineData("poe2_handoff", "poe2_handoff.md")]
    public async Task Create_and_duplicate_reject_keys_colliding_with_generated_profile_files(
        string key,
        string collidingFile)
    {
        using var h = new ProfileHarness();
        string configBefore = File.ReadAllText(h.ConfigPath);
        string expectedMessage =
            $"Profile key '{key}' collides with a generated profile file '{collidingFile}'.";

        ProfileValidationException create = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "Collision",
                Key = key,
                TemplateId = "poe2",
            }));
        Assert.Equal(expectedMessage, create.Message);
        Assert.False(File.Exists(h.PromptPath(key)));
        Assert.Equal(configBefore, File.ReadAllText(h.ConfigPath));
        Assert.Equal(2, h.Config.Profiles.Count);
        Assert.Empty(h.Sink.ProfilesUpdates);
        Assert.Empty(h.Orchestrator.SwitchCalls);

        ProfileValidationException duplicate = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.DuplicateAsync(new ProfileDuplicateRequest
            {
                SourceKey = "poe2",
                Key = key,
                DisplayName = "Collision Copy",
            }));
        Assert.Equal(expectedMessage, duplicate.Message);
        Assert.False(File.Exists(h.PromptPath(key)));
        Assert.Equal(configBefore, File.ReadAllText(h.ConfigPath));
        Assert.Equal(2, h.Config.Profiles.Count);
        Assert.Empty(h.Sink.ProfilesUpdates);
    }

    [Fact]
    public async Task Create_rejects_key_matching_another_profile_character_file()
    {
        using var h = new ProfileHarness();
        string characterPrompt = h.PromptPath("poe2_character");
        h.Config.Profiles["general"].CharacterFile = characterPrompt;
        string configBefore = File.ReadAllText(h.ConfigPath);

        ProfileValidationException ex = await Assert.ThrowsAsync<ProfileValidationException>(
            () => h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "Character Collision",
                Key = "poe2_character",
                TemplateId = "poe2",
            }));

        Assert.Equal(
            "Profile key 'poe2_character' collides with profile file 'poe2_character.md' used by profile 'general'.",
            ex.Message);
        Assert.False(File.Exists(characterPrompt));
        Assert.Equal(configBefore, File.ReadAllText(h.ConfigPath));
    }

    [Theory]
    [InlineData("gear")]
    [InlineData("character")]
    [InlineData("handoff")]
    public async Task Delete_keeps_prompt_file_when_another_profile_references_it_as_generated_file(string field)
    {
        using var h = new ProfileHarness(ThreeProfileConfig);
        string extraPrompt = h.PromptPath("extra");
        Assert.True(File.Exists(extraPrompt));
        GameProfile other = h.Config.Profiles["general"];
        switch (field)
        {
            case "gear":
                other.GearFile = extraPrompt;
                break;
            case "character":
                other.CharacterFile = extraPrompt;
                break;
            default:
                other.HandoffFile = extraPrompt;
                break;
        }

        ProfileDeleteResult result = await h.Manager.DeleteAsync("extra");

        Assert.Equal("extra", result.DeletedKey);
        Assert.False(result.PromptFileDeleted);
        Assert.True(File.Exists(extraPrompt));
        Assert.False(h.Config.Profiles.ContainsKey("extra"));
    }

    [Fact]
    public async Task Create_and_duplicate_reject_profiles_junction_outside_workspace()
    {
        using var h = new ProfileHarness();
        using var outside = new TempDirectory();
        string profilesDir = h.Temp.Combine("profiles");
        Directory.Delete(profilesDir, recursive: true);
        Assert.True(
            CreateDirectoryLink(profilesDir, outside.Root),
            "Could not create a directory junction for the workspace escape test.");
        try
        {
            string configBefore = File.ReadAllText(h.ConfigPath);

            ProfileValidationException create = await Assert.ThrowsAsync<ProfileValidationException>(
                () => h.Manager.CreateAsync(new ProfileCreateRequest
                {
                    DisplayName = "Escaped",
                    Key = "escaped",
                    TemplateId = "general",
                }));
            Assert.Equal(GuidePath.WorkspaceEscapeMessage, create.Message);
            Assert.False(File.Exists(Path.Combine(outside.Root, "escaped.md")));
            Assert.Equal(configBefore, File.ReadAllText(h.ConfigPath));
            Assert.Equal(2, h.Config.Profiles.Count);

            string sourcePrompt = h.Temp.WriteFile("source.md", "# Source prompt");
            h.Config.Profiles["poe2"].PromptFile = sourcePrompt;
            ProfileValidationException duplicate = await Assert.ThrowsAsync<ProfileValidationException>(
                () => h.Manager.DuplicateAsync(new ProfileDuplicateRequest
                {
                    SourceKey = "poe2",
                    Key = "copy-escaped",
                    DisplayName = "Copy Escaped",
                }));
            Assert.Equal(GuidePath.WorkspaceEscapeMessage, duplicate.Message);
            Assert.False(File.Exists(Path.Combine(outside.Root, "copy-escaped.md")));
            Assert.Equal(configBefore, File.ReadAllText(h.ConfigPath));
            Assert.Equal(2, h.Config.Profiles.Count);
        }
        finally
        {
            RemoveDirectoryLink(profilesDir);
        }
    }

    [Fact]
    public async Task Profile_io_operations_offload_disk_writes_from_the_calling_thread()
    {
        using var h = new ProfileHarness(ThreeProfileConfig);
        var writes = new List<(string Path, int ThreadId)>();
        h.Store.OnWrite = path => writes.Add((path, Environment.CurrentManagedThreadId));

        (int createCaller, Task<ProfileRecord> createTask) = InvokeOnDedicatedThread(() =>
            h.Manager.CreateAsync(new ProfileCreateRequest
            {
                DisplayName = "Offloaded",
                Key = "offloaded",
                TemplateId = "general",
            }));
        ProfileRecord created = await createTask;
        Assert.Equal("offloaded", created.Key);
        Assert.Contains(writes, write => write.Path.EndsWith("offloaded.md", StringComparison.Ordinal));
        Assert.All(writes, write => Assert.NotEqual(createCaller, write.ThreadId));

        writes.Clear();
        (int updateCaller, Task<ProfileRecord> updateTask) = InvokeOnDedicatedThread(() =>
            h.Manager.UpdateAsync("poe2", new ProfileUpdateRequest { PromptContent = "# Offloaded prompt" }));
        await updateTask;
        Assert.NotEmpty(writes);
        Assert.All(writes, write => Assert.NotEqual(updateCaller, write.ThreadId));

        writes.Clear();
        (int deleteCaller, Task<ProfileDeleteResult> deleteTask) = InvokeOnDedicatedThread(() =>
            h.Manager.DeleteAsync("extra"));
        ProfileDeleteResult deleted = await deleteTask;
        Assert.True(deleted.PromptFileDeleted);
        Assert.NotEmpty(writes);
        Assert.All(writes, write => Assert.NotEqual(deleteCaller, write.ThreadId));
    }

    [Fact]
    public async Task Quick_add_game_creates_slug_profile_game_prompt_and_memory_workspace()
    {
        using var h = new ProfileHarness(memory: true);

        ProfileRecord record = await h.Manager.CreateQuickGameProfileAsync("  Elden Ring  ");

        Assert.Equal("elden-ring", record.Key);
        Assert.Equal("Elden Ring", record.DisplayName);
        Assert.Equal("generic", record.MemorySchema);
        Assert.Equal("Generic", record.SchemaLabel);
        Assert.True(record.IsActive);
        Assert.Equal(["elden-ring"], h.Orchestrator.SwitchCalls);
        Assert.Equal("elden-ring", h.Config.ActiveProfileKey);
        Assert.True(ProfilePolicies.SupportsMemory(record.Key));
        Assert.False(ProfilePolicies.IsStateless(record.Key));

        string promptPath = h.PromptPath("elden-ring");
        Assert.True(File.Exists(promptPath));
        string prompt = File.ReadAllText(promptPath);
        Assert.Contains("# Elden Ring Companion Profile", prompt, StringComparison.Ordinal);
        Assert.Contains("Elden Ring", prompt, StringComparison.Ordinal);
        Assert.Contains("on-demand screenshots", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("live gameplay video", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("voice", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Path of Exile 2", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("PoE2", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Act 1", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", prompt);

        string memoryIndex = h.Temp.Combine("profiles", "memory", "elden-ring", "MEMORY.md");
        Assert.True(File.Exists(memoryIndex));
        Assert.Equal("", File.ReadAllText(memoryIndex));
        Assert.Empty(h.Memory!.GetMemoryFacts("elden-ring"));

        Assert.Contains("[profiles.elden-ring]", File.ReadAllText(h.ConfigPath), StringComparison.Ordinal);
        Assert.Contains(
            "display_name = \"Elden Ring\"",
            File.ReadAllText(h.ConfigPath),
            StringComparison.Ordinal);
        Assert.True(h.Config.Profiles.ContainsKey("elden-ring"));
        Assert.Single(h.Sink.ProfilesUpdates);
    }

    [Fact]
    public async Task Quick_add_game_can_create_without_activating()
    {
        using var h = new ProfileHarness();

        ProfileRecord record = await h.Manager.CreateQuickGameProfileAsync("Factorio", activate: false);

        Assert.Equal("factorio", record.Key);
        Assert.False(record.IsActive);
        Assert.Empty(h.Orchestrator.SwitchCalls);
        Assert.Equal("poe2", h.Config.ActiveProfileKey);
        Assert.True(File.Exists(h.Temp.Combine("profiles", "memory", "factorio", "MEMORY.md")));
    }

    [Fact]
    public async Task Quick_add_game_slugifies_and_suffixes_collisions_and_reserved_keys()
    {
        using var h = new ProfileHarness();

        ProfileRecord first = await h.Manager.CreateQuickGameProfileAsync("Factorio");
        ProfileRecord second = await h.Manager.CreateQuickGameProfileAsync("Factorio");
        ProfileRecord third = await h.Manager.CreateQuickGameProfileAsync("factorio!");
        ProfileRecord silksong = await h.Manager.CreateQuickGameProfileAsync("Hollow Knight: Silksong");
        ProfileRecord cafe = await h.Manager.CreateQuickGameProfileAsync("Café Build!");
        ProfileRecord general = await h.Manager.CreateQuickGameProfileAsync("General");
        ProfileRecord generalGaming = await h.Manager.CreateQuickGameProfileAsync("General Gaming");
        ProfileRecord poe2 = await h.Manager.CreateQuickGameProfileAsync("PoE2");

        Assert.Equal("factorio", first.Key);
        Assert.Equal("factorio-2", second.Key);
        Assert.Equal("factorio-3", third.Key);
        Assert.Equal("hollow-knight-silksong", silksong.Key);
        Assert.Equal("cafe-build", cafe.Key);
        Assert.Equal("general-2", general.Key);
        Assert.Equal("general-gaming", generalGaming.Key);
        Assert.Equal("poe2-2", poe2.Key);
        Assert.All(
            new[] { first, second, third, silksong, cafe, general, generalGaming, poe2 },
            record => Assert.True(record.Key.Length <= ProfileManagerService.MaxKeyLength));
        Assert.All(
            new[] { first, second, third, silksong, cafe, general, generalGaming, poe2 },
            record => Assert.DoesNotContain("\u2014", record.Key));

        h.Config.Profiles.Remove("general");
        h.Config.Profiles.Remove("poe2");
        Assert.Equal("general-3", h.Manager.SuggestKey("General"));
        Assert.Equal("poe2-3", h.Manager.SuggestKey("PoE2"));

        h.Temp.WriteFile("profiles/taken.md", "# Existing prompt\n");
        ProfileRecord taken = await h.Manager.CreateQuickGameProfileAsync("Taken");
        Assert.Equal("taken-2", taken.Key);
        Assert.Equal("# Existing prompt\n", File.ReadAllText(h.Temp.Combine("profiles", "taken.md")));
    }

    [Fact]
    public async Task Quick_add_game_validates_game_name_without_writing_anything()
    {
        using var h = new ProfileHarness();
        string beforeConfig = File.ReadAllText(h.ConfigPath);

        foreach (string? invalid in new string?[] { null, "", "   ", new string('x', 61), "Bad\u0001Name" })
        {
            await Assert.ThrowsAsync<ProfileValidationException>(
                () => h.Manager.CreateQuickGameProfileAsync(invalid!));
        }

        Assert.Equal(beforeConfig, File.ReadAllText(h.ConfigPath));
        Assert.Equal(2, h.Config.Profiles.Count);
        Assert.Empty(h.Orchestrator.SwitchCalls);
        Assert.Empty(h.Sink.ProfilesUpdates);
        Assert.False(Directory.Exists(h.Temp.Combine("profiles", "memory")));
    }

    private static (int CallerThreadId, Task<T> Task) InvokeOnDedicatedThread<T>(Func<Task<T>> action)
    {
        int callerThreadId = 0;
        Task<T>? task = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            callerThreadId = Environment.CurrentManagedThreadId;
            try
            {
                task = action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        })
        {
            IsBackground = true,
        };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Calling thread did not return in time.");
        Assert.Null(error);
        Assert.NotNull(task);
        return (callerThreadId, task!);
    }

    private static bool CreateDirectoryLink(string linkPath, string targetPath)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                if (process is not null)
                {
                    process.WaitForExit(10_000);
                    if (process.ExitCode == 0 && Directory.Exists(linkPath))
                    {
                        return true;
                    }
                }
            }
            catch (Win32Exception)
            {
            }
        }

        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return Directory.Exists(linkPath);
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or PlatformNotSupportedException
                or NotSupportedException)
        {
            return false;
        }
    }

    private static void RemoveDirectoryLink(string linkPath)
    {
        try
        {
            if (!Directory.Exists(linkPath))
            {
                return;
            }

            if (OperatingSystem.IsWindows())
            {
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c rmdir \"{linkPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                process?.WaitForExit(10_000);
            }

            if (Directory.Exists(linkPath))
            {
                Directory.Delete(linkPath, recursive: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class PredicateFileStore : IAtomicFileStore
    {
        private readonly AtomicFileStore _inner = new();

        public Func<string, bool> FailWhen { get; set; } = static _ => false;

        public Action<string>? OnWrite { get; set; }

        public List<string> Writes { get; } = [];

        public void WriteText(string path, string content)
        {
            if (FailWhen(path))
            {
                throw new IOException("simulated write failure");
            }

            Writes.Add(path);
            OnWrite?.Invoke(path);
            _inner.WriteText(path, content);
        }
    }

    private sealed class RecordingOrchestrator : IOrchestrator
    {
        private readonly AppConfig _config;

        public RecordingOrchestrator(AppConfig config)
        {
            _config = config;
        }

        public List<string> SwitchCalls { get; } = [];

        public List<(string Key, string Content)> ReloadCalls { get; } = [];

        public Exception? SwitchError { get; set; }

        public Exception? ReloadError { get; set; }

        public CopilotOrchestratorSnapshot Snapshot { get; } = new();

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task HandlePttAsync(PttEvent evt) => Task.CompletedTask;

        public Task HandleActionAsync(ActionEvent evt) => Task.CompletedTask;

        public int StageClipboardText(string text) => 0;

        public bool RemoveStagedItem(string itemId) => false;

        public void ClearStaging()
        {
        }

        public StagingState GetStagingState() => new();

        public IReadOnlyList<GearSlotInfo> GetGearSlots() => [];

        public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now") =>
            Task.FromResult(CompactOutcomes.Skipped);

        public Task<GameProfile> SwitchProfileToAsync(string key)
        {
            SwitchCalls.Add(key);
            if (SwitchError is not null)
            {
                throw SwitchError;
            }

            if (_config.Profiles.TryGetValue(key, out GameProfile? profile))
            {
                _config.ActiveProfileKey = key;
                return Task.FromResult(profile);
            }

            return Task.FromResult(new GameProfile(key, key));
        }

        public Task ResetSessionAsync() => Task.CompletedTask;

        public Task StopSpeakingAsync() => Task.CompletedTask;

        public Task CancelCurrentTurnAsync() => Task.CompletedTask;

        public Task ReloadProfilePromptAsync(string key, string content)
        {
            ReloadCalls.Add((key, content));
            if (ReloadError is not null)
            {
                throw ReloadError;
            }

            if (_config.Profiles.TryGetValue(key, out GameProfile? profile))
            {
                profile.SystemPrompt = content;
            }

            return Task.CompletedTask;
        }

        public void HandleBackendRecycle(string reason)
        {
        }

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingGuides : IGuideService
    {
        public List<(string Key, string Content)> SyncCalls { get; } = [];

        public Exception? SyncError { get; set; }

        public IReadOnlyList<GuideSummary> List(string profileKey) => [];

        public Task<GuideMutation> CreateAsync(string profileKey, GuideWritePayload payload) =>
            throw new NotSupportedException();

        public Task<GuideMutation> UpdateAsync(string profileKey, string guideId, GuideWritePayload payload) =>
            throw new NotSupportedException();

        public Task<GuideMutation> ActivateAsync(string profileKey, string guideId) =>
            throw new NotSupportedException();

        public Task<GuideMutation> DeleteAsync(string profileKey, string guideId) =>
            throw new NotSupportedException();

        public void SyncManualPrompt(string profileKey, string content)
        {
            SyncCalls.Add((profileKey, content));
            if (SyncError is not null)
            {
                throw SyncError;
            }
        }
    }

    private sealed class RecordingSink : IUiEventSink
    {
        private readonly object _gate = new();

        public List<IReadOnlyList<ProfileSummary>> ProfilesUpdates { get; } = [];

        public void EmitProfilesUpdated(IReadOnlyList<ProfileSummary> profiles)
        {
            lock (_gate)
            {
                ProfilesUpdates.Add([.. profiles]);
            }
        }

        public void EmitState(UiState state, PttMode? mode = null, string detail = "", double? startedAt = null)
        {
        }

        public void EmitMicLevel(double level, double elapsedSeconds)
        {
        }

        public void EmitTranscript(
            string turnId,
            string text,
            PttMode mode,
            IReadOnlyList<AttachmentSummary> attachments)
        {
        }

        public void EmitToolStep(string turnId, string label, bool done)
        {
        }

        public void EmitToken(string turnId, string text)
        {
        }

        public void EmitTurnDone(
            string turnId,
            string answer,
            TurnTimings timings,
            string model,
            int turnCount,
            int maxTurns)
        {
        }

        public void EmitStaging(StagingState staging)
        {
        }

        public void EmitClientLog(ClientLogState state)
        {
        }

        public void EmitGearUpdated(IReadOnlyList<GearSlotInfo> slots, string? savedSlot = null)
        {
        }

        public void EmitProfileChanged(
            string activeKey,
            IReadOnlyList<ProfileSummary> profiles,
            int turnCount,
            int maxTurns)
        {
        }

        public void EmitEngine(EngineStatus engine)
        {
        }

        public void EmitError(UiErrorInfo? error)
        {
        }

        public void EmitSessionReset(int turnCount, int maxTurns)
        {
        }

        public void EmitMemoryUpdated(
            MemoryView memory,
            IReadOnlyList<MemoryChangeInfo> changes,
            string? turnId = null,
            bool handoffProvided = false,
            HandoffInfo? handoff = null)
        {
        }

        public void EmitCompaction(
            CompactionState state,
            HandoffInfo? handoff = null,
            int? turnCount = null,
            int? maxTurns = null,
            CompactionMarker? marker = null)
        {
        }
    }
}
