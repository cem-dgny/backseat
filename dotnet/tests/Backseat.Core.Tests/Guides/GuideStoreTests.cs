using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Guides;

public sealed class GuideStoreTests
{
    [Fact]
    public void List_autoseeds_from_existing_prompt()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.Poe2Prompt);
        var clock = new FakeClock { UnixSecondsValue = 1234.5 };
        GuideStore store = GuideTestSupport.CreateStore(temp, clock: clock);

        GuideListState state = store.ListState("poe2");

        Assert.Equal("poe2", state.ProfileKey);
        GuideSummary guide = Assert.Single(state.Guides);
        Assert.Equal(guide.Id, state.ActiveGuideId);
        Assert.Matches("^[a-z0-9][a-z0-9_-]{0,63}$", guide.Id);
        Assert.Equal("[1.0] ED Contagion Lich League Starter", guide.Name);
        Assert.Equal("Saved in this profile", guide.Source);
        Assert.Equal(1234.5, guide.UpdatedAt);
        Assert.Equal(Encoding.UTF8.GetByteCount(GuideTestSupport.Poe2Prompt), guide.SizeBytes);
        Assert.True(guide.IsActive);

        string guideDir = Path.Combine(temp.Root, "profiles", "guides", "poe2");
        string guidePath = Path.Combine(guideDir, guide.Id + ".md");
        Assert.Equal(GuideTestSupport.Poe2Prompt, File.ReadAllText(guidePath));

        using JsonDocument index = JsonDocument.Parse(File.ReadAllText(Path.Combine(guideDir, "index.json")));
        Assert.Equal(guide.Id, index.RootElement.GetProperty("active_id").GetString());
        JsonElement entry = Assert.Single(index.RootElement.GetProperty("guides").EnumerateArray());
        Assert.Equal(guide.Id, entry.GetProperty("id").GetString());
        Assert.Equal(guide.Name, entry.GetProperty("name").GetString());
        Assert.Equal("Saved in this profile", entry.GetProperty("source").GetString());
        Assert.Equal(1234.5, entry.GetProperty("updated_at").GetDouble());
        Assert.Equal(guide.Id + ".md", entry.GetProperty("filename").GetString());
    }

    [Fact]
    public void List_is_empty_for_base_only_or_missing_prompt()
    {
        using (var temp = new TempDirectory())
        {
            temp.WriteFile("profiles/poe2.md", GuideTestSupport.GeneralPrompt);
            GuideStore store = GuideTestSupport.CreateStore(temp);

            GuideListState state = store.ListState("poe2");

            Assert.Null(state.ActiveGuideId);
            Assert.Empty(state.Guides);
            Assert.False(File.Exists(Path.Combine(temp.Root, "profiles", "guides", "poe2", "index.json")));
        }

        using (var temp = new TempDirectory())
        {
            GuideStore store = GuideTestSupport.CreateStore(temp);

            GuideListState state = store.ListState("poe2");

            Assert.Null(state.ActiveGuideId);
            Assert.Empty(state.Guides);
        }
    }

    [Fact]
    public void List_rejects_unknown_profile_and_prompt_outside_workspace()
    {
        using var temp = new TempDirectory();
        Dictionary<string, GameProfile> profiles = GuideTestSupport.CreateProfiles();
        GuideStore store = GuideTestSupport.CreateStore(temp, profiles);

        GuideNotFoundException unknown = Assert.Throws<GuideNotFoundException>(() => store.List("unknown"));
        Assert.Equal(404, unknown.StatusCode);

        string outside = Path.Combine(
            Path.GetDirectoryName(temp.Root)!,
            $"{Path.GetFileName(temp.Root)}-outside.md");
        File.WriteAllText(outside, "# Outside\n## Active Build: Bad\n");
        try
        {
            profiles["poe2"].PromptFile = outside;

            GuidePathException escaped = Assert.Throws<GuidePathException>(() => store.List("poe2"));
            Assert.Equal(403, escaped.StatusCode);
            Assert.Equal("Profile path is outside the workspace", escaped.Message);
            Assert.StartsWith("# Outside", File.ReadAllText(outside), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void Prompt_file_resolving_to_workspace_root_is_rejected()
    {
        using var temp = new TempDirectory();
        Dictionary<string, GameProfile> profiles = GuideTestSupport.CreateProfiles();
        profiles["poe2"].PromptFile = ".";
        GuideStore store = GuideTestSupport.CreateStore(temp, profiles);

        GuidePathException error = Assert.Throws<GuidePathException>(() => store.List("poe2"));
        Assert.Equal(403, error.StatusCode);
        Assert.Equal("Profile path is outside the workspace", error.Message);
    }

    [Fact]
    public async Task Create_preserves_base_header_reloads_and_dedupes()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.BaseWithBuild);
        var reloads = new List<(string Key, string Content)>();
        GuideStore store = GuideTestSupport.CreateStore(
            temp,
            onPromptUpdated: (key, content) =>
            {
                reloads.Add((key, content));
                return Task.CompletedTask;
            });

        GuideMutation first = await store.CreateAsync(
            "poe2",
            new GuideWritePayload
            {
                Name = "My New Build",
                Content = "### Skill & Support Progression\n- Essence Drain",
                Source = "paste",
            });

        GuideSummary guide = Assert.IsType<GuideSummary>(first.Guide);
        Assert.Equal("my-new-build", guide.Id);
        Assert.Equal("My New Build", guide.Name);
        Assert.Equal("paste", guide.Source);
        Assert.True(guide.IsActive);
        Assert.Equal(Encoding.UTF8.GetByteCount(first.Content), guide.SizeBytes);
        Assert.Equal(guide.Id, first.ActiveGuideId);
        Assert.Single(first.Guides);
        Assert.Equal(guide, first.Guides[0]);
        Assert.True(first.PromptChanged);
        Assert.Null(first.DeletedId);

        string content = first.Content;
        Assert.StartsWith(
            "# Custom Base Header\n\n## Voice & Response Style\nOld voice rules.",
            content,
            StringComparison.Ordinal);
        Assert.Contains("Essence Drain", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Old body.", content, StringComparison.Ordinal);
        Assert.EndsWith("\n", content, StringComparison.Ordinal);
        Assert.Equal(content, File.ReadAllText(Path.Combine(temp.Root, "profiles", "poe2.md")));
        Assert.Equal(
            content,
            File.ReadAllText(Path.Combine(temp.Root, "profiles", "guides", "poe2", "my-new-build.md")));
        Assert.Equal(("poe2", content), Assert.Single(reloads));

        GuideMutation second = await store.CreateAsync(
            "poe2",
            new GuideWritePayload
            {
                Name = "My New Build",
                Content = "Second body",
                Activate = false,
            });

        Assert.Equal("my-new-build-2", second.Guide!.Id);
        Assert.Equal(guide.Id, second.ActiveGuideId);
        Assert.Equal(2, second.Guides.Count);
        Assert.Equal(content, second.Content);
        Assert.False(second.PromptChanged);
        Assert.Equal(content, File.ReadAllText(Path.Combine(temp.Root, "profiles", "poe2.md")));
        Assert.Single(reloads);
    }

    [Fact]
    public async Task Create_rejects_empty_and_unknown_profile_and_missing_prompt_file()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.BaseWithBuild);
        Dictionary<string, GameProfile> profiles = GuideTestSupport.CreateProfiles();
        profiles["noprompt"] = new GameProfile("noprompt", "No Prompt") { PromptFile = "" };
        GuideStore store = GuideTestSupport.CreateStore(temp, profiles);

        await Assert.ThrowsAsync<GuideNotFoundException>(() => store.CreateAsync(
            "unknown",
            new GuideWritePayload { Content = "x" }));

        GuideWritePayload[] emptyPayloads =
        [
            new(),
            new() { Content = "   " },
            new() { Files = [] },
            new() { Content = "" },
        ];
        foreach (GuideWritePayload payload in emptyPayloads)
        {
            GuideValidationException error = await Assert.ThrowsAsync<GuideValidationException>(
                () => store.CreateAsync("poe2", payload));
            Assert.Equal(400, error.StatusCode);
            Assert.Equal("Guide content or files must not be empty", error.Message);
        }

        GuideValidationException noPrompt = await Assert.ThrowsAsync<GuideValidationException>(
            () => store.CreateAsync(
                "noprompt",
                new GuideWritePayload { Content = "Body", Activate = true }));
        Assert.Equal("Profile has no prompt_file configured", noPrompt.Message);
    }

    [Fact]
    public async Task Inactive_create_activate_and_switch()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.GeneralPrompt);
        var reloads = new List<(string Key, string Content)>();
        GuideStore store = GuideTestSupport.CreateStore(
            temp,
            onPromptUpdated: (key, content) =>
            {
                reloads.Add((key, content));
                return Task.CompletedTask;
            });

        GuideMutation first = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = "First", Content = "First body", Activate = false });

        Assert.Null(first.ActiveGuideId);
        Assert.Equal("first", first.Guides[0].Id);
        Assert.False(first.Guides[0].IsActive);
        Assert.False(first.PromptChanged);
        Assert.Equal(
            GuideTestSupport.GeneralPrompt,
            File.ReadAllText(Path.Combine(temp.Root, "profiles", "poe2.md")));
        Assert.Empty(reloads);

        GuideMutation second = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = "Second", Content = "Second body" });

        Assert.Equal("second", second.ActiveGuideId);
        Assert.Contains("Second body", second.Content, StringComparison.Ordinal);
        Assert.True(second.PromptChanged);
        Assert.Single(reloads);

        GuideMutation switched = await store.ActivateAsync("poe2", "first");

        Assert.Equal("first", switched.ActiveGuideId);
        Assert.Contains("First body", switched.Content, StringComparison.Ordinal);
        Assert.Equal(switched.Content, File.ReadAllText(Path.Combine(temp.Root, "profiles", "poe2.md")));
        Assert.True(switched.Guide!.IsActive);
        Assert.Equal(2, reloads.Count);

        await Assert.ThrowsAsync<GuideNotFoundException>(() => store.ActivateAsync("poe2", "missing"));
        await Assert.ThrowsAsync<GuideValidationException>(() => store.ActivateAsync("poe2", "bad.id"));
    }

    [Fact]
    public async Task Update_active_inactive_metadata_and_errors()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.BaseWithBuild);
        var reloads = new List<(string Key, string Content)>();
        GuideStore store = GuideTestSupport.CreateStore(
            temp,
            onPromptUpdated: (key, content) =>
            {
                reloads.Add((key, content));
                return Task.CompletedTask;
            });

        GuideMutation created = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = "Active Guide", Content = "Active body" });
        string activeId = created.Guide!.Id;
        GuideMutation other = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = "Other Guide", Content = "Other body", Activate = false });
        string otherId = other.Guide!.Id;
        int reloadCount = reloads.Count;

        GuideMutation updated = await store.UpdateAsync(
            "poe2",
            activeId,
            new GuideWritePayload
            {
                Name = "Renamed Active",
                Content = "Replaced active body",
                Source = "manual edit",
            });

        Assert.Equal("Renamed Active", updated.Guide!.Name);
        Assert.Equal("manual edit", updated.Guide.Source);
        Assert.Contains("Replaced active body", updated.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("Active body", updated.Content, StringComparison.Ordinal);
        Assert.Contains("## Voice & Response Style", updated.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("# Custom Base Header", updated.Content, StringComparison.Ordinal);
        Assert.Equal(updated.Content, File.ReadAllText(Path.Combine(temp.Root, "profiles", "poe2.md")));
        Assert.True(updated.PromptChanged);
        Assert.Equal(reloadCount + 1, reloads.Count);

        GuideMutation inactive = await store.UpdateAsync(
            "poe2",
            otherId,
            new GuideWritePayload { Content = "Replaced other body" });

        Assert.Equal("Other Guide", inactive.Guide!.Name);
        Assert.Equal(updated.Content, inactive.Content);
        Assert.False(inactive.PromptChanged);
        Assert.Equal(reloadCount + 1, reloads.Count);
        string otherFile = Path.Combine(temp.Root, "profiles", "guides", "poe2", otherId + ".md");
        Assert.Contains("Replaced other body", File.ReadAllText(otherFile), StringComparison.Ordinal);

        GuideMutation metadata = await store.UpdateAsync(
            "poe2",
            otherId,
            new GuideWritePayload { Name = "Metadata Only" });

        Assert.Equal("Metadata Only", metadata.Guide!.Name);
        Assert.False(metadata.PromptChanged);

        await Assert.ThrowsAsync<GuideNotFoundException>(() => store.UpdateAsync(
            "poe2",
            "missing",
            new GuideWritePayload { Content = "x" }));
        await Assert.ThrowsAsync<GuideValidationException>(() => store.UpdateAsync(
            "poe2",
            "bad.id",
            new GuideWritePayload { Content = "x" }));

        GuideWritePayload[] emptyPayloads =
        [
            new() { Content = "  " },
            new() { Content = "", Files = [] },
            new() { Files = [] },
        ];
        foreach (GuideWritePayload payload in emptyPayloads)
        {
            await Assert.ThrowsAsync<GuideValidationException>(
                () => store.UpdateAsync("poe2", activeId, payload));
        }
    }

    [Fact]
    public async Task Update_with_files_updates_source_from_file_names()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.GeneralPrompt);
        GuideStore store = GuideTestSupport.CreateStore(temp);

        GuideMutation created = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = "Guide", Content = "Body", Source = "initial" });
        string guideId = created.Guide!.Id;

        GuideMutation updated = await store.UpdateAsync(
            "poe2",
            guideId,
            new GuideWritePayload
            {
                Files =
                [
                    new GuideFilePayload { Name = "a.md", Content = "Part A" },
                    new GuideFilePayload { Name = " b.txt ", Content = "Part B" },
                ],
            });

        Assert.Equal("Imported file", updated.Guide!.Source);
        Assert.Contains("Part A", updated.Content, StringComparison.Ordinal);
        Assert.Contains("Part B", updated.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SyncManualPrompt_updates_active_guide_and_timestamp()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.BaseWithBuild);
        var clock = new FakeClock { UnixSecondsValue = 1500.0 };
        GuideStore store = GuideTestSupport.CreateStore(temp, clock: clock);

        GuideMutation created = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = "Active Guide", Content = "Active body" });
        string activeId = created.Guide!.Id;
        clock.UnixSecondsValue = 2000.0;

        const string manual =
            "# Manual Prompt\n\n## Voice & Response Style\nManual voice rules.\n";
        store.SyncManualPrompt("poe2", manual);

        string guideFile = Path.Combine(
            temp.Root,
            "profiles",
            "guides",
            "poe2",
            activeId + ".md");
        Assert.Equal(manual, File.ReadAllText(guideFile));

        GuideSummary listed = Assert.Single(store.List("poe2"));
        Assert.Equal(Encoding.UTF8.GetByteCount(manual), listed.SizeBytes);
        Assert.Equal(2000.0, listed.UpdatedAt);

        using JsonDocument index = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(temp.Root, "profiles", "guides", "poe2", "index.json")));
        JsonElement entry = Assert.Single(index.RootElement.GetProperty("guides").EnumerateArray());
        Assert.Equal(2000.0, entry.GetProperty("updated_at").GetDouble());
    }

    [Fact]
    public async Task SyncManualPrompt_noops_for_missing_or_corrupt_index_and_missing_active()
    {
        using (var temp = new TempDirectory())
        {
            GuideStore store = GuideTestSupport.CreateStore(temp);
            store.SyncManualPrompt("poe2", "content");
            Assert.False(Directory.Exists(Path.Combine(temp.Root, "profiles", "guides", "poe2")));
        }

        using (var temp = new TempDirectory())
        {
            temp.WriteFile("profiles/poe2.md", GuideTestSupport.GeneralPrompt);
            GuideStore store = GuideTestSupport.CreateStore(temp);
            GuideMutation inactive = await store.CreateAsync(
                "poe2",
                new GuideWritePayload { Name = "Inactive", Content = "Original", Activate = false });
            string guideFile = Path.Combine(
                temp.Root,
                "profiles",
                "guides",
                "poe2",
                inactive.Guide!.Id + ".md");

            store.SyncManualPrompt("poe2", "Changed");
            Assert.Contains("Original", File.ReadAllText(guideFile), StringComparison.Ordinal);

            string indexFile = Path.Combine(temp.Root, "profiles", "guides", "poe2", "index.json");
            File.WriteAllText(indexFile, "{broken");
            store.SyncManualPrompt("poe2", "Changed again");
            Assert.Equal("{broken", File.ReadAllText(indexFile));
        }

        using (var temp = new TempDirectory())
        {
            string guideDir = temp.CreateDirectory("profiles", "guides", "poe2");
            File.WriteAllText(
                Path.Combine(guideDir, "index.json"),
                "{\"active_id\":\"missing\",\"guides\":[{\"id\":\"other\"}]}");
            GuideStore store = GuideTestSupport.CreateStore(temp);
            store.SyncManualPrompt("poe2", "Changed");
            Assert.False(File.Exists(Path.Combine(guideDir, "missing.md")));
            Assert.False(File.Exists(Path.Combine(guideDir, "other.md")));
        }
    }

    [Fact]
    public async Task Delete_switches_next_and_resets_last()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.BaseWithBuild);
        var reloads = new List<(string Key, string Content)>();
        GuideStore store = GuideTestSupport.CreateStore(
            temp,
            onPromptUpdated: (key, content) =>
            {
                reloads.Add((key, content));
                return Task.CompletedTask;
            });

        foreach (string name in new[] { "First", "Second", "Third" })
        {
            await store.CreateAsync(
                "poe2",
                new GuideWritePayload
                {
                    Name = name,
                    Content = $"{name} body",
                    Activate = name == "First",
                });
        }

        GuideListState listed = store.ListState("poe2");
        Assert.Equal(["first", "second", "third"], listed.Guides.Select(guide => guide.Id).ToArray());
        Assert.Equal("first", listed.ActiveGuideId);
        int reloadCount = reloads.Count;

        GuideMutation middle = await store.DeleteAsync("poe2", "second");

        Assert.Equal("second", middle.DeletedId);
        Assert.Equal("first", middle.ActiveGuideId);
        Assert.Equal(2, middle.Guides.Count);
        Assert.False(middle.PromptChanged);
        Assert.Equal(reloadCount, reloads.Count);

        GuideMutation deletedActive = await store.DeleteAsync("poe2", "first");

        Assert.Equal("first", deletedActive.DeletedId);
        Assert.Equal("third", deletedActive.ActiveGuideId);
        Assert.Contains("Third body", deletedActive.Content, StringComparison.Ordinal);
        Assert.True(deletedActive.PromptChanged);
        Assert.Equal(
            deletedActive.Content,
            File.ReadAllText(Path.Combine(temp.Root, "profiles", "poe2.md")));
        Assert.Equal(reloadCount + 1, reloads.Count);

        GuideMutation last = await store.DeleteAsync("poe2", "third");

        Assert.Equal("third", last.DeletedId);
        Assert.Null(last.ActiveGuideId);
        Assert.Empty(last.Guides);
        Assert.Contains("## Voice & Response Style", last.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("Third body", last.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("## Active Build:", last.Content, StringComparison.Ordinal);
        Assert.Equal(last.Content, File.ReadAllText(Path.Combine(temp.Root, "profiles", "poe2.md")));
        Assert.True(last.PromptChanged);
        Assert.Equal(reloadCount + 2, reloads.Count);

        using JsonDocument index = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(temp.Root, "profiles", "guides", "poe2", "index.json")));
        Assert.Equal(JsonValueKind.Null, index.RootElement.GetProperty("active_id").ValueKind);
        Assert.Empty(index.RootElement.GetProperty("guides").EnumerateArray());

        await Assert.ThrowsAsync<GuideNotFoundException>(() => store.DeleteAsync("poe2", "third"));
        await Assert.ThrowsAsync<GuideValidationException>(() => store.DeleteAsync("poe2", "bad.id"));
    }

    [Fact]
    public async Task Mobalytics_build_json_upload_formats_markdown()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.GeneralPrompt);
        var reloads = new List<(string Key, string Content)>();
        GuideStore store = GuideTestSupport.CreateStore(
            temp,
            onPromptUpdated: (key, content) =>
            {
                reloads.Add((key, content));
                return Task.CompletedTask;
            });
        string json = GuideTestSupport.ReadFixture("mobalytics.build.json");

        GuideMutation created = await store.CreateAsync(
            "poe2",
            new GuideWritePayload
            {
                Files = [new GuideFilePayload { Name = "ed-lich.build", Content = json }],
            });

        Assert.Equal("ED Contagion Lich", created.Guide!.Name);
        Assert.Equal("Imported file", created.Guide.Source);
        string content = created.Content;
        Assert.Contains("## Active Build: ED Contagion Lich", content, StringComparison.Ordinal);
        Assert.Contains("### Skill & Support Progression", content, StringComparison.Ordinal);
        Assert.Contains("### Passives", content, StringComparison.Ordinal);
        Assert.Contains("### Gear & Mod Priorities", content, StringComparison.Ordinal);
        Assert.Contains("Essence Drain", content, StringComparison.Ordinal);
        Assert.Contains("Swift Affliction", content, StringComparison.Ordinal);
        Assert.Contains("Contagion", content, StringComparison.Ordinal);
        Assert.Contains("Unleash", content, StringComparison.Ordinal);
        Assert.Contains("Magnified Effect", content, StringComparison.Ordinal);
        Assert.Contains("Whispers of Doom", content, StringComparison.Ordinal);
        Assert.Contains("Chaos Mastery", content, StringComparison.Ordinal);
        Assert.Contains("Eldritch Battery", content, StringComparison.Ordinal);
        Assert.Contains("Weapon1", content, StringComparison.Ordinal);
        Assert.Contains("Withered Wand", content, StringComparison.Ordinal);
        Assert.Contains("Blight Spire", content, StringComparison.Ordinal);
        Assert.Contains("Ghostwrithe", content, StringComparison.Ordinal);
        Assert.Contains("+100 to maximum Energy Shield", content, StringComparison.Ordinal);
        Assert.Contains("DEADRABB1T", content, StringComparison.Ordinal);
        Assert.Contains("Lich", content, StringComparison.Ordinal);
        Assert.Contains("mobalytics.gg", content, StringComparison.Ordinal);
        Assert.DoesNotContain("skillGroups", content, StringComparison.Ordinal);
        Assert.Contains("## Voice & Response Style", content, StringComparison.Ordinal);
        Assert.Equal(("poe2", content), Assert.Single(reloads));

        GuideMutation pasted = await store.CreateAsync(
            "poe2",
            new GuideWritePayload
            {
                Name = "Pasted Build",
                Content = json,
                Activate = false,
            });
        string pastedFile = Path.Combine(
            temp.Root,
            "profiles",
            "guides",
            "poe2",
            pasted.Guide!.Id + ".md");
        Assert.Contains(
            "## Active Build: ED Contagion Lich",
            File.ReadAllText(pastedFile),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plain_markdown_files_are_combined()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.GeneralPrompt);
        GuideStore store = GuideTestSupport.CreateStore(temp);

        GuideMutation created = await store.CreateAsync(
            "poe2",
            new GuideWritePayload
            {
                Files =
                [
                    new GuideFilePayload { Name = "part1.md", Content = "Part One Text" },
                    new GuideFilePayload { Name = "part2.txt", Content = "Part Two Text" },
                ],
            });

        string content = created.Content;
        Assert.Contains("Part One Text", content, StringComparison.Ordinal);
        Assert.Contains("Part Two Text", content, StringComparison.Ordinal);
        Assert.True(
            content.IndexOf("Part One Text", StringComparison.Ordinal)
            < content.IndexOf("Part Two Text", StringComparison.Ordinal));
        Assert.Contains("## Voice & Response Style", content, StringComparison.Ordinal);
        Assert.Equal("Imported file", created.Guide!.Source);
    }

    [Fact]
    public async Task Index_json_uses_two_space_indent_unescaped_unicode_and_trailing_newline()
    {
        using var temp = new TempDirectory();
        GuideStore store = GuideTestSupport.CreateStore(temp);

        await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = "Bj\u00f6rn Guide", Content = "Body", Activate = false });

        string raw = File.ReadAllText(Path.Combine(
            temp.Root,
            "profiles",
            "guides",
            "poe2",
            "index.json"));
        Assert.EndsWith("\n", raw, StringComparison.Ordinal);
        Assert.Contains("\n  \"active_id\": null,", raw, StringComparison.Ordinal);
        Assert.Contains("\n  \"guides\": [\n    {", raw, StringComparison.Ordinal);
        Assert.Contains("\"name\": \"Bj\u00f6rn Guide\"", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u00f6", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Default_base_headers_match_companion_templates()
    {
        using (var temp = new TempDirectory())
        {
            Dictionary<string, GameProfile> profiles = GuideTestSupport.CreateProfiles();
            profiles["poe2"].PromptFile = "profiles/poe2.md";
            GuideStore store = GuideTestSupport.CreateStore(temp, profiles);

            GuideMutation created = await store.CreateAsync(
                "poe2",
                new GuideWritePayload { Content = "Body" });

            Assert.StartsWith(
                "# Path of Exile 2 Companion Profile\n\n## Voice & Response Style",
                created.Content,
                StringComparison.Ordinal);
            Assert.Equal(
                GuideTestSupport.ReadFixture("default-poe2-header.txt") + "\n\nBody\n",
                created.Content);
        }

        using (var temp = new TempDirectory())
        {
            Dictionary<string, GameProfile> profiles = GuideTestSupport.CreateProfiles();
            profiles["general"].PromptFile = "profiles/general.md";
            GuideStore store = GuideTestSupport.CreateStore(temp, profiles);

            GuideMutation created = await store.CreateAsync(
                "general",
                new GuideWritePayload { Content = "Body" });

            Assert.StartsWith(
                "# General Gaming Companion Profile\n\n## Voice & Response Style",
                created.Content,
                StringComparison.Ordinal);
            Assert.Equal(
                GuideTestSupport.ReadFixture("default-general-header.txt") + "\n\nBody\n",
                created.Content);
        }

        using (var temp = new TempDirectory())
        {
            var profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
            {
                ["diablo"] = new GameProfile("diablo", "Diablo IV")
                {
                    PromptFile = "profiles/diablo.md",
                },
            };
            GuideStore store = GuideTestSupport.CreateStore(temp, profiles);

            GuideMutation created = await store.CreateAsync(
                "diablo",
                new GuideWritePayload { Content = "Body" });

            Assert.StartsWith(
                "# Diablo IV Companion Profile\n\n## Voice & Response Style\n"
                + "You are a concise, knowledgeable voice gaming companion for Diablo IV.",
                created.Content,
                StringComparison.Ordinal);
            Assert.EndsWith(
                "- Keep answers direct and free of filler.\n\nBody\n",
                created.Content,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Unique_slug_truncates_and_handles_non_ascii_names()
    {
        using var temp = new TempDirectory();
        GuideStore store = GuideTestSupport.CreateStore(temp);
        string longName = new('A', 80);
        longName += new string(' ', 1) + "Guide";

        GuideMutation first = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = longName, Content = "Body", Activate = false });
        GuideMutation second = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = longName, Content = "Body", Activate = false });

        Assert.Equal(64, first.Guide!.Id.Length);
        Assert.True(second.Guide!.Id.Length <= 64);
        Assert.EndsWith("-2", second.Guide.Id, StringComparison.Ordinal);
        Assert.NotEqual(first.Guide.Id, second.Guide.Id);
        Assert.True(GuidePath.IsValidGuideId(first.Guide.Id));
        Assert.True(GuidePath.IsValidGuideId(second.Guide.Id));

        GuideMutation unicode = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = "\u00dcber Caf\u00e9!!!", Content = "Body", Activate = false });
        Assert.Equal("uber-cafe", unicode.Guide!.Id);
    }

    [Fact]
    public async Task Injected_atomic_file_store_receives_guide_index_and_prompt_writes()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.BaseWithBuild);
        var recorder = new RecordingFileStore();
        GuideStore store = GuideTestSupport.CreateStore(temp, fileStore: recorder);

        GuideMutation created = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = "Tracked", Content = "Body" });

        string guidePath = Path.Combine(temp.Root, "profiles", "guides", "poe2", "tracked.md");
        string indexPath = Path.Combine(temp.Root, "profiles", "guides", "poe2", "index.json");
        string promptPath = Path.Combine(temp.Root, "profiles", "poe2.md");
        Assert.Contains(guidePath, recorder.Writes.Select(write => write.Path));
        Assert.Contains(indexPath, recorder.Writes.Select(write => write.Path));
        Assert.Contains(promptPath, recorder.Writes.Select(write => write.Path));
        Assert.Equal(
            created.Content,
            recorder.Writes.Single(write => write.Path == guidePath).Content);
        Assert.Equal(
            created.Content,
            recorder.Writes.Single(write => write.Path == promptPath).Content);
    }

    [Fact]
    public async Task Index_reading_tolerates_corrupt_and_drops_invalid_entries()
    {
        using var temp = new TempDirectory();
        string guideDir = temp.CreateDirectory("profiles", "guides", "poe2");
        string indexPath = Path.Combine(guideDir, "index.json");
        GuideStore store = GuideTestSupport.CreateStore(temp);

        File.WriteAllText(indexPath, "{broken");
        GuideListState corrupt = store.ListState("poe2");
        Assert.Null(corrupt.ActiveGuideId);
        Assert.Empty(corrupt.Guides);

        File.WriteAllText(indexPath, "[]");
        Assert.Empty(store.List("poe2"));

        File.WriteAllText(
            indexPath,
            """
{
  "active_id": "valid-guide",
  "guides": [
    {"id": "valid-guide", "name": "Valid", "source": "src", "updated_at": "42.5", "filename": "weird.md"},
    {"id": "valid-guide", "name": "Duplicate"},
    {"id": "Bad.ID", "name": "Bad"},
    {"id": "missing-name", "updated_at": "nope"},
    {"id": 123, "name": null, "updated_at": 7},
    "not-an-object",
    {"id": "empty-name", "name": "", "source": null, "updated_at": true}
  ]
}
""");

        GuideListState state = store.ListState("poe2");

        Assert.Equal("valid-guide", state.ActiveGuideId);
        Assert.Equal(
            ["valid-guide", "missing-name", "123", "empty-name"],
            state.Guides.Select(guide => guide.Id).ToArray());
        Assert.Equal("Valid", state.Guides[0].Name);
        Assert.Equal(42.5, state.Guides[0].UpdatedAt);
        Assert.True(state.Guides[0].IsActive);
        Assert.Equal("missing-name", state.Guides[1].Name);
        Assert.Equal(0.0, state.Guides[1].UpdatedAt);
        Assert.Equal("123", state.Guides[2].Name);
        Assert.Equal(7.0, state.Guides[2].UpdatedAt);
        Assert.Equal("empty-name", state.Guides[3].Name);
        Assert.Equal(1.0, state.Guides[3].UpdatedAt);
        Assert.False(state.Guides[3].IsActive);

        File.WriteAllText(
            indexPath,
            "{\"active_id\":\"missing\",\"guides\":[{\"id\":\"valid-guide\",\"name\":\"Valid\"}]}");
        GuideListState missingActive = store.ListState("poe2");
        Assert.Null(missingActive.ActiveGuideId);
        Assert.False(missingActive.Guides[0].IsActive);
    }

    [Fact]
    public async Task Prompt_and_guide_reads_normalize_newlines()
    {
        using var temp = new TempDirectory();
        string crlf = GuideTestSupport.Poe2Prompt.Replace("\n", "\r\n", StringComparison.Ordinal);
        temp.WriteFile("profiles/poe2.md", crlf);
        GuideStore store = GuideTestSupport.CreateStore(temp);

        GuideListState state = store.ListState("poe2");
        GuideSummary guide = Assert.Single(state.Guides);
        string guideFile = Path.Combine(
            temp.Root,
            "profiles",
            "guides",
            "poe2",
            guide.Id + ".md");
        Assert.Equal(GuideTestSupport.Poe2Prompt, File.ReadAllText(guideFile));

        File.WriteAllText(guideFile, "## Active Build: Manual\r\n- Body\r\n");
        GuideMutation switched = await store.ActivateAsync("poe2", guide.Id);

        Assert.Equal("## Active Build: Manual\n- Body\n", switched.Content);
        Assert.Equal(
            switched.Content,
            File.ReadAllText(Path.Combine(temp.Root, "profiles", "poe2.md")));
    }

    [Theory]
    [InlineData("bad.id")]
    [InlineData("Bad-ID")]
    [InlineData(".hidden")]
    [InlineData("trail ")]
    [InlineData("")]
    [InlineData("a/b")]
    public async Task Invalid_guide_ids_are_rejected_without_writing(string guideId)
    {
        using var temp = new TempDirectory();
        GuideStore store = GuideTestSupport.CreateStore(temp);

        await Assert.ThrowsAsync<GuideValidationException>(() => store.UpdateAsync(
            "poe2",
            guideId,
            new GuideWritePayload { Content = "x" }));
        await Assert.ThrowsAsync<GuideValidationException>(() => store.ActivateAsync("poe2", guideId));
        await Assert.ThrowsAsync<GuideValidationException>(() => store.DeleteAsync("poe2", guideId));
        Assert.False(File.Exists(Path.Combine(temp.Root, "profiles", "guides", "evil.md")));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("c:drive")]
    [InlineData("with\0nul")]
    public void Profile_key_traversal_is_rejected(string profileKey)
    {
        using var temp = new TempDirectory();
        var profile = new GameProfile(profileKey, "Evil") { PromptFile = "profiles/evil.md" };
        var store = new GuideStore(temp.Root, _ => profile);

        GuidePathException error = Assert.Throws<GuidePathException>(() => store.List(profileKey));
        Assert.Equal(403, error.StatusCode);
        Assert.Equal("Invalid profile key for guides", error.Message);
    }

    private static string ProfileSectionPrompt()
    {
        return GuideTestSupport.BaseWithBuild
            + "\n## Player Profile\n"
            + "<!-- backseat:player-profile:start -->\n"
            + "- New to PoE2\n"
            + "- No spoilers\n"
            + "<!-- backseat:player-profile:end -->\n";
    }

    [Fact]
    public async Task SyncPromptFile_preserves_player_profile_across_switching_and_deleting_guides()
    {
        using var temp = new TempDirectory();
        string promptPath = temp.WriteFile("profiles/poe2.md", ProfileSectionPrompt());
        GuideStore store = GuideTestSupport.CreateStore(temp);

        GuideMutation first = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = "First", Content = "First body" });
        string firstId = first.Guide!.Id;
        GuideMutation second = await store.CreateAsync(
            "poe2",
            new GuideWritePayload { Name = "Second", Content = "Second body", Activate = false });

        foreach (string id in new[] { firstId, second.Guide!.Id })
        {
            string guideFile = Path.Combine(temp.Root, "profiles", "guides", "poe2", id + ".md");
            string guideText = File.ReadAllText(guideFile);
            Assert.DoesNotContain("## Player Profile", guideText, StringComparison.Ordinal);
            Assert.DoesNotContain("New to PoE2", guideText, StringComparison.Ordinal);
        }

        string afterCreate = File.ReadAllText(promptPath);
        Assert.Contains("## Player Profile", afterCreate, StringComparison.Ordinal);
        Assert.Contains("- New to PoE2", afterCreate, StringComparison.Ordinal);
        Assert.Contains("- No spoilers", afterCreate, StringComparison.Ordinal);
        Assert.DoesNotContain("- New to PoE2", first.Content, StringComparison.Ordinal);

        await store.ActivateAsync("poe2", second.Guide.Id);
        string afterSwitch = File.ReadAllText(promptPath);
        Assert.Contains("- New to PoE2", afterSwitch, StringComparison.Ordinal);
        Assert.Contains("- No spoilers", afterSwitch, StringComparison.Ordinal);
        Assert.Contains("Second body", afterSwitch, StringComparison.Ordinal);

        await store.DeleteAsync("poe2", firstId);
        await store.DeleteAsync("poe2", second.Guide.Id);
        string afterDeleteAll = File.ReadAllText(promptPath);
        Assert.Contains("## Player Profile", afterDeleteAll, StringComparison.Ordinal);
        Assert.Contains("- New to PoE2", afterDeleteAll, StringComparison.Ordinal);
        Assert.Contains("- No spoilers", afterDeleteAll, StringComparison.Ordinal);
        Assert.DoesNotContain("## Active Build:", afterDeleteAll, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Guide_files_never_receive_player_profile_section()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.GeneralPrompt);
        GuideStore store = GuideTestSupport.CreateStore(temp);

        GuideMutation created = await store.CreateAsync(
            "poe2",
            new GuideWritePayload
            {
                Name = "With Profile",
                Content = "# Header\n\n## Player Profile\n- Should be stripped\n\n## Build\nBody\n",
            });
        string guideFile = Path.Combine(
            temp.Root,
            "profiles",
            "guides",
            "poe2",
            created.Guide!.Id + ".md");
        string guideText = File.ReadAllText(guideFile);
        Assert.DoesNotContain("## Player Profile", guideText, StringComparison.Ordinal);
        Assert.DoesNotContain("Should be stripped", guideText, StringComparison.Ordinal);
        Assert.Contains("## Build", guideText, StringComparison.Ordinal);

        string manual =
            "# Prompt\n\n## Voice & Response Style\nRules.\n\n"
            + "## Player Profile\n- Manual leak\n";
        store.SyncManualPrompt("poe2", manual);
        string afterManual = File.ReadAllText(guideFile);
        Assert.DoesNotContain("## Player Profile", afterManual, StringComparison.Ordinal);
        Assert.DoesNotContain("Manual leak", afterManual, StringComparison.Ordinal);
        Assert.Contains("Rules.", afterManual, StringComparison.Ordinal);
    }

    [Fact]
    public void Seed_from_prompt_strips_player_profile_from_guide_file()
    {
        using var temp = new TempDirectory();
        string prompt =
            "# Profile\n\n## Active Build: My Build\n- Body line\n\n"
            + "## Player Profile\n"
            + "<!-- backseat:player-profile:start -->\n"
            + "- Seeded bullet\n"
            + "<!-- backseat:player-profile:end -->\n";
        temp.WriteFile("profiles/poe2.md", prompt);
        GuideStore store = GuideTestSupport.CreateStore(temp);

        GuideListState state = store.ListState("poe2");

        GuideSummary guide = Assert.Single(state.Guides);
        string guideFile = Path.Combine(
            temp.Root,
            "profiles",
            "guides",
            "poe2",
            guide.Id + ".md");
        string guideText = File.ReadAllText(guideFile);
        Assert.DoesNotContain("## Player Profile", guideText, StringComparison.Ordinal);
        Assert.DoesNotContain("Seeded bullet", guideText, StringComparison.Ordinal);
        Assert.Contains("Body line", guideText, StringComparison.Ordinal);
        Assert.Equal(prompt, File.ReadAllText(Path.Combine(temp.Root, "profiles", "poe2.md")));
    }

    [Fact]
    public void Friendly_source_labels_scrub_paths_and_map_known_sources()
    {
        Assert.Equal("Saved in this profile", GuideStore.FriendlySourceLabel("profiles/poe2.md"));
        Assert.Equal("Saved in this profile", GuideStore.FriendlySourceLabel(@"C:\Users\player\profiles\poe2.md"));
        Assert.Equal("Imported file", GuideStore.FriendlySourceLabel(@"C:\Users\player\Desktop\Spark Guide.md"));
        Assert.Equal("Imported file", GuideStore.FriendlySourceLabel("Spark Guide.md"));
        Assert.Equal("Imported from pobb.in", GuideStore.FriendlySourceLabel("https://pobb.in/abc123"));
        Assert.Equal("Imported from link", GuideStore.FriendlySourceLabel("https://mobalytics.gg/builds/example"));
        Assert.Equal("Build guide", GuideStore.FriendlySourceLabel(""));
        Assert.Equal("Build guide", GuideStore.FriendlySourceLabel(null));
        Assert.Equal("paste", GuideStore.FriendlySourceLabel("paste"));
    }

    [Fact]
    public void List_scrubs_legacy_raw_source_paths_from_existing_index()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("profiles/poe2.md", GuideTestSupport.GeneralPrompt);
        string guideDir = Path.Combine(temp.Root, "profiles", "guides", "poe2");
        Directory.CreateDirectory(guideDir);
        temp.WriteFile("profiles/guides/poe2/legacy.md", "## Act 1\n### Gear\n- Wand\n");
        temp.WriteFile("profiles/guides/poe2/index.json", """
        {
          "active_id": "legacy",
          "guides": [
            {
              "id": "legacy",
              "name": "Legacy",
              "source": "C:\\Users\\player\\Desktop\\Spark Guide.md",
              "updated_at": 42,
              "filename": "legacy.md"
            }
          ]
        }
        """);
        GuideStore store = GuideTestSupport.CreateStore(temp);

        GuideSummary guide = Assert.Single(store.List("poe2"));

        Assert.Equal("Imported file", guide.Source);
        Assert.DoesNotContain(".md", guide.Source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Users", guide.Source, StringComparison.OrdinalIgnoreCase);
    }
}
