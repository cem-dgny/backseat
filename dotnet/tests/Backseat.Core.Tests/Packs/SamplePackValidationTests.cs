using System.Text;
using Backseat.Core.Packs;
using Backseat.Core.Packs.Runtime;
using Backseat.Core.Storage;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Packs;

/// <summary>
/// CI validation gate for all shipped sample Game Packs under
/// <c>packs/examples/</c>. Verifies strict schema validation, install preview,
/// round-trip install defaults, em-dash hygiene, and Factorio runtime blocks.
/// </summary>
public sealed class SamplePackValidationTests : IDisposable
{
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly TempDirectory _temp = new();

    public void Dispose()
    {
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    private static string GetExamplesRoot()
    {
        string repoRoot = RepoRootLocator.Locate().RepositoryRoot;
        return Path.Combine(repoRoot, "packs", "examples");
    }

    private static IReadOnlyList<string> GetSamplePackDirectories()
    {
        string examplesRoot = GetExamplesRoot();
        Assert.True(
            Directory.Exists(examplesRoot),
            $"Expected sample packs directory at '{examplesRoot}'.");

        return Directory.EnumerateDirectories(examplesRoot)
            .OrderBy(path => Path.GetFileName(path) ?? "", StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    [Fact]
    public void ExamplesDirectoryContainsRequiredSamplePacks()
    {
        IReadOnlyList<string> directories = GetSamplePackDirectories();
        var names = new HashSet<string>(
            directories.Select(path => Path.GetFileName(path) ?? ""),
            StringComparer.OrdinalIgnoreCase);

        Assert.Contains("baldurs-gate-3", names);
        Assert.Contains("factorio", names);
    }

    [Fact]
    public async Task AllSamplePacksPassValidationPreviewAndRoundTripInstall()
    {
        IReadOnlyList<string> packDirectories = GetSamplePackDirectories();
        Assert.NotEmpty(packDirectories);

        string workspace = _temp.CreateDirectory("workspace");
        SafePackPathResolver resolver = PackTestData.CreateResolver(_temp);
        var validator = new GamePackValidator(resolver);
        var store = new GamePackStore(workspace, validator: validator);
        var importer = new GamePackImporter(store, validator, new FixedClock());

        foreach (string packDirectory in packDirectories)
        {
            string folderName = Path.GetFileName(packDirectory) ?? packDirectory;
            string manifestPath = Path.Combine(packDirectory, GamePackLimits.ManifestFileName);
            string promptPath = Path.Combine(packDirectory, GamePackLimits.DefaultPromptFile);

            Assert.True(File.Exists(manifestPath), $"Missing pack.json in '{folderName}'.");
            Assert.True(File.Exists(promptPath), $"Missing prompt.md in '{folderName}'.");

            string manifestText = File.ReadAllText(manifestPath, StrictUtf8);
            string promptText = File.ReadAllText(promptPath, StrictUtf8);

            // 1. Validate manifest + prompt directly.
            GamePackValidationResult validation = validator.Validate(manifestText, promptText);
            Assert.True(
                validation.IsValid,
                $"Sample pack '{folderName}' failed validation: "
                + string.Join("; ", validation.Errors.Select(e => $"{e.Field}: {e.Message}")));
            Assert.NotNull(validation.Manifest);
            Assert.Equal(folderName, validation.Manifest.Id);

            // 2. Preview folder via GamePackImporter.
            GamePackInstallPreview preview = importer.PreviewFolder(packDirectory);
            Assert.Equal(validation.Manifest.Id, preview.Manifest.Id);
            Assert.NotEmpty(preview.CapabilitiesSummary);
            Assert.Empty(preview.Warnings);
            Assert.Equal(promptText, preview.PromptText);

            // 3. Round-trip install into temp workspace.
            InstalledGamePack installed = await importer.InstallFromFolderAsync(packDirectory);
            Assert.Equal(validation.Manifest.Id, installed.PackId);
            Assert.False(
                installed.Metadata.ClipboardAutoStageEnabled,
                $"Sample pack '{folderName}' must default ClipboardAutoStageEnabled to false.");

            Assert.True(store.TryGetInstalled(validation.Manifest.Id, out InstalledGamePack? reloaded));
            Assert.NotNull(reloaded);
            Assert.Equal(validation.Manifest.Version, reloaded.Manifest.Version);
            Assert.False(reloaded.Metadata.ClipboardAutoStageEnabled);

            string upstreamPrompt = store.ReadUpstreamPrompt(validation.Manifest.Id);
            Assert.Equal(promptText, upstreamPrompt);
        }
    }

    [Fact]
    public async Task FactorioSamplePackRuntimeTracksSyntheticLogAndMatchesBlueprints()
    {
        string factorioDir = Path.Combine(GetExamplesRoot(), "factorio");
        string workspace = _temp.CreateDirectory("factorio-workspace");
        string appDataRoot = _temp.CreateDirectory("appdata");
        string steamRoot = _temp.CreateDirectory("steam");

        var resolver = new SafePackPathResolver(
            rootOverrides: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["%APPDATA%"] = appDataRoot,
                ["{STEAM_COMMON}"] = steamRoot,
            });
        var validator = new GamePackValidator(resolver);
        var store = new GamePackStore(workspace, validator: validator);
        var importer = new GamePackImporter(store, validator, new FixedClock());

        InstalledGamePack installed = await importer.InstallFromFolderAsync(factorioDir);
        Assert.NotNull(installed.Manifest.LogWatcher);
        Assert.NotNull(installed.Manifest.ClipboardMatcher);

        // Exercise GenericLogTracker against realistic synthetic Factorio log lines.
        string logDir = Path.Combine(appDataRoot, "Factorio");
        Directory.CreateDirectory(logDir);
        string logPath = Path.Combine(logDir, "factorio-current.log");
        File.WriteAllText(
            logPath,
            string.Join(
                "\n",
                [
                    "   0.000 2026-04-01 12:00:00; Factorio 2.0.28 (build 80972, win64, steam)",
                    "  12.345 Loading map C:\\Users\\Player\\AppData\\Roaming\\Factorio\\saves\\freeplay.zip: 1234567 bytes.",
                    "  95.120 Info AppManager.cpp:310: Saving to _autosave3 (blocking).",
                    "",
                ]),
            StrictUtf8);

        var tracker = new GenericLogTracker(installed, resolver);
        Assert.True(tracker.PollOnce());

        PackLiveState snapshot = tracker.Snapshot();
        Assert.True(snapshot.IsLogConnected);
        Assert.Equal("2.0.28", snapshot.GetValue("version"));
        Assert.Equal("freeplay.zip", snapshot.GetValue("saveName"));
        Assert.Equal("Autosave 3", snapshot.GetValue("recentEvent"));

        string? context = tracker.FormatContext();
        Assert.NotNull(context);
        Assert.Contains("LIVE FACTORIO STATE", context, StringComparison.Ordinal);
        Assert.Contains("freeplay.zip", context, StringComparison.Ordinal);
        Assert.Contains("2.0.28", context, StringComparison.Ordinal);
        Assert.Contains("Autosave 3", context, StringComparison.Ordinal);

        // Exercise GenericClipboardMatcher against a valid 0eN... blueprint string and non-blueprint text.
        var matcher = new GenericClipboardMatcher(installed.Manifest.ClipboardMatcher);
        string blueprint = "0eNqrVkrKKU0tKMrMK1GyqlbKLEnNVbJSSkosSc2pBQB6nQo0";

        Assert.True(matcher.TryMatch(blueprint, out PackClipboardMatch? match));
        Assert.NotNull(match);
        Assert.Equal("blueprint-string", match.RuleId);
        Assert.Equal("blueprint", match.Kind);
        Assert.Equal("Factorio Blueprint", match.Label);
        Assert.Equal($"{blueprint.Length} chars", match.Detail);
        Assert.Equal("[COPIED FACTORIO BLUEPRINT]", match.LlmPrefix);

        Assert.False(matcher.TryMatch("https://wiki.factorio.com/Blueprint", out _));
        Assert.False(matcher.TryMatch("0eNshort", out _));
        Assert.False(matcher.TryMatch("0eN invalid spaces inside blueprint string here", out _));
    }

    [Fact]
    public void AllFilesUnderPacksExamplesHaveZeroEmDashesAndValidUtf8NoBom()
    {
        string examplesRoot = GetExamplesRoot();
        string[] files = Directory.GetFiles(examplesRoot, "*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);

        foreach (string file in files)
        {
            byte[] bytes = File.ReadAllBytes(file);
            bool hasUtf8Bom = bytes.Length >= 3
                && bytes[0] == 0xEF
                && bytes[1] == 0xBB
                && bytes[2] == 0xBF;
            Assert.False(hasUtf8Bom, $"File '{file}' must be UTF-8 without BOM.");

            string text = StrictUtf8.GetString(bytes);
            Assert.DoesNotContain('\u2014', text);
        }
    }
}
