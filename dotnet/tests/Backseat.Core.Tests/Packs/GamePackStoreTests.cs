using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Packs;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Packs;

public sealed class GamePackStoreTests : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly TempDirectory _temp = new();
    private readonly string _workspace;
    private readonly SafePackPathResolver _resolver;
    private readonly FixedClock _clock = new();

    public GamePackStoreTests()
    {
        _workspace = _temp.CreateDirectory("workspace");
        _resolver = PackTestData.CreateResolver(_temp);
    }

    public void Dispose()
    {
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    private string PacksRoot => Path.Combine(_workspace, "profiles", "packs");

    private GamePackStore CreateStore() => new(_workspace, validator: new GamePackValidator(_resolver));

    private GamePackImporter CreateImporter(GamePackStore store) =>
        new(store, new GamePackValidator(_resolver), _clock);

    private async Task<InstalledGamePack> InstallPackAsync(
        GamePackStore store,
        string id,
        string version = "1.0.0",
        bool clipboardAutoStage = false)
    {
        string folder = _temp.CreateDirectory("pack-sources", $"{id}-{version}-{Guid.NewGuid():N}");
        File.WriteAllText(
            Path.Combine(folder, "pack.json"),
            PackTestData.FullManifest(id, version).ToJsonString(),
            Utf8NoBom);
        File.WriteAllText(Path.Combine(folder, "prompt.md"), PackTestData.PromptText, Utf8NoBom);
        return await CreateImporter(store).InstallFromFolderAsync(folder, clipboardAutoStage);
    }

    private string CreateManualPack(
        string folderName,
        JsonObject manifest,
        string prompt = PackTestData.PromptText)
    {
        Directory.CreateDirectory(PacksRoot);
        string directory = Directory.CreateDirectory(Path.Combine(PacksRoot, folderName)).FullName;
        File.WriteAllText(Path.Combine(directory, "pack.json"), manifest.ToJsonString(), Utf8NoBom);
        File.WriteAllText(Path.Combine(directory, "prompt.md"), prompt, Utf8NoBom);
        return directory;
    }

    [Fact]
    public void GetPacksRoot_is_workspace_profiles_packs()
    {
        GamePackStore store = CreateStore();

        Assert.Equal(Path.Combine(_workspace, "profiles", "packs"), store.GetPacksRoot());
        Assert.Equal(Path.Combine(PacksRoot, "factorio"), store.GetPackDirectory("factorio"));
        Assert.Throws<ArgumentException>(() => store.GetPackDirectory("../escape"));
        Assert.Throws<ArgumentException>(() => store.GetPackDirectory("poe2"));
    }

    [Fact]
    public void ListInstalled_returns_empty_when_packs_root_is_missing()
    {
        GamePackStore store = CreateStore();

        Assert.Empty(store.ListInstalled());
        Assert.False(Directory.Exists(store.GetPacksRoot()));
    }

    [Fact]
    public async Task ListInstalled_scans_valid_packs_sorted_and_skips_corrupt_staging_and_invalid_folders()
    {
        GamePackStore store = CreateStore();
        await InstallPackAsync(store, "zeta-game");
        await InstallPackAsync(store, "alpha-game");

        CreateManualPack("bad-meta", PackTestData.MinimalManifest("bad-meta"));
        File.WriteAllText(
            Path.Combine(PacksRoot, "bad-meta", ".installed.json"),
            "not valid json",
            Utf8NoBom);

        string broken = Directory.CreateDirectory(Path.Combine(PacksRoot, "broken-json")).FullName;
        File.WriteAllText(Path.Combine(broken, "pack.json"), "{ not valid json", Utf8NoBom);
        File.WriteAllText(Path.Combine(broken, "prompt.md"), PackTestData.PromptText, Utf8NoBom);

        CreateManualPack("missing-prompt", PackTestData.MinimalManifest("missing-prompt"));
        File.Delete(Path.Combine(PacksRoot, "missing-prompt", "prompt.md"));

        string wrongManifestId = Directory.CreateDirectory(Path.Combine(PacksRoot, "wrong-id")).FullName;
        File.WriteAllText(
            Path.Combine(wrongManifestId, "pack.json"),
            PackTestData.MinimalManifest("other-id").ToJsonString(),
            Utf8NoBom);
        File.WriteAllText(Path.Combine(wrongManifestId, "prompt.md"), PackTestData.PromptText, Utf8NoBom);

        string staging = Directory.CreateDirectory(Path.Combine(PacksRoot, ".staging", "fake")).FullName;
        File.WriteAllText(Path.Combine(staging, "pack.json"), PackTestData.MinimalManifest("staged-pack").ToJsonString(), Utf8NoBom);
        File.WriteAllText(Path.Combine(staging, "prompt.md"), PackTestData.PromptText, Utf8NoBom);

        CreateManualPack("Bad-Id", PackTestData.MinimalManifest("Bad-Id"));

        File.WriteAllText(Path.Combine(PacksRoot, "stray-file.txt"), "not a directory", Utf8NoBom);

        IReadOnlyList<InstalledGamePack> listed = store.ListInstalled();

        Assert.Equal(["alpha-game", "bad-meta", "zeta-game"], listed.Select(pack => pack.PackId).ToArray());
        Assert.False(store.TryGetInstalled("broken-json", out _));
        Assert.False(store.TryGetInstalled("missing-prompt", out _));
        Assert.False(store.TryGetInstalled("wrong-id", out _));
        Assert.False(store.TryGetInstalled("staged-pack", out _));
        Assert.False(store.TryGetInstalled("Bad-Id", out _));
        Assert.False(store.TryGetInstalled("nul", out _));

        InstalledGamePack badMeta = Assert.Single(listed, pack => pack.PackId == "bad-meta");
        Assert.Equal("", badMeta.Metadata.SourceKind);
        Assert.Equal("", badMeta.Metadata.Sha256);
        Assert.False(badMeta.Metadata.ClipboardAutoStageEnabled);
        Assert.Equal("", badMeta.Metadata.ManualLogPath);
    }

    [Fact]
    public void TryGetInstalled_rejects_invalid_ids_and_missing_packs()
    {
        GamePackStore store = CreateStore();

        string?[] invalidIds =
        [
            "",
            " ",
            "../escape",
            "a/b",
            "a\\b",
            "poe2",
            "general",
            "con",
            "nul",
            "UPPER",
            "missing-pack",
        ];

        foreach (string? id in invalidIds)
        {
            Assert.False(store.TryGetInstalled(id!, out InstalledGamePack? pack));
            Assert.Null(pack);
        }
    }

    [Fact]
    public async Task TryGetInstalled_returns_manifest_prompt_and_metadata()
    {
        GamePackStore store = CreateStore();
        InstalledGamePack installed = await InstallPackAsync(store, "factorio-like", "1.2.0", clipboardAutoStage: true);

        bool found = store.TryGetInstalled("factorio-like", out InstalledGamePack? stored);

        Assert.True(found);
        Assert.NotNull(stored);
        Assert.Equal("factorio-like", stored!.PackId);
        Assert.Equal(installed.InstallDirectory, stored.InstallDirectory);
        Assert.Equal("1.2.0", stored.Manifest.Version);
        Assert.Equal("factorio-like", stored.Manifest.Id);
        Assert.Equal(installed.Metadata.InstalledAtUtc, stored.Metadata.InstalledAtUtc);
        Assert.Equal(installed.Metadata.Sha256, stored.Metadata.Sha256);
        Assert.Equal(GamePackSourceKinds.Folder, stored.Metadata.SourceKind);
        Assert.True(stored.Metadata.ClipboardAutoStageEnabled);
        Assert.Equal("", stored.Metadata.ManualLogPath);
        Assert.NotNull(stored.Manifest.LogWatcher);
        Assert.Equal(2, stored.Manifest.LogWatcher!.Rules.Count);
        Assert.Equal(2, stored.Manifest.CompanionCards.Count);
    }

    [Fact]
    public async Task ReadUpstreamPrompt_returns_pristine_prompt_and_errors_clearly()
    {
        GamePackStore store = CreateStore();
        string prompt = "# Pristine Pack Prompt\n\n- Keep this upstream copy untouched.\n";
        string folder = _temp.CreateDirectory("upstream-pack");
        File.WriteAllText(Path.Combine(folder, "pack.json"), PackTestData.FullManifest().ToJsonString(), Utf8NoBom);
        File.WriteAllText(Path.Combine(folder, "prompt.md"), prompt, Utf8NoBom);
        await CreateImporter(store).InstallFromFolderAsync(folder);

        Assert.Equal(prompt, store.ReadUpstreamPrompt("test-game"));
        Assert.Throws<ArgumentException>(() => store.ReadUpstreamPrompt("../escape"));
        Assert.Throws<InvalidOperationException>(() => store.ReadUpstreamPrompt("missing-pack"));

        File.Delete(Path.Combine(PacksRoot, "test-game", "prompt.md"));
        Assert.Throws<FileNotFoundException>(() => store.ReadUpstreamPrompt("test-game"));
    }

    [Fact]
    public async Task ReadUpstreamPrompt_honors_manifest_prompt_file()
    {
        GamePackStore store = CreateStore();
        JsonObject manifest = PackTestData.MinimalManifest("nested-prompt-pack");
        manifest["promptFile"] = "docs/prompt.txt";
        string folder = _temp.CreateDirectory("nested-upstream");
        File.WriteAllText(Path.Combine(folder, "pack.json"), manifest.ToJsonString(), Utf8NoBom);
        Directory.CreateDirectory(Path.Combine(folder, "docs"));
        File.WriteAllText(Path.Combine(folder, "docs", "prompt.txt"), "Nested upstream.\n", Utf8NoBom);

        await CreateImporter(store).InstallFromFolderAsync(folder);

        Assert.Equal("Nested upstream.\n", store.ReadUpstreamPrompt("nested-prompt-pack"));
    }

    [Fact]
    public async Task UpdateInstallMetadata_roundtrips_retains_fields_and_writes_atomically()
    {
        GamePackStore store = CreateStore();
        InstalledGamePack installed = await InstallPackAsync(store, "test-game");
        PackInstallMetadata? observed = null;

        PackInstallMetadata updated = store.UpdateInstallMetadata("test-game", current =>
        {
            observed = current;
            return current with
            {
                ClipboardAutoStageEnabled = true,
                ManualLogPath = @"C:\Games\TestGame\game.log",
            };
        });

        Assert.NotNull(observed);
        Assert.False(observed!.ClipboardAutoStageEnabled);
        Assert.Equal("", observed.ManualLogPath);
        Assert.True(updated.ClipboardAutoStageEnabled);
        Assert.Equal(@"C:\Games\TestGame\game.log", updated.ManualLogPath);
        Assert.Equal(installed.Metadata.InstalledAtUtc, updated.InstalledAtUtc);
        Assert.Equal(installed.Metadata.SourceKind, updated.SourceKind);
        Assert.Equal(installed.Metadata.Sha256, updated.Sha256);

        Assert.True(store.TryGetInstalled("test-game", out InstalledGamePack? stored));
        Assert.NotNull(stored);
        Assert.Equal(updated, stored!.Metadata);

        using JsonDocument metadataDocument = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(installed.InstallDirectory, ".installed.json")));
        JsonElement root = metadataDocument.RootElement;
        Assert.True(root.GetProperty("clipboardAutoStageEnabled").GetBoolean());
        Assert.Equal(@"C:\Games\TestGame\game.log", root.GetProperty("manualLogPath").GetString());
        Assert.Equal(installed.Metadata.Sha256, root.GetProperty("sha256").GetString());
        Assert.Equal(installed.Metadata.SourceKind, root.GetProperty("sourceKind").GetString());

        string[] leftoverTempFiles = Directory
            .EnumerateFiles(installed.InstallDirectory)
            .Where(path => path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Empty(leftoverTempFiles);

        PackInstallMetadata toggledBack = store.UpdateInstallMetadata(
            "test-game",
            current => current with { ClipboardAutoStageEnabled = false });
        Assert.False(toggledBack.ClipboardAutoStageEnabled);
        Assert.Equal(@"C:\Games\TestGame\game.log", toggledBack.ManualLogPath);
    }

    [Fact]
    public void UpdateInstallMetadata_rejects_bad_input_and_missing_pack()
    {
        GamePackStore store = CreateStore();

        Assert.Throws<ArgumentNullException>(() => store.UpdateInstallMetadata("test-game", null!));
        Assert.Throws<ArgumentException>(() => store.UpdateInstallMetadata("../escape", metadata => metadata));
        Assert.Throws<ArgumentException>(() => store.UpdateInstallMetadata("poe2", metadata => metadata));
        Assert.Throws<InvalidOperationException>(() => store.UpdateInstallMetadata("missing-pack", metadata => metadata));
    }

    [Fact]
    public void UpdateInstallMetadata_creates_metadata_when_manual_pack_has_none()
    {
        GamePackStore store = CreateStore();
        CreateManualPack("manual-pack", PackTestData.MinimalManifest("manual-pack"));

        Assert.True(store.TryGetInstalled("manual-pack", out InstalledGamePack? stored));
        Assert.NotNull(stored);
        Assert.Equal("", stored!.Metadata.SourceKind);
        Assert.Equal("", stored.Metadata.Sha256);
        Assert.False(stored.Metadata.ClipboardAutoStageEnabled);

        PackInstallMetadata updated = store.UpdateInstallMetadata(
            "manual-pack",
            current => current with
            {
                SourceKind = GamePackSourceKinds.Folder,
                Sha256 = new string('b', 64),
                ClipboardAutoStageEnabled = true,
                ManualLogPath = "/manual/game.log",
            });

        Assert.True(updated.ClipboardAutoStageEnabled);
        Assert.Equal("/manual/game.log", updated.ManualLogPath);
        Assert.True(File.Exists(Path.Combine(PacksRoot, "manual-pack", ".installed.json")));
        Assert.True(store.TryGetInstalled("manual-pack", out InstalledGamePack? reread));
        Assert.Equal(updated, reread!.Metadata);
    }

    [Fact]
    public void Corrupted_metadata_does_not_prevent_scanning_and_uses_safe_defaults()
    {
        GamePackStore store = CreateStore();
        string directory = CreateManualPack("corrupt-meta", PackTestData.MinimalManifest("corrupt-meta"));
        File.WriteAllText(Path.Combine(directory, ".installed.json"), "{ broken", Utf8NoBom);

        Assert.True(store.TryGetInstalled("corrupt-meta", out InstalledGamePack? stored));
        Assert.NotNull(stored);
        Assert.False(stored!.Metadata.ClipboardAutoStageEnabled);
        Assert.Equal("", stored.Metadata.SourceKind);
        Assert.Equal("", stored.Metadata.Sha256);
        Assert.Equal("", stored.Metadata.ManualLogPath);
    }

    [Fact]
    public async Task Uninstall_removes_pack_and_reports_missing()
    {
        GamePackStore store = CreateStore();
        await InstallPackAsync(store, "test-game");
        Assert.True(Directory.Exists(Path.Combine(PacksRoot, "test-game")));

        Assert.True(store.Uninstall("test-game"));
        Assert.False(Directory.Exists(Path.Combine(PacksRoot, "test-game")));
        Assert.False(store.TryGetInstalled("test-game", out _));
        Assert.Empty(store.ListInstalled());
        Assert.False(store.Uninstall("test-game"));
        Assert.False(store.Uninstall("never-installed"));
    }

    [Fact]
    public void Uninstall_rejects_traversal_and_invalid_ids_without_touching_outside_paths()
    {
        GamePackStore store = CreateStore();
        string outside = Directory.CreateDirectory(Path.Combine(_workspace, "profiles", "escape")).FullName;
        string keep = Path.Combine(outside, "keep.txt");
        File.WriteAllText(keep, "keep me", Utf8NoBom);

        string[] invalidIds =
        [
            "../escape",
            "a/b",
            "a\\b",
            "",
            " ",
            ".staging",
            "poe2",
            "con",
            "UPPER",
        ];

        foreach (string id in invalidIds)
        {
            Assert.Throws<ArgumentException>(() => store.Uninstall(id));
        }

        Assert.True(File.Exists(keep));
    }

    [Fact]
    public void Uninstall_rejects_reparse_point_pack_directories()
    {
        GamePackStore store = CreateStore();
        Directory.CreateDirectory(PacksRoot);
        string target = _temp.CreateDirectory("junction-target");
        File.WriteAllText(Path.Combine(target, "keep.txt"), "keep", Utf8NoBom);
        string link = Path.Combine(PacksRoot, "reparse-pack");
        if (!TryCreateJunction(link, target))
        {
            return;
        }

        try
        {
            Assert.Throws<InvalidOperationException>(() => store.Uninstall("reparse-pack"));
            Assert.True(File.Exists(Path.Combine(target, "keep.txt")));
            Assert.False(store.TryGetInstalled("reparse-pack", out _));
        }
        finally
        {
            TryDeleteJunction(link);
        }
    }

    [Fact]
    public async Task Uninstall_rejects_nested_reparse_points_inside_pack()
    {
        GamePackStore store = CreateStore();
        InstalledGamePack installed = await InstallPackAsync(store, "test-game");
        string target = _temp.CreateDirectory("nested-junction-target");
        File.WriteAllText(Path.Combine(target, "keep.txt"), "keep", Utf8NoBom);
        string link = Path.Combine(installed.InstallDirectory, "nested-link");
        if (!TryCreateJunction(link, target))
        {
            return;
        }

        try
        {
            Assert.Throws<InvalidOperationException>(() => store.Uninstall("test-game"));
            Assert.True(File.Exists(Path.Combine(target, "keep.txt")));
            Assert.True(Directory.Exists(installed.InstallDirectory));
        }
        finally
        {
            TryDeleteJunction(link);
        }

        Assert.True(store.Uninstall("test-game"));
        Assert.False(Directory.Exists(installed.InstallDirectory));
    }

    [Fact]
    public void ListInstalled_skips_reparse_point_pack_folders()
    {
        GamePackStore store = CreateStore();
        Directory.CreateDirectory(PacksRoot);
        string target = _temp.CreateDirectory("linked-pack-target");
        File.WriteAllText(
            Path.Combine(target, "pack.json"),
            PackTestData.MinimalManifest("linked-pack").ToJsonString(),
            Utf8NoBom);
        File.WriteAllText(Path.Combine(target, "prompt.md"), PackTestData.PromptText, Utf8NoBom);
        string link = Path.Combine(PacksRoot, "linked-pack");
        if (!TryCreateJunction(link, target))
        {
            return;
        }

        try
        {
            Assert.Empty(store.ListInstalled());
            Assert.False(store.TryGetInstalled("linked-pack", out _));
            Assert.Throws<InvalidOperationException>(() => store.ReadUpstreamPrompt("linked-pack"));
        }
        finally
        {
            TryDeleteJunction(link);
        }
    }

    [Fact]
    public void Reparse_point_at_profiles_directory_blocks_store_operations()
    {
        GamePackStore store = CreateStore();
        string targetProfiles = _temp.CreateDirectory("profiles-junction-target");
        string targetPackDirectory = Directory.CreateDirectory(
            Path.Combine(targetProfiles, "packs", "linked-pack")).FullName;
        File.WriteAllText(
            Path.Combine(targetPackDirectory, "pack.json"),
            PackTestData.MinimalManifest("linked-pack").ToJsonString(),
            Utf8NoBom);
        File.WriteAllText(
            Path.Combine(targetPackDirectory, "prompt.md"),
            PackTestData.PromptText,
            Utf8NoBom);
        string profilesLink = Path.Combine(_workspace, "profiles");
        if (!TryCreateJunction(profilesLink, targetProfiles))
        {
            return;
        }

        try
        {
            Assert.Empty(store.ListInstalled());
            Assert.False(store.TryGetInstalled("linked-pack", out _));
            Assert.Throws<InvalidOperationException>(() => store.ReadUpstreamPrompt("linked-pack"));
            Assert.Throws<InvalidOperationException>(
                () => store.UpdateInstallMetadata("linked-pack", metadata => metadata));
            Assert.Throws<InvalidOperationException>(() => store.Uninstall("linked-pack"));
            Assert.True(File.Exists(Path.Combine(targetPackDirectory, "pack.json")));
            Assert.True(File.Exists(Path.Combine(targetPackDirectory, "prompt.md")));
        }
        finally
        {
            TryDeleteJunction(profilesLink);
        }
    }

    [Fact]
    public async Task UpdateInstallMetadata_rejects_reparse_point_manifest()
    {
        GamePackStore store = CreateStore();
        InstalledGamePack installed = await InstallPackAsync(store, "test-game");
        string manifestPath = Path.Combine(installed.InstallDirectory, "pack.json");
        string target = _temp.CreateDirectory("manifest-junction-target");
        File.Delete(manifestPath);
        if (!TryCreateJunction(manifestPath, target))
        {
            return;
        }

        try
        {
            Assert.Throws<InvalidOperationException>(
                () => store.UpdateInstallMetadata("test-game", metadata => metadata));
        }
        finally
        {
            TryDeleteJunction(manifestPath);
        }
    }

    private static bool TryCreateJunction(string linkPath, string targetPath)
    {
        try
        {
            var startInfo = new ProcessStartInfo("cmd.exe")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
            };
            using Process? process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            process.WaitForExit(5000);
            return process.ExitCode == 0
                && Directory.Exists(linkPath)
                && (File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static void TryDeleteJunction(string linkPath)
    {
        try
        {
            if (Directory.Exists(linkPath))
            {
                Directory.Delete(linkPath, recursive: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                var startInfo = new ProcessStartInfo("cmd.exe")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    Arguments = $"/c rmdir \"{linkPath}\"",
                };
                using Process? process = Process.Start(startInfo);
                process?.WaitForExit(5000);
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                // Best-effort test cleanup.
            }
        }
    }
}
