using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class CharacterStoreTests
{
    private static string FixturePath(string name, [CallerFilePath] string sourceFile = "")
    {
        string directory = System.IO.Path.GetDirectoryName(sourceFile)!;
        return System.IO.Path.GetFullPath(
            System.IO.Path.Combine(directory, "..", "Fixtures", "Memory", name));
    }

    private sealed class RecordingFileStore : IAtomicFileStore
    {
        public string? Path { get; private set; }

        public string? Content { get; private set; }

        public void WriteText(string path, string content)
        {
            Path = path;
            Content = content;
        }
    }

    [Fact]
    public void Atomic_write_text_writes_utf8_without_bom_and_leaves_no_temp_files()
    {
        using var temp = new TempDirectory();
        string target = temp.Combine("nested", "file.txt");

        MemoryAtomicFile.WriteText(target, "hello\ncafé\n");

        byte[] bytes = File.ReadAllBytes(target);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal("hello\ncafé\n", Encoding.UTF8.GetString(bytes));
        Assert.Empty(Directory.GetFiles(temp.Combine("nested"), "*.tmp"));
        Assert.Empty(Directory.GetFiles(temp.Combine("nested"), ".*.tmp"));
    }

    [Fact]
    public void Atomic_write_text_cleans_temp_and_preserves_target_on_failure()
    {
        using var temp = new TempDirectory();
        string target = temp.WriteFile("file.txt", "original");
        using (var lockHandle = new FileStream(
                   target,
                   FileMode.Open,
                   FileAccess.ReadWrite,
                   FileShare.None))
        {
            Assert.ThrowsAny<Exception>(() => MemoryAtomicFile.WriteText(target, "replacement"));
        }

        Assert.Equal("original", File.ReadAllText(target));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.tmp"));
    }

    [Fact]
    public void Character_store_round_trip_and_stat_tracking()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("poe2_character.json");
        var store = new CharacterStore(path);
        Assert.Empty(store.Data);
        Assert.Null(store.LoadError);

        var data = new JsonObject
        {
            ["schema"] = "backseat.character/v1",
            ["profile"] = "poe2",
            ["notes"] = new JsonArray(),
        };
        store.Save(data);
        Assert.True(File.Exists(path));
        Assert.True(JsonNode.DeepEquals(data, JsonNode.Parse(File.ReadAllText(path))));
        Assert.False(store.HasChanged());

        string changedText = new JsonObject
        {
            ["schema"] = "backseat.character/v1",
            ["profile"] = "poe2",
            ["notes"] = new JsonArray(),
            ["updated_at"] = "2026-12-16T00:00:00Z",
        }.ToJsonString();
        File.WriteAllText(path, changedText);
        Assert.True(store.HasChanged());
        Assert.True(store.ReloadIfChanged());
        Assert.Equal("2026-12-16T00:00:00Z", store.Data["updated_at"]!.GetValue<string>());
        Assert.False(store.ReloadIfChanged());
    }

    [Fact]
    public void Character_store_uses_injected_atomic_file_store()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("poe2_character.json");
        var fileStore = new RecordingFileStore();
        var store = new CharacterStore(path, fileStore);
        var data = new JsonObject { ["notes"] = new JsonArray() };

        store.Save(data);

        Assert.Equal(path, fileStore.Path);
        Assert.Equal(store.RenderBytes(data), fileStore.Content);
        Assert.True(JsonNode.DeepEquals(data, store.Data));
    }

    [Fact]
    public void Character_store_render_bytes_matches_python_fixture_byte_for_byte()
    {
        string fixtureText = File.ReadAllText(FixturePath("character_roundtrip.json"));
        var parsed = (JsonObject)JsonNode.Parse(fixtureText)!;
        using var temp = new TempDirectory();
        var store = new CharacterStore(temp.Combine("poe2_character.json"));

        string rendered = store.RenderBytes(parsed);
        Assert.Equal(fixtureText, rendered);
        Assert.EndsWith("\n", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void Character_store_sets_aside_corrupt_json_without_overwriting()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("poe2_character.json", "{not valid json");
        var clock = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
        var store = new CharacterStore(path, utcNow: () => clock);

        Assert.Empty(store.Data);
        Assert.False(File.Exists(path));
        string corruptPath = temp.Combine("poe2_character.json.corrupt-20261216T120000Z");
        Assert.True(File.Exists(corruptPath));
        Assert.Equal("{not valid json", File.ReadAllText(corruptPath));
        Assert.NotNull(store.LoadError);
        Assert.Equal("corrupt_character", store.LoadError!.Code);
        Assert.Equal("Character memory could not be read", store.LoadError.Title);
        Assert.Contains(
            "poe2_character.json.corrupt-20261216T120000Z",
            store.LoadError.Message,
            StringComparison.Ordinal);
        Assert.Equal("Restore the last saved version or start fresh.", store.LoadError.Hint);
        Assert.True(store.LoadError.Recoverable);

        File.WriteAllText(path, "[1, 2, 3]");
        var secondStore = new CharacterStore(path, utcNow: () => clock);
        Assert.NotNull(secondStore.LoadError);
        string[] corruptFiles = Directory.GetFiles(temp.Root, "poe2_character.json.corrupt-*");
        Assert.Equal(2, corruptFiles.Length);
        Assert.Contains(corruptPath, corruptFiles);
        Assert.Equal("{not valid json", File.ReadAllText(corruptPath));
        string secondPath = temp.Combine("poe2_character.json.corrupt-20261216T120000Z-1");
        Assert.Equal("[1, 2, 3]", File.ReadAllText(secondPath));
    }

    [Fact]
    public void Character_store_preserves_load_error_through_set_data_and_missing_reload()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("poe2_character.json", "{bad json");
        var store = new CharacterStore(path);
        Assert.NotNull(store.LoadError);

        store.SetData(
            new JsonObject
            {
                ["notes"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "n-1",
                        ["text"] = "Keep",
                        ["created_at"] = "",
                    }),
            });
        Assert.NotNull(store.LoadError);

        store.Load();
        Assert.NotNull(store.LoadError);
        Assert.Equal(
            "Keep",
            store.Data["notes"]!.AsArray()[0]!["text"]!.GetValue<string>());

        File.WriteAllText(path, new JsonObject { ["notes"] = new JsonArray() }.ToJsonString());
        Assert.True(store.ReloadIfChanged());
        Assert.Null(store.LoadError);
        Assert.Empty(store.Data["notes"]!.AsArray());
    }

    [Fact]
    public void Character_store_preserves_data_when_read_fails()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("poe2_character.json");
        var store = new CharacterStore(path);
        store.Save(
            new JsonObject
            {
                ["notes"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "n-1",
                        ["text"] = "Keep",
                        ["created_at"] = "",
                    }),
            });

        File.WriteAllText(path, """{"notes": []}""");
        using (var lockHandle = new FileStream(
                   path,
                   FileMode.Open,
                   FileAccess.ReadWrite,
                   FileShare.None))
        {
            Assert.False(store.ReloadIfChanged());
            Assert.Equal(
                "Keep",
                store.Data["notes"]!.AsArray()[0]!["text"]!.GetValue<string>());
            Assert.True(File.Exists(path));
        }

        Assert.True(store.ReloadIfChanged());
        Assert.Empty(store.Data["notes"]!.AsArray());
    }

    [Fact]
    public void Character_store_missing_file_starts_empty()
    {
        using var temp = new TempDirectory();
        var store = new CharacterStore(temp.Combine("absent.json"));
        Assert.Empty(store.Data);
        Assert.Null(store.LoadError);
        Assert.False(store.HasChanged());
    }

    [Fact]
    public void Character_store_external_valid_file_clears_previous_error()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("poe2_character.json", "not json");
        var store = new CharacterStore(path);
        Assert.NotNull(store.LoadError);
        Assert.False(File.Exists(path));

        var valid = new JsonObject { ["notes"] = new JsonArray() };
        File.WriteAllText(path, valid.ToJsonString());
        Assert.True(store.ReloadIfChanged());
        Assert.Null(store.LoadError);
    }
}
