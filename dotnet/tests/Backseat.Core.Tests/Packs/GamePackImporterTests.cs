using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Packs;
using Backseat.Core.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.Packs;

public sealed class GamePackImporterTests : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly TempDirectory _temp = new();
    private readonly string _workspace;
    private readonly SafePackPathResolver _resolver;
    private readonly GamePackStore _store;
    private readonly GamePackImporter _importer;
    private readonly FixedClock _clock = new();

    public GamePackImporterTests()
    {
        _workspace = _temp.CreateDirectory("workspace");
        _resolver = PackTestData.CreateResolver(_temp);
        var validator = new GamePackValidator(_resolver);
        _store = new GamePackStore(_workspace, validator: validator);
        _importer = new GamePackImporter(_store, validator, _clock);
    }

    public void Dispose()
    {
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    private string PacksRoot => Path.Combine(_workspace, "profiles", "packs");

    private string StagingRoot => Path.Combine(PacksRoot, ".staging");

    private string InstalledDirectory(string packId) => Path.Combine(PacksRoot, packId);

    private string CreatePackFolder(
        string name,
        string manifestJson,
        string prompt = PackTestData.PromptText,
        string promptFileName = "prompt.md",
        IReadOnlyDictionary<string, string>? extraFiles = null)
    {
        string folder = _temp.CreateDirectory("pack-sources", name);
        File.WriteAllText(Path.Combine(folder, "pack.json"), manifestJson, Utf8NoBom);
        string promptPath = Path.Combine(
            folder,
            promptFileName.Replace('/', Path.DirectorySeparatorChar));
        string? promptDirectory = Path.GetDirectoryName(promptPath);
        if (!string.IsNullOrEmpty(promptDirectory))
        {
            Directory.CreateDirectory(promptDirectory);
        }

        File.WriteAllText(promptPath, prompt, Utf8NoBom);
        if (extraFiles is not null)
        {
            foreach (KeyValuePair<string, string> file in extraFiles)
            {
                string path = Path.Combine(folder, file.Key.Replace('/', Path.DirectorySeparatorChar));
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(path, file.Value, Utf8NoBom);
            }
        }

        return folder;
    }

    private string CreateZip(string name, params (string Path, string Content)[] files) =>
        CreateZipBytes(
            name,
            files.Select(file => (file.Path, Utf8NoBom.GetBytes(file.Content))).ToArray());

    private string CreateZipBytes(string name, params (string Path, byte[] Bytes)[] files)
    {
        string zipPath = _temp.Combine("zips", name);
        string? directory = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach ((string path, byte[] bytes) in files)
        {
            ZipArchiveEntry entry = archive.CreateEntry(path);
            using Stream entryStream = entry.Open();
            entryStream.Write(bytes, 0, bytes.Length);
        }

        return zipPath;
    }

    private void AssertStagingClean()
    {
        if (!Directory.Exists(StagingRoot))
        {
            return;
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(StagingRoot));
    }

    private static byte[] Utf8Bytes(string value) => Utf8NoBom.GetBytes(value);

    [Fact]
    public void Preview_folder_returns_manifest_prompt_sha_and_capabilities_without_installing()
    {
        JsonObject manifest = PackTestData.FullManifest();
        string manifestJson = manifest.ToJsonString();
        string folder = CreatePackFolder("preview-folder", manifestJson);

        GamePackInstallPreview preview = _importer.PreviewFolder(folder);

        Assert.Equal("test-game", preview.Manifest.Id);
        Assert.Equal("1.0.0", preview.Manifest.Version);
        Assert.Equal(PackTestData.PromptText, preview.PromptText);
        Assert.Equal(GamePackSourceKinds.Folder, preview.SourceKind);
        Assert.Equal(64, preview.Sha256.Length);
        Assert.False(preview.IsUpdate);
        Assert.False(preview.IsDowngrade);
        Assert.Equal("", preview.ExistingInstalledVersion);

        Assert.Equal(5, preview.CapabilitiesSummary.Count);
        Assert.Contains(preview.CapabilitiesSummary, line => line == "Adds game coaching prompt and speech hints");
        Assert.Contains(preview.CapabilitiesSummary, line => line.Contains("trusted wiki/guide site", StringComparison.Ordinal));
        Assert.Contains(preview.CapabilitiesSummary, line => line.Contains("Reads game log file (read-only)", StringComparison.Ordinal));
        Assert.Contains(preview.CapabilitiesSummary, line => line.Contains("Watches clipboard for Test Blueprints", StringComparison.Ordinal));
        Assert.Contains(preview.CapabilitiesSummary, line => line.Contains("Companion status cards", StringComparison.Ordinal));

        IReadOnlyList<string> expectedCandidates = _resolver.ResolveCandidates(
            manifest["logWatcher"]!["candidatePaths"]!.AsArray()
                .Select(node => node!.GetValue<string>())
                .ToArray());
        Assert.Equal(expectedCandidates, preview.ResolvedLogCandidates);
        Assert.Equal(3, preview.ResolvedLogCandidates.Count);
        Assert.Contains(
            preview.ResolvedLogCandidates,
            path => path.EndsWith(Path.Combine("TestGame", "game.log"), StringComparison.OrdinalIgnoreCase));

        Assert.False(Directory.Exists(InstalledDirectory("test-game")));
        Assert.Empty(_store.ListInstalled());
        AssertStagingClean();
    }

    [Fact]
    public void Preview_zip_flat_and_single_root_match_folder_canonical_sha()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string folder = CreatePackFolder("sha-folder", manifestJson);
        string flatZip = CreateZip(
            "flat.zip",
            ("pack.json", manifestJson),
            ("prompt.md", PackTestData.PromptText));
        string wrappedZip = CreateZip(
            "wrapped.zip",
            ("my-pack/pack.json", manifestJson),
            ("my-pack/prompt.md", PackTestData.PromptText));

        GamePackInstallPreview folderPreview = _importer.PreviewFolder(folder);
        GamePackInstallPreview flatPreview = _importer.PreviewZip(flatZip);
        GamePackInstallPreview wrappedPreview = _importer.PreviewZip(wrappedZip);

        Assert.Equal(folderPreview.Sha256, flatPreview.Sha256);
        Assert.Equal(folderPreview.Sha256, wrappedPreview.Sha256);
        Assert.Equal(GamePackSourceKinds.Zip, flatPreview.SourceKind);
        Assert.Equal("test-game", wrappedPreview.Manifest.Id);
        Assert.Equal(PackTestData.PromptText, wrappedPreview.PromptText);
    }

    [Fact]
    public void Preview_folder_unwraps_single_root_folder()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string parent = _temp.CreateDirectory("wrapped-folder-source");
        string inner = Directory.CreateDirectory(Path.Combine(parent, "my-pack")).FullName;
        File.WriteAllText(Path.Combine(inner, "pack.json"), manifestJson, Utf8NoBom);
        File.WriteAllText(Path.Combine(inner, "prompt.md"), PackTestData.PromptText, Utf8NoBom);

        GamePackInstallPreview preview = _importer.PreviewFolder(parent);

        Assert.Equal("test-game", preview.Manifest.Id);
        Assert.Equal(PackTestData.PromptText, preview.PromptText);
        Assert.Equal(GamePackSourceKinds.Folder, preview.SourceKind);
    }

    [Fact]
    public async Task Preview_detects_update_reinstall_and_downgrade_after_install()
    {
        string v1 = CreatePackFolder("versions-v1", PackTestData.FullManifest(version: "1.0.0").ToJsonString());
        await _importer.InstallFromFolderAsync(v1);

        string v11 = CreatePackFolder("versions-v11", PackTestData.FullManifest(version: "1.1.0").ToJsonString());
        GamePackInstallPreview updatePreview = _importer.PreviewFolder(v11);
        Assert.True(updatePreview.IsUpdate);
        Assert.False(updatePreview.IsDowngrade);
        Assert.Equal("1.0.0", updatePreview.ExistingInstalledVersion);
        Assert.Empty(updatePreview.Warnings);

        string v10Again = CreatePackFolder("versions-v10-again", PackTestData.FullManifest(version: "1.0.0").ToJsonString());
        GamePackInstallPreview reinstallPreview = _importer.PreviewFolder(v10Again);
        Assert.True(reinstallPreview.IsUpdate);
        Assert.False(reinstallPreview.IsDowngrade);
        Assert.Equal("1.0.0", reinstallPreview.ExistingInstalledVersion);
        Assert.NotEmpty(reinstallPreview.Warnings);

        string v09 = CreatePackFolder("versions-v09", PackTestData.FullManifest(version: "0.9.0").ToJsonString());
        GamePackInstallPreview downgradePreview = _importer.PreviewFolder(v09);
        Assert.False(downgradePreview.IsUpdate);
        Assert.True(downgradePreview.IsDowngrade);
        Assert.Equal("1.0.0", downgradePreview.ExistingInstalledVersion);
        Assert.NotEmpty(downgradePreview.Warnings);
    }

    [Fact]
    public async Task Install_from_folder_writes_files_metadata_and_cleans_staging()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string folder = CreatePackFolder("install-folder", manifestJson);

        InstalledGamePack installed = await _importer.InstallFromFolderAsync(folder);

        Assert.Equal("test-game", installed.PackId);
        Assert.Equal(InstalledDirectory("test-game"), installed.InstallDirectory);
        Assert.Equal("1.0.0", installed.Manifest.Version);
        Assert.Equal(_clock.UtcNow, installed.Metadata.InstalledAtUtc);
        Assert.Equal(GamePackSourceKinds.Folder, installed.Metadata.SourceKind);
        Assert.Equal(64, installed.Metadata.Sha256.Length);
        Assert.False(installed.Metadata.ClipboardAutoStageEnabled);
        Assert.Equal("", installed.Metadata.ManualLogPath);

        string installDir = InstalledDirectory("test-game");
        Assert.True(File.Exists(Path.Combine(installDir, "pack.json")));
        Assert.True(File.Exists(Path.Combine(installDir, "prompt.md")));
        Assert.True(File.Exists(Path.Combine(installDir, ".installed.json")));
        Assert.Equal(
            PackTestData.PromptText,
            File.ReadAllText(Path.Combine(installDir, "prompt.md"), Encoding.UTF8));

        using JsonDocument metadataDocument = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(installDir, ".installed.json")));
        JsonElement root = metadataDocument.RootElement;
        Assert.Equal(_clock.UtcNow, DateTimeOffset.Parse(root.GetProperty("installedAtUtc").GetString()!));
        Assert.Equal("folder", root.GetProperty("sourceKind").GetString());
        Assert.Equal(installed.Metadata.Sha256, root.GetProperty("sha256").GetString());
        Assert.False(root.GetProperty("clipboardAutoStageEnabled").GetBoolean());
        Assert.Equal("", root.GetProperty("manualLogPath").GetString());

        IReadOnlyList<InstalledGamePack> listed = _store.ListInstalled();
        InstalledGamePack listedPack = Assert.Single(listed);
        Assert.Equal("test-game", listedPack.PackId);
        Assert.Equal(PackTestData.PromptText, _store.ReadUpstreamPrompt("test-game"));
        AssertStagingClean();
    }

    [Fact]
    public async Task Install_from_zip_with_clipboard_auto_stage_enabled_writes_flag()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string zip = CreateZip(
            "auto-stage.zip",
            ("pack.json", manifestJson),
            ("prompt.md", PackTestData.PromptText));

        InstalledGamePack installed = await _importer.InstallFromZipAsync(zip, enableClipboardAutoStage: true);

        Assert.True(installed.Metadata.ClipboardAutoStageEnabled);
        Assert.Equal(GamePackSourceKinds.Zip, installed.Metadata.SourceKind);
        Assert.True(_store.TryGetInstalled("test-game", out InstalledGamePack? stored));
        Assert.NotNull(stored);
        Assert.True(stored!.Metadata.ClipboardAutoStageEnabled);
        Assert.Equal(installed.Metadata.Sha256, stored.Metadata.Sha256);
        AssertStagingClean();
    }

    [Fact]
    public async Task Install_default_disables_clipboard_auto_stage_even_if_pack_declares_matcher()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string zip = CreateZip(
            "default-off.zip",
            ("pack.json", manifestJson),
            ("prompt.md", PackTestData.PromptText));

        InstalledGamePack installed = await _importer.InstallFromZipAsync(zip);

        Assert.False(installed.Metadata.ClipboardAutoStageEnabled);
        using JsonDocument metadataDocument = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(installed.InstallDirectory, ".installed.json")));
        Assert.False(metadataDocument.RootElement.GetProperty("clipboardAutoStageEnabled").GetBoolean());
    }

    [Fact]
    public async Task Install_upgrade_replaces_existing_pack_and_removes_stale_files()
    {
        string v1Manifest = PackTestData.FullManifest(version: "1.0.0").ToJsonString();
        string v1Folder = CreatePackFolder(
            "upgrade-v1",
            v1Manifest,
            extraFiles: new Dictionary<string, string> { ["README.md"] = "# Old readme\n" });
        await _importer.InstallFromFolderAsync(v1Folder);
        string firstSha = _store.TryGetInstalled("test-game", out InstalledGamePack? first) ? first.Metadata.Sha256 : "";
        Assert.True(File.Exists(Path.Combine(InstalledDirectory("test-game"), "README.md")));

        string promptV2 = "# Test Game v1.1\n\n- Updated coaching prompt.\n";
        string v11Folder = CreatePackFolder(
            "upgrade-v11",
            PackTestData.FullManifest(version: "1.1.0").ToJsonString(),
            prompt: promptV2);
        InstalledGamePack upgraded = await _importer.InstallFromFolderAsync(v11Folder);

        Assert.Equal("1.1.0", upgraded.Manifest.Version);
        Assert.NotEqual(firstSha, upgraded.Metadata.Sha256);
        Assert.False(File.Exists(Path.Combine(InstalledDirectory("test-game"), "README.md")));
        Assert.Equal(promptV2, _store.ReadUpstreamPrompt("test-game"));
        InstalledGamePack stored = Assert.Single(_store.ListInstalled());
        Assert.Equal("1.1.0", stored.Manifest.Version);
        Assert.Equal(upgraded.Metadata.Sha256, stored.Metadata.Sha256);
        AssertStagingClean();
    }

    [Fact]
    public void Install_ignores_shipped_installed_metadata_and_writes_own()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string plainZip = CreateZip(
            "plain-metadata.zip",
            ("pack.json", manifestJson),
            ("prompt.md", PackTestData.PromptText));
        string evilZip = CreateZip(
            "shipped-metadata.zip",
            ("pack.json", manifestJson),
            ("prompt.md", PackTestData.PromptText),
            (".installed.json", """{"sourceKind":"evil","clipboardAutoStageEnabled":true}"""));

        GamePackInstallPreview plainPreview = _importer.PreviewZip(plainZip);
        GamePackInstallPreview evilPreview = _importer.PreviewZip(evilZip);
        Assert.Equal(plainPreview.Sha256, evilPreview.Sha256);

        InstalledGamePack installed = _importer.InstallFromZip(evilZip, enableClipboardAutoStage: false);
        Assert.Equal(GamePackSourceKinds.Zip, installed.Metadata.SourceKind);
        Assert.False(installed.Metadata.ClipboardAutoStageEnabled);
        using JsonDocument metadataDocument = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(installed.InstallDirectory, ".installed.json")));
        Assert.Equal("zip", metadataDocument.RootElement.GetProperty("sourceKind").GetString());
        Assert.False(metadataDocument.RootElement.GetProperty("clipboardAutoStageEnabled").GetBoolean());
    }

    [Fact]
    public async Task Install_failure_cleans_staging_and_leaves_no_pack()
    {
        JsonObject invalid = PackTestData.FullManifest();
        invalid["scripts"] = new JsonObject { ["runtime"] = "jint-v1" };
        string folder = CreatePackFolder("invalid-install", invalid.ToJsonString());

        GamePackImportException exception = await Assert.ThrowsAsync<GamePackImportException>(
            () => _importer.InstallFromFolderAsync(folder));

        Assert.Contains(
            exception.Errors,
            error => error.Code == GamePackValidationCodes.ScriptsNotSupported);
        Assert.False(Directory.Exists(InstalledDirectory("test-game")));
        Assert.Empty(_store.ListInstalled());
        AssertStagingClean();
    }

    [Fact]
    public async Task Try_methods_report_errors_without_throwing()
    {
        JsonObject invalid = PackTestData.FullManifest();
        invalid["scripts"] = new JsonObject();
        string folder = CreatePackFolder("try-invalid", invalid.ToJsonString());

        GamePackImportResult installResult = await _importer.TryInstallFromFolderAsync(folder);
        Assert.False(installResult.IsValid);
        Assert.Null(installResult.Installed);
        Assert.Contains(
            installResult.Errors,
            error => error.Code == GamePackValidationCodes.ScriptsNotSupported);

        GamePackImportResult previewResult = _importer.TryPreviewFolder(folder);
        Assert.False(previewResult.IsValid);
        Assert.Null(previewResult.Preview);

        GamePackImportResult missingZip = _importer.TryPreviewZip(_temp.Combine("missing.zip"));
        Assert.False(missingZip.IsValid);
        Assert.Contains(
            missingZip.Errors,
            error => error.Code == GamePackValidationCodes.SourceNotFound);
        AssertStagingClean();
    }

    [Fact]
    public async Task Missing_or_non_zip_sources_report_clear_errors()
    {
        GamePackImportException missingZip = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewZip(_temp.Combine("does-not-exist.zip")));
        Assert.Contains(
            missingZip.Errors,
            error => error.Code == GamePackValidationCodes.SourceNotFound);

        GamePackImportException missingFolder = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewFolder(_temp.Combine("does-not-exist-folder")));
        Assert.Contains(
            missingFolder.Errors,
            error => error.Code == GamePackValidationCodes.SourceNotFound);

        string notAZip = _temp.WriteFile("not-a-zip.zip", "this is plain text");
        GamePackImportException invalidArchive = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewZip(notAZip));
        Assert.Contains(
            invalidArchive.Errors,
            error => error.Code == GamePackValidationCodes.InvalidArchive);

        GamePackImportException blankZip = await Assert.ThrowsAsync<GamePackImportException>(
            () => _importer.InstallFromZipAsync(" "));
        Assert.Contains(
            blankZip.Errors,
            error => error.Code == GamePackValidationCodes.SourceNotFound);
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("dir/../../evil.txt")]
    [InlineData("CON.txt")]
    [InlineData("docs/NUL.md")]
    [InlineData("wild*.txt")]
    [InlineData("file.txt:stream")]
    [InlineData("trailing-dot.")]
    [InlineData("trailing-space ")]
    [InlineData("dup-name.txt")]
    public async Task Zip_slip_and_unsafe_entry_paths_are_rejected(string badPath)
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        var entries = new List<(string Path, string Content)>
        {
            ("pack.json", manifestJson),
            ("prompt.md", PackTestData.PromptText),
        };
        if (badPath == "dup-name.txt")
        {
            entries.Add(("dup-name.txt", "one"));
            entries.Add(("DUP-NAME.txt", "two"));
        }
        else
        {
            entries.Add((badPath, "evil"));
        }

        string zip = CreateZip("unsafe-path.zip", entries.ToArray());

        GamePackImportException exception = await Assert.ThrowsAsync<GamePackImportException>(
            () => _importer.InstallFromZipAsync(zip));

        Assert.Contains(
            exception.Errors,
            error => error.Code == GamePackValidationCodes.UnsafeArchivePath);
        Assert.Empty(_store.ListInstalled());
        Assert.False(Directory.Exists(InstalledDirectory("test-game")));
        Assert.False(File.Exists(Path.Combine(_temp.Root, "evil.txt")));
        AssertStagingClean();
    }

    [Theory]
    [InlineData("tool.exe")]
    [InlineData("parser.js")]
    [InlineData("native.dll")]
    [InlineData("icon.svg")]
    [InlineData("script.ps1")]
    [InlineData("README")]
    public void Disallowed_file_extensions_fail_closed(string disallowedName)
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string folder = CreatePackFolder(
            "disallowed-ext",
            manifestJson,
            extraFiles: new Dictionary<string, string> { [disallowedName] = "payload" });

        GamePackImportException exception = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewFolder(folder));

        Assert.Contains(
            exception.Errors,
            error => error.Code == GamePackValidationCodes.DisallowedFile
                && error.Field == disallowedName);

        string zip = CreateZip(
            "disallowed-ext.zip",
            ("pack.json", manifestJson),
            ("prompt.md", PackTestData.PromptText),
            (disallowedName, "payload"));
        GamePackImportException zipException = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewZip(zip));
        Assert.Contains(
            zipException.Errors,
            error => error.Code == GamePackValidationCodes.DisallowedFile);
    }

    [Fact]
    public void File_count_cap_allows_sixteen_files_and_rejects_seventeen()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        var sixteen = new Dictionary<string, string>
        {
            ["pack.json"] = manifestJson,
            ["prompt.md"] = PackTestData.PromptText,
        };
        for (int i = 0; i < 14; i++)
        {
            sixteen[$"doc-{i:D2}.txt"] = $"doc {i}";
        }

        string folder16 = _temp.CreateDirectory("count-16");
        foreach (KeyValuePair<string, string> file in sixteen)
        {
            File.WriteAllText(Path.Combine(folder16, file.Key), file.Value, Utf8NoBom);
        }

        GamePackInstallPreview preview = _importer.PreviewFolder(folder16);
        Assert.Equal("test-game", preview.Manifest.Id);

        sixteen["doc-14.txt"] = "extra doc";
        string folder17 = _temp.CreateDirectory("count-17");
        foreach (KeyValuePair<string, string> file in sixteen)
        {
            File.WriteAllText(Path.Combine(folder17, file.Key), file.Value, Utf8NoBom);
        }

        GamePackImportException exception = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewFolder(folder17));
        Assert.Contains(
            exception.Errors,
            error => error.Code == GamePackValidationCodes.TooManyFiles);
    }

    [Fact]
    public void Per_file_and_total_size_caps_are_enforced()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();

        string bigManifestFolder = CreatePackFolder(
            "big-manifest",
            manifestJson + new string(' ', GamePackLimits.MaxManifestBytes + 1));
        GamePackImportException manifestError = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewFolder(bigManifestFolder));
        Assert.Contains(
            manifestError.Errors,
            error => error.Code == GamePackValidationCodes.FileTooLarge
                && error.Field == "pack.json");

        string bigPromptFolder = CreatePackFolder(
            "big-prompt",
            manifestJson,
            prompt: new string('p', GamePackLimits.MaxPromptBytes + 1));
        GamePackImportException promptError = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewFolder(bigPromptFolder));
        Assert.Contains(
            promptError.Errors,
            error => error.Code == GamePackValidationCodes.FileTooLarge
                && error.Field == "prompt.md");

        string bigAuxFolder = CreatePackFolder(
            "big-aux",
            manifestJson,
            extraFiles: new Dictionary<string, string>
            {
                ["README.md"] = new string('r', GamePackLimits.MaxAuxDocBytes + 1),
            });
        GamePackImportException auxError = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewFolder(bigAuxFolder));
        Assert.Contains(
            auxError.Errors,
            error => error.Code == GamePackValidationCodes.FileTooLarge
                && error.Field == "README.md");

        string bigTotalFolder = _temp.CreateDirectory("big-total");
        File.WriteAllText(Path.Combine(bigTotalFolder, "pack.json"), manifestJson, Utf8NoBom);
        File.WriteAllText(Path.Combine(bigTotalFolder, "prompt.md"), PackTestData.PromptText, Utf8NoBom);
        for (int i = 0; i < 8; i++)
        {
            File.WriteAllText(
                Path.Combine(bigTotalFolder, $"doc-{i}.txt"),
                new string('x', GamePackLimits.MaxAuxDocBytes),
                Utf8NoBom);
        }

        GamePackImportException totalError = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewFolder(bigTotalFolder));
        Assert.Contains(
            totalError.Errors,
            error => error.Code == GamePackValidationCodes.PackTooLarge);
    }

    [Fact]
    public void Zip_bomb_entry_is_rejected_through_bounded_stream_reading()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        byte[] bomb = new byte[1024 * 1024];
        Array.Fill(bomb, (byte)'a');
        string zip = CreateZipBytes(
            "zip-bomb.zip",
            ("pack.json", Utf8Bytes(manifestJson)),
            ("prompt.md", Utf8Bytes(PackTestData.PromptText)),
            ("bomb.txt", bomb));

        Assert.True(new FileInfo(zip).Length < 100 * 1024);

        var stopwatch = Stopwatch.StartNew();
        GamePackImportException exception = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewZip(zip));
        stopwatch.Stop();

        Assert.Contains(
            exception.Errors,
            error => error.Code is GamePackValidationCodes.FileTooLarge
                or GamePackValidationCodes.PackTooLarge);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10));
        AssertStagingClean();
    }

    [Fact]
    public void Invalid_utf8_bytes_are_rejected_for_zip_and_folder()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string zip = CreateZipBytes(
            "invalid-utf8.zip",
            ("pack.json", Utf8Bytes(manifestJson)),
            ("prompt.md", [0x23, 0x0A, 0xFF, 0xFE, 0x80, 0x0A]));

        GamePackImportException zipError = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewZip(zip));
        Assert.Contains(
            zipError.Errors,
            error => error.Code == GamePackValidationCodes.InvalidEncoding
                && error.Field == "prompt.md");

        string folder = _temp.CreateDirectory("invalid-utf8-folder");
        File.WriteAllText(Path.Combine(folder, "pack.json"), manifestJson, Utf8NoBom);
        File.WriteAllBytes(Path.Combine(folder, "prompt.md"), [0xFF, 0xFE, 0x80]);

        GamePackImportException folderError = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewFolder(folder));
        Assert.Contains(
            folderError.Errors,
            error => error.Code == GamePackValidationCodes.InvalidEncoding
                && error.Field == "prompt.md");
    }

    [Fact]
    public async Task Utf8_bom_is_stripped_from_text_and_upstream_prompt()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string folder = _temp.CreateDirectory("bom-folder");
        File.WriteAllText(Path.Combine(folder, "pack.json"), manifestJson, Utf8NoBom);
        byte[] bomPrompt = [.. Encoding.UTF8.GetPreamble(), .. Utf8Bytes(PackTestData.PromptText)];
        File.WriteAllBytes(Path.Combine(folder, "prompt.md"), bomPrompt);

        GamePackInstallPreview preview = _importer.PreviewFolder(folder);
        Assert.Equal(PackTestData.PromptText, preview.PromptText);
        Assert.NotEqual('\uFEFF', preview.PromptText[0]);

        await _importer.InstallFromFolderAsync(folder);
        Assert.Equal(PackTestData.PromptText, _store.ReadUpstreamPrompt("test-game"));
    }

    [Fact]
    public void Missing_manifest_multiple_manifests_and_missing_prompt_are_rejected()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();

        string noManifest = CreateZip("no-manifest.zip", ("prompt.md", PackTestData.PromptText));
        GamePackImportException noManifestError = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewZip(noManifest));
        Assert.Contains(
            noManifestError.Errors,
            error => error.Code == GamePackValidationCodes.MissingManifest);

        string multipleManifests = CreateZip(
            "multiple-manifests.zip",
            ("pack.json", manifestJson),
            ("prompt.md", PackTestData.PromptText),
            ("nested/pack.json", manifestJson),
            ("nested/prompt.md", PackTestData.PromptText));
        GamePackImportException multipleError = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewZip(multipleManifests));
        Assert.Contains(
            multipleError.Errors,
            error => error.Code == GamePackValidationCodes.MissingManifest);

        string missingPromptZip = CreateZip("missing-prompt.zip", ("pack.json", manifestJson));
        GamePackImportException missingPromptError = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewZip(missingPromptZip));
        Assert.Contains(
            missingPromptError.Errors,
            error => error.Code == GamePackValidationCodes.MissingPrompt);

        string missingPromptFolder = _temp.CreateDirectory("missing-prompt-folder");
        File.WriteAllText(Path.Combine(missingPromptFolder, "pack.json"), manifestJson, Utf8NoBom);
        GamePackImportException folderError = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewFolder(missingPromptFolder));
        Assert.Contains(
            folderError.Errors,
            error => error.Code == GamePackValidationCodes.MissingPrompt);
    }

    [Fact]
    public void Invalid_manifest_json_is_reported_through_importer()
    {
        string zip = CreateZip(
            "bad-json.zip",
            ("pack.json", "{ not valid json"),
            ("prompt.md", PackTestData.PromptText));

        GamePackImportException exception = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewZip(zip));
        Assert.Contains(
            exception.Errors,
            error => error.Code == GamePackValidationCodes.InvalidJson);
    }

    [Fact]
    public void Single_root_unwrap_rejects_files_outside_the_root_folder()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string zip = CreateZip(
            "mixed-roots.zip",
            ("my-pack/pack.json", manifestJson),
            ("my-pack/prompt.md", PackTestData.PromptText),
            ("stray.txt", "outside the pack root"));

        GamePackImportException exception = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewZip(zip));
        Assert.Contains(
            exception.Errors,
            error => error.Code == GamePackValidationCodes.UnsafeArchivePath);
    }

    [Fact]
    public async Task Nested_custom_prompt_file_is_read_and_installed()
    {
        JsonObject manifest = PackTestData.FullManifest();
        manifest["promptFile"] = "docs/prompt.txt";
        string folder = CreatePackFolder(
            "nested-prompt",
            manifest.ToJsonString(),
            prompt: "Nested prompt content.\n",
            promptFileName: "docs/prompt.txt");

        GamePackInstallPreview preview = _importer.PreviewFolder(folder);
        Assert.Equal("Nested prompt content.\n", preview.PromptText);

        InstalledGamePack installed = await _importer.InstallFromFolderAsync(folder);
        Assert.True(File.Exists(Path.Combine(installed.InstallDirectory, "docs", "prompt.txt")));
        Assert.Equal("Nested prompt content.\n", _store.ReadUpstreamPrompt("test-game"));
    }

    [Fact]
    public async Task Reparse_point_inside_source_folder_is_rejected()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string folder = CreatePackFolder("reparse-source", manifestJson);
        string target = _temp.CreateDirectory("reparse-target");
        File.WriteAllText(Path.Combine(target, "hidden.txt"), "outside");
        string link = Path.Combine(folder, "linked-folder");
        if (!TryCreateJunction(link, target))
        {
            return;
        }

        GamePackImportException exception = await Assert.ThrowsAsync<GamePackImportException>(
            () => _importer.InstallFromFolderAsync(folder));

        Assert.Contains(
            exception.Errors,
            error => error.Code is GamePackValidationCodes.UnsafeArchivePath
                or GamePackValidationCodes.DisallowedFile);
        Assert.Empty(_store.ListInstalled());
        AssertStagingClean();
    }

    [Fact]
    public void Reparse_point_as_source_folder_itself_is_rejected()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string folder = CreatePackFolder("reparse-root", manifestJson);
        string link = _temp.Combine("reparse-root-link");
        if (!TryCreateJunction(link, folder))
        {
            return;
        }

        GamePackImportException exception = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewFolder(link));
        Assert.Contains(
            exception.Errors,
            error => error.Code == GamePackValidationCodes.UnsafeArchivePath);
    }

    [Fact]
    public async Task Destination_file_collision_is_reported_and_staging_cleaned()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string folder = CreatePackFolder("dest-file", manifestJson);
        Directory.CreateDirectory(PacksRoot);
        string destinationFile = Path.Combine(PacksRoot, "test-game");
        File.WriteAllText(destinationFile, "not a directory");

        GamePackImportException exception = await Assert.ThrowsAsync<GamePackImportException>(
            () => _importer.InstallFromFolderAsync(folder));

        Assert.Contains(
            exception.Errors,
            error => error.Code == GamePackValidationCodes.IoError);
        Assert.True(File.Exists(destinationFile));
        AssertStagingClean();
    }

    [Fact]
    public void Pack_without_log_or_clipboard_has_minimal_capabilities_summary()
    {
        string manifestJson = PackTestData.MinimalManifest().ToJsonString();
        string folder = CreatePackFolder("minimal-preview", manifestJson);

        GamePackInstallPreview preview = _importer.PreviewFolder(folder);

        Assert.Equal(["Adds game coaching prompt and speech hints"], preview.CapabilitiesSummary);
        Assert.Empty(preview.ResolvedLogCandidates);
    }

    [Fact]
    public async Task Failed_rollback_preserves_backup_directory_and_logs_path()
    {
        string v1Folder = CreatePackFolder(
            "rollback-failure-v1",
            PackTestData.FullManifest(version: "1.0.0").ToJsonString(),
            prompt: "Old prompt\n");
        await _importer.InstallFromFolderAsync(v1Folder);

        string v11Folder = CreatePackFolder(
            "rollback-failure-v11",
            PackTestData.FullManifest(version: "1.1.0").ToJsonString(),
            prompt: "New prompt\n");
        var logger = new ListLogger();
        var hooked = new GamePackImporter(
            _store,
            new GamePackValidator(_resolver),
            _clock,
            logger,
            (source, destination) =>
            {
                if (destination.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                {
                    Directory.Move(source, destination);
                    return true;
                }

                return false;
            });

        GamePackImportException exception = await Assert.ThrowsAsync<GamePackImportException>(
            () => hooked.InstallFromFolderAsync(v11Folder));

        Assert.Contains(exception.Errors, error => error.Code == GamePackValidationCodes.IoError);
        Assert.False(Directory.Exists(InstalledDirectory("test-game")));
        string[] backupDirectories = Directory.GetDirectories(StagingRoot)
            .Where(path => path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        string backupDirectory = Assert.Single(backupDirectories);
        Assert.True(File.Exists(Path.Combine(backupDirectory, "pack.json")));
        Assert.Equal(
            "Old prompt\n",
            File.ReadAllText(Path.Combine(backupDirectory, "prompt.md"), Encoding.UTF8));
        Assert.Equal(backupDirectory, Assert.Single(Directory.GetFileSystemEntries(StagingRoot)));
        Assert.Contains(
            logger.Messages,
            message => message.Contains(backupDirectory, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Failed_install_restores_previous_pack_when_rollback_succeeds()
    {
        string v1Folder = CreatePackFolder(
            "rollback-success-v1",
            PackTestData.FullManifest(version: "1.0.0").ToJsonString(),
            prompt: "Old prompt\n");
        await _importer.InstallFromFolderAsync(v1Folder);

        string v11Folder = CreatePackFolder(
            "rollback-success-v11",
            PackTestData.FullManifest(version: "1.1.0").ToJsonString(),
            prompt: "New prompt\n");
        var hooked = new GamePackImporter(
            _store,
            new GamePackValidator(_resolver),
            _clock,
            null,
            (source, destination) =>
            {
                if (destination.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)
                    || source.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                {
                    Directory.Move(source, destination);
                    return true;
                }

                return false;
            });

        await Assert.ThrowsAsync<GamePackImportException>(
            () => hooked.InstallFromFolderAsync(v11Folder));

        Assert.True(_store.TryGetInstalled("test-game", out InstalledGamePack? stored));
        Assert.NotNull(stored);
        Assert.Equal("1.0.0", stored!.Manifest.Version);
        Assert.Equal("Old prompt\n", _store.ReadUpstreamPrompt("test-game"));
        AssertStagingClean();
    }

    [Fact]
    public void Unix_symlink_zip_entries_are_rejected()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string zipPath = _temp.Combine("zips", "unix-symlink.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        using (var stream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            WriteZipEntry(archive, "pack.json", Utf8Bytes(manifestJson), 0);
            WriteZipEntry(archive, "prompt.md", Utf8Bytes(PackTestData.PromptText), 0);
            WriteZipEntry(archive, "link.txt", Utf8Bytes("/etc/passwd"), unchecked((int)(0xA1FFu << 16)));
        }

        GamePackImportException exception = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewZip(zipPath));

        Assert.Contains(
            exception.Errors,
            error => error.Code == GamePackValidationCodes.UnsafeArchivePath
                && error.Field == "link.txt"
                && error.Message.Contains("symlink", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Reparse_point_at_profiles_directory_blocks_install()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string folder = CreatePackFolder("profiles-junction-install", manifestJson);
        string targetProfiles = _temp.CreateDirectory("profiles-junction-install-target");
        string profilesLink = Path.Combine(_workspace, "profiles");
        if (!TryCreateJunction(profilesLink, targetProfiles))
        {
            return;
        }

        try
        {
            GamePackImportException exception = await Assert.ThrowsAsync<GamePackImportException>(
                () => _importer.InstallFromFolderAsync(folder));

            Assert.Contains(
                exception.Errors,
                error => error.Code == GamePackValidationCodes.UnsafeArchivePath);
            Assert.Empty(Directory.EnumerateFileSystemEntries(targetProfiles));
        }
        finally
        {
            TryDeleteJunction(profilesLink);
        }
    }

    [Fact]
    public async Task Manifest_filename_is_normalized_to_canonical_pack_json_on_write()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        string lowercaseZip = CreateZip(
            "manifest-lower.zip",
            ("pack.json", manifestJson),
            ("prompt.md", PackTestData.PromptText));
        string uppercaseZip = CreateZip(
            "manifest-upper.zip",
            ("PACK.JSON", manifestJson),
            ("prompt.md", PackTestData.PromptText));

        GamePackInstallPreview lowercasePreview = _importer.PreviewZip(lowercaseZip);
        GamePackInstallPreview uppercasePreview = _importer.PreviewZip(uppercaseZip);
        Assert.Equal(lowercasePreview.Sha256, uppercasePreview.Sha256);

        await _importer.InstallFromZipAsync(uppercaseZip);

        string[] fileNames = Directory
            .GetFiles(InstalledDirectory("test-game"))
            .Select(path => Path.GetFileName(path) ?? "")
            .ToArray();
        Assert.Contains("pack.json", fileNames);
        Assert.DoesNotContain("PACK.JSON", fileNames);
        Assert.True(_store.TryGetInstalled("test-game", out _));
    }

    [Fact]
    public void Multi_entry_zip_hits_aggregate_uncompressed_cap()
    {
        string manifestJson = PackTestData.FullManifest().ToJsonString();
        var entries = new List<(string Path, string Content)>
        {
            ("pack.json", manifestJson),
            ("prompt.md", PackTestData.PromptText),
        };
        for (int i = 0; i < 9; i++)
        {
            entries.Add(($"doc-{i}.txt", new string((char)('a' + i), 30 * 1024)));
        }

        string zip = CreateZip("aggregate-cap.zip", entries.ToArray());
        Assert.True(new FileInfo(zip).Length < 100 * 1024);

        GamePackImportException exception = Assert.Throws<GamePackImportException>(
            () => _importer.PreviewZip(zip));

        Assert.Contains(
            exception.Errors,
            error => error.Code == GamePackValidationCodes.PackTooLarge);
        AssertStagingClean();
    }

    private static void WriteZipEntry(
        ZipArchive archive,
        string path,
        byte[] bytes,
        int externalAttributes)
    {
        ZipArchiveEntry entry = archive.CreateEntry(path);
        entry.ExternalAttributes = externalAttributes;
        using Stream stream = entry.Open();
        stream.Write(bytes, 0, bytes.Length);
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

    private sealed class ListLogger : ILogger
    {
        public List<string> Messages { get; } = [];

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
            Messages.Add(formatter(state, exception));
        }
    }
}
