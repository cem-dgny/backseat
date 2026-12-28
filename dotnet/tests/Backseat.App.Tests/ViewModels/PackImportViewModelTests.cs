using System.IO;
using System.IO.Compression;
using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Packs;
using Backseat.Core.Packs.Runtime;
using Backseat.Core.Profiles;
using Xunit;

namespace Backseat.App.Tests.ViewModels;

public sealed class PackImportViewModelTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly GamePackStore _store;
    private readonly GamePackImporter _importer;

    public PackImportViewModelTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "backseat-pack-import-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        var resolver = new SafePackPathResolver(new Dictionary<string, string>
        {
            ["%APPDATA%"] = Path.Combine(_tempRoot, "AppData"),
            ["{STEAM_COMMON}"] = Path.Combine(_tempRoot, "Steam"),
        });
        var validator = new GamePackValidator(pathResolver: resolver);
        _store = new GamePackStore(_tempRoot, validator: validator);
        _importer = new GamePackImporter(_store, validator);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Preview_zip_populates_capabilities_and_defaults_clipboard_opt_in_to_off()
    {
        string zipPath = CreateFactorioZip("1.0.0");
        var vm = new PackImportViewModel(importer: _importer, packStore: _store);

        vm.LoadZipPreview(zipPath);

        Assert.True(vm.IsOpen);
        Assert.True(vm.HasPreview);
        Assert.False(vm.HasErrors);
        Assert.Equal("Factorio", vm.PackName);
        Assert.Equal("v1.0.0", vm.PackVersionPill);
        Assert.Equal("ZIP archive", vm.SourceBadgeText);
        Assert.Equal("Backseat Community", vm.PackAuthor);
        Assert.Equal("MIT", vm.PackLicense);
        Assert.True(vm.HasClipboardMatcher);
        Assert.False(vm.EnableClipboardAutoStage);
        Assert.True(vm.HasLogWatcher);
        Assert.NotEmpty(vm.ResolvedLogCandidates);
        Assert.Contains(vm.Capabilities, item => item.Title.Contains("coaching rules", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(vm.Capabilities, item => item.Title.Contains("trusted wiki", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(vm.Capabilities, item => item.Title.Contains("read-only", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(vm.Capabilities, item => item.Title.Contains("Factorio Blueprints", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(vm.Capabilities, item => item.Title.Contains("Companion status card", StringComparison.OrdinalIgnoreCase));
        Assert.False(vm.IsPromptPreviewExpanded);
        vm.TogglePromptPreview();
        Assert.True(vm.IsPromptPreviewExpanded);
        Assert.Equal("Hide coaching rules", vm.PromptPreviewToggleLabel);
        Assert.Contains("Factorio", vm.PromptText);
    }

    [Fact]
    public void Preview_scripted_pack_shows_phase3_validation_error_and_blocks_install()
    {
        string folder = Path.Combine(_tempRoot, "scripted-pack");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "pack.json"), """
        {
          "schemaVersion": 1,
          "id": "scripted-demo",
          "name": "Scripted Demo",
          "version": "1.0.0",
          "author": "Tester",
          "description": "Demo pack with scripts field.",
          "promptFile": "prompt.md",
          "capabilities": { "readsGameLog": false, "watchesClipboard": false },
          "scripts": { "runtime": "jint-v1" }
        }
        """);
        File.WriteAllText(Path.Combine(folder, "prompt.md"), "# Scripted Demo\nHelpful coaching.\n");

        var vm = new PackImportViewModel(importer: _importer, packStore: _store);
        vm.LoadFolderPreview(folder);

        Assert.True(vm.IsOpen);
        Assert.False(vm.HasPreview);
        Assert.True(vm.HasErrors);
        Assert.False(vm.CanInstall);
        Assert.Contains(vm.ValidationErrors, error => error.Message.Contains("Phase 3", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(vm.ValidationErrors, error => error.Message.Contains('\u2014'));
    }

    [Fact]
    public async Task Install_creates_profile_and_persists_clipboard_opt_in()
    {
        string zipPath = CreateFactorioZip("1.0.0");
        string? createdPackId = null;
        string? completedKey = null;
        var vm = new PackImportViewModel(
            importer: _importer,
            packStore: _store,
            dispatcher: new ImmediateUiDispatcher(),
            createProfileFromPackAsync: (packId, _, displayName, _) =>
            {
                createdPackId = packId;
                return Task.FromResult(new ProfileRecord
                {
                    Key = "factorio",
                    DisplayName = displayName ?? "Factorio",
                    PackId = packId,
                });
            },
            onCompleted: key => completedKey = key);

        vm.LoadZipPreview(zipPath);
        Assert.False(vm.EnableClipboardAutoStage);
        vm.EnableClipboardAutoStage = true;

        bool installed = await vm.InstallAsync();

        Assert.True(installed);
        Assert.False(vm.IsOpen);
        Assert.Equal("factorio", createdPackId);
        Assert.Equal("factorio", completedKey);
        Assert.True(_store.TryGetInstalled("factorio", out InstalledGamePack? pack));
        Assert.True(pack.Metadata.ClipboardAutoStageEnabled);
    }

    [Fact]
    public async Task Preview_update_shows_banner_and_preserves_manual_log_path_and_notes_by_default()
    {
        string zipV1 = CreateFactorioZip("1.0.0");
        _importer.InstallFromZip(zipV1, enableClipboardAutoStage: false);
        _store.UpdateInstallMetadata("factorio", meta => meta with { ManualLogPath = @"C:\Logs\factorio.log" });

        string zipV11 = CreateFactorioZip("1.1.0");
        var vm = new PackImportViewModel(importer: _importer, packStore: _store, dispatcher: new ImmediateUiDispatcher());
        vm.LoadZipPreview(zipV11);

        Assert.True(vm.IsUpdate);
        Assert.False(vm.IsDowngrade);
        Assert.True(vm.ShowUpdateBanner);
        Assert.True(vm.KeepExistingNotes);
        Assert.Contains("v1.0.0 -> v1.1.0", vm.UpdateBannerTitle);
        Assert.Equal("Update Pack", vm.InstallButtonLabel);

        bool updated = await vm.InstallAsync();

        Assert.True(updated);
        Assert.True(_store.TryGetInstalled("factorio", out InstalledGamePack? pack));
        Assert.Equal("1.1.0", pack.Manifest.Version);
        Assert.Equal(@"C:\Logs\factorio.log", pack.Metadata.ManualLogPath);
    }

    [Fact]
    public void Preview_downgrade_sets_warning_banner()
    {
        string zipV2 = CreateFactorioZip("2.0.0");
        _importer.InstallFromZip(zipV2, enableClipboardAutoStage: false);

        string zipV1 = CreateFactorioZip("1.0.0");
        var vm = new PackImportViewModel(importer: _importer, packStore: _store);
        vm.LoadZipPreview(zipV1);

        Assert.False(vm.IsUpdate);
        Assert.True(vm.IsDowngrade);
        Assert.True(vm.ShowUpdateBanner);
        Assert.Contains("Downgrade", vm.UpdateBannerTitle);
        Assert.Contains("v2.0.0 -> v1.0.0", vm.UpdateBannerTitle);
    }

    [Fact]
    public void Onboarding_pack_import_link_visibility_tracks_delegate()
    {
        var withoutImport = new OnboardingGameStepViewModel();
        Assert.False(withoutImport.HasPackImport);

        var packImport = new PackImportViewModel(importer: _importer, packStore: _store);
        var withImport = new OnboardingGameStepViewModel(packImport: packImport);
        Assert.True(withImport.HasPackImport);
    }

    [Fact]
    public async Task Update_with_keep_notes_true_preserves_notes_and_false_resets_to_pack_default()
    {
        string zipV1 = CreateFactorioZip("1.0.0");
        _importer.InstallFromZip(zipV1, enableClipboardAutoStage: false);
        var profileMgr = new FakeProfileManager(new ProfileRecord
        {
            Key = "factorio",
            DisplayName = "Factorio",
            MemorySchema = "generic",
            PackId = "factorio",
        }, initialPrompt: "Player custom notes");

        string zipV11 = CreateFactorioZip("1.1.0");
        int runtimeChangedCalls = 0;
        var vmKeep = new PackImportViewModel(
            importer: _importer,
            packStore: _store,
            profileManager: profileMgr,
            dispatcher: new ImmediateUiDispatcher(),
            onPackRuntimeChanged: () => runtimeChangedCalls++);

        vmKeep.LoadZipPreview(zipV11);
        Assert.True(vmKeep.KeepExistingNotes);
        Assert.True(await vmKeep.InstallAsync());
        Assert.Equal("Player custom notes", profileMgr.Prompts["factorio"]);
        Assert.Equal(1, runtimeChangedCalls);

        string zipV12 = CreateFactorioZip("1.2.0");
        var vmReset = new PackImportViewModel(
            importer: _importer,
            packStore: _store,
            profileManager: profileMgr,
            dispatcher: new ImmediateUiDispatcher(),
            onPackRuntimeChanged: () => runtimeChangedCalls++);

        vmReset.LoadZipPreview(zipV12);
        vmReset.KeepExistingNotes = false;
        Assert.True(await vmReset.InstallAsync());
        Assert.Contains("Lead with exact ratios", profileMgr.Prompts["factorio"]);
        Assert.Equal(2, runtimeChangedCalls);
    }

    [Fact]
    public void Cancel_and_reopen_resets_preview_toggles_and_errors()
    {
        string zipPath = CreateFactorioZip("1.0.0");
        var vm = new PackImportViewModel(importer: _importer, packStore: _store);
        vm.LoadZipPreview(zipPath);
        vm.EnableClipboardAutoStage = true;
        vm.KeepExistingNotes = false;
        vm.TogglePromptPreview();

        vm.Cancel();
        Assert.False(vm.IsOpen);
        Assert.False(vm.HasPreview);
        Assert.False(vm.HasErrors);
        Assert.False(vm.EnableClipboardAutoStage);
        Assert.True(vm.KeepExistingNotes);
        Assert.False(vm.IsPromptPreviewExpanded);

        vm.Open();
        Assert.True(vm.IsOpen);
        Assert.True(vm.ShowSourcePicker);
        Assert.False(vm.EnableClipboardAutoStage);
    }

    [Fact]
    public async Task Install_surfaces_import_and_profile_validation_errors_without_closing()
    {
        string zipPath = CreateFactorioZip("1.0.0");
        var importErrVm = new PackImportViewModel(
            importer: _importer,
            packStore: _store,
            dispatcher: new ImmediateUiDispatcher(),
            installZipAsync: (_, _, _) => throw new GamePackImportException(
                [new GamePackValidationError(GamePackValidationCodes.InvalidArchive, "archive", "Archive changed before install.")]));
        importErrVm.LoadZipPreview(zipPath);
        Assert.False(await importErrVm.InstallAsync());
        Assert.True(importErrVm.IsOpen);
        Assert.True(importErrVm.HasErrors);
        Assert.Contains("Archive changed before install.", importErrVm.InstallError);
        Assert.DoesNotContain('\u2014', importErrVm.InstallError);

        var profileErrVm = new PackImportViewModel(
            importer: _importer,
            packStore: _store,
            dispatcher: new ImmediateUiDispatcher(),
            createProfileFromPackAsync: (_, _, _, _) =>
                throw new ProfileValidationException("Profile key is already taken."));
        profileErrVm.LoadZipPreview(zipPath);
        Assert.False(await profileErrVm.InstallAsync());
        Assert.True(profileErrVm.IsOpen);
        Assert.True(profileErrVm.HasInstallError);
        Assert.Contains("Profile key is already taken.", profileErrVm.InstallError);
    }

    [Fact]
    public void Log_watcher_capability_does_not_duplicate_paths_between_detail_and_mono_details()
    {
        string zipPath = CreateFactorioZip("1.0.0");
        var vm = new PackImportViewModel(importer: _importer, packStore: _store);
        vm.LoadZipPreview(zipPath);

        PackCapabilityItemViewModel logCap = Assert.Single(
            vm.Capabilities,
            cap => cap.Title.Contains("read-only", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(logCap.Detail, logCap.MonoDetails, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(@"\\server\share\factorio.log")]
    [InlineData(@"\/server\share\factorio.log")]
    [InlineData(@"/\server\share\factorio.log")]
    [InlineData(@"\\.\pipe\factorio.log")]
    [InlineData(@"\\?\C:\Logs\factorio.log")]
    [InlineData(@"C:\Logs\factorio.log:stream.txt")]
    [InlineData(@"C:\Logs\NUL.log")]
    [InlineData(@"C:\Logs\factorio.exe")]
    [InlineData(@"logs\factorio.log")]
    public async Task ProfileManager_rejects_unsafe_manual_log_path_without_saving(string unsafePath)
    {
        string zipPath = CreateFactorioZip("1.0.0");
        _importer.InstallFromZip(zipPath, enableClipboardAutoStage: false);
        var profileMgr = new FakeProfileManager(new ProfileRecord
        {
            Key = "factorio",
            DisplayName = "Factorio",
            MemorySchema = "generic",
            PackId = "factorio",
        });
        int changedCalls = 0;
        var vm = new ProfileManagerViewModel(
            profileMgr,
            new ImmediateUiDispatcher(),
            packStore: _store,
            onPackRuntimeChanged: () => changedCalls++);

        await vm.BeginEditAsync(Assert.Single(vm.Profiles));
        vm.EditPackManualLogPath = unsafePath;
        await vm.SaveEditAsync();

        Assert.True(vm.HasEditError);
        Assert.DoesNotContain('\u2014', vm.EditError!);
        Assert.True(vm.HasEditingProfile);
        Assert.Equal(0, profileMgr.UpdateCalls);
        Assert.Equal(0, changedCalls);
        Assert.True(_store.TryGetInstalled("factorio", out InstalledGamePack? pack));
        Assert.Equal("", pack.Metadata.ManualLogPath);
    }

    [Fact]
    public void ValidateManualLogPath_rejects_overlong_reparse_and_inaccessible_paths_and_allows_absent()
    {
        string overlong = @"C:\" + new string('a', GamePackLimits.MaxCandidatePathChars * 4 + 10) + ".log";
        Assert.NotNull(ProfileManagerViewModel.ValidateManualLogPath(overlong));

        string candidate = @"C:\Games\Factorio\factorio-current.log";
        string? reparseErr = ProfileManagerViewModel.ValidateManualLogPath(
            candidate,
            path => string.Equals(path, @"C:\Games\Factorio", StringComparison.OrdinalIgnoreCase)
                ? FileAttributes.Directory | FileAttributes.ReparsePoint
                : FileAttributes.Normal);
        Assert.NotNull(reparseErr);
        Assert.Contains("reparse", reparseErr, StringComparison.OrdinalIgnoreCase);

        string? accessErr = ProfileManagerViewModel.ValidateManualLogPath(
            candidate,
            path => string.Equals(path, @"C:\Games", StringComparison.OrdinalIgnoreCase)
                ? throw new UnauthorizedAccessException("Denied")
                : FileAttributes.Normal);
        Assert.NotNull(accessErr);

        string? ioErr = ProfileManagerViewModel.ValidateManualLogPath(
            candidate,
            path => string.Equals(path, candidate, StringComparison.OrdinalIgnoreCase)
                ? throw new IOException("Probe failed")
                : FileAttributes.Directory);
        Assert.NotNull(ioErr);

        string? absentOk = ProfileManagerViewModel.ValidateManualLogPath(
            candidate,
            path => string.Equals(path, candidate, StringComparison.OrdinalIgnoreCase)
                ? throw new FileNotFoundException("Missing")
                : string.Equals(path, @"C:\Games\Factorio", StringComparison.OrdinalIgnoreCase)
                    ? throw new DirectoryNotFoundException("Missing dir")
                    : FileAttributes.Directory);
        Assert.Null(absentOk);
    }

    [Fact]
    public async Task ProfileManager_valid_manual_log_save_refreshes_runtime_and_invokes_callback()
    {
        string zipPath = CreateFactorioZip("1.0.0");
        _importer.InstallFromZip(zipPath, enableClipboardAutoStage: false);
        var profileMgr = new FakeProfileManager(new ProfileRecord
        {
            Key = "factorio",
            DisplayName = "Factorio",
            MemorySchema = "generic",
            PackId = "factorio",
        });
        var runtime = new GamePackRuntimeCoordinator(_store);
        await runtime.ActivateProfileAsync("factorio", "factorio");
        int changedCalls = 0;
        var vm = new ProfileManagerViewModel(
            profileMgr,
            new ImmediateUiDispatcher(),
            packStore: _store,
            packRuntime: runtime,
            onPackRuntimeChanged: () => changedCalls++);

        string validLogPath = Path.Combine(_tempRoot, "factorio-manual.log");
        await vm.BeginEditAsync(Assert.Single(vm.Profiles));
        vm.EditPackClipboardAutoStage = true;
        vm.EditPackManualLogPath = validLogPath;
        await vm.SaveEditAsync();

        Assert.False(vm.HasEditError);
        Assert.False(vm.HasEditingProfile);
        Assert.Equal(1, changedCalls);
        Assert.True(_store.TryGetInstalled("factorio", out InstalledGamePack? pack));
        Assert.True(pack.Metadata.ClipboardAutoStageEnabled);
        Assert.Equal(validLogPath, pack.Metadata.ManualLogPath);
        await runtime.DisposeAsync();
    }

    [Fact]
    public async Task Onboarding_uses_imported_profile_key_directly_until_name_changes()
    {
        string zipPath = CreateFactorioZip("1.0.0");
        OnboardingGameApplyRequest? captured = null;
        var packImport = new PackImportViewModel(
            importer: _importer,
            packStore: _store,
            dispatcher: new ImmediateUiDispatcher(),
            createProfileFromPackAsync: (packId, _, displayName, _) => Task.FromResult(new ProfileRecord
            {
                Key = "factorio-custom-key",
                DisplayName = displayName ?? "Factorio",
                PackId = packId,
            }));
        var step = new OnboardingGameStepViewModel(
            applySettingsAsync: (req, _) =>
            {
                captured = req;
                return Task.CompletedTask;
            },
            packImport: packImport);

        step.SelectGameChoiceCommand.Execute("another");
        packImport.LoadZipPreview(zipPath);
        Assert.True(await packImport.InstallAsync());
        Assert.Equal("Factorio", step.CustomGameName);

        Assert.True(await step.ApplyAsync());
        Assert.NotNull(captured);
        Assert.Equal("factorio-custom-key", captured!.TargetProfileKey);

        step.CustomGameName = "Different Game";
        Assert.True(await step.ApplyAsync());
        Assert.NotEqual("factorio-custom-key", captured.TargetProfileKey);
    }

    private sealed class FakeProfileManager : IProfileManager
    {
        private readonly List<ProfileRecord> _records;

        public FakeProfileManager(ProfileRecord initial, string initialPrompt = "# Default prompt")
        {
            _records = [initial];
            Prompts[initial.Key] = initialPrompt;
        }

        public Dictionary<string, string> Prompts { get; } = new(StringComparer.Ordinal);

        public int UpdateCalls { get; private set; }

        public IReadOnlyList<ProfileTemplate> Templates => [];

        public IReadOnlyList<ProfileRecord> List() => [.. _records];

        public string SuggestKey(string? displayName) => "custom";

        public string? ValidateKey(string? key, string? currentKey = null) => null;

        public Task<ProfilePromptSnapshot> ReadPromptAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(new ProfilePromptSnapshot
            {
                Key = key,
                DisplayName = _records.First(r => r.Key == key).DisplayName,
                Content = Prompts.GetValueOrDefault(key, string.Empty),
            });

        public Task<ProfileRecord> CreateAsync(ProfileCreateRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ProfileRecord> CreateQuickGameProfileAsync(string displayName, bool activate = true, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ProfileRecord> DuplicateAsync(ProfileDuplicateRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ProfileRecord> UpdateAsync(string key, ProfileUpdateRequest request, CancellationToken ct = default)
        {
            UpdateCalls++;
            if (request.PromptContent is not null)
            {
                Prompts[key] = request.PromptContent;
            }

            ProfileRecord existing = _records.First(r => r.Key == key);
            return Task.FromResult(existing);
        }

        public Task<ProfileDeleteResult> DeleteAsync(string key, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private string CreateFactorioZip(string version)
    {
        string zipPath = Path.Combine(_tempRoot, $"factorio-{version}.zip");
        if (File.Exists(zipPath))
        {
            File.Delete(zipPath);
        }

        string manifest = $$"""
        {
          "schemaVersion": 1,
          "id": "factorio",
          "name": "Factorio",
          "version": "{{version}}",
          "author": "Backseat Community",
          "description": "Factory ratios, train signaling, and blueprint coaching.",
          "homepage": "https://wiki.factorio.com/",
          "license": "MIT",
          "icon": "IconCpu",
          "promptFile": "prompt.md",
          "starterPrompts": [
            "Check the ratios on this production block",
            "Why is my train intersection deadlocking?"
          ],
          "trustedSites": [
            { "url": "https://wiki.factorio.com/", "label": "Official Factorio Wiki" }
          ],
          "capabilities": {
            "readsGameLog": true,
            "watchesClipboard": true
          },
          "logWatcher": {
            "displayName": "Factorio Log",
            "candidatePaths": [
              "%APPDATA%/Factorio/factorio-current.log"
            ],
            "stateSchema": {
              "saveName": { "type": "string", "label": "Current Save" },
              "version": { "type": "string", "label": "Version" }
            },
            "rules": [
              {
                "id": "loading-save",
                "pattern": "Loading map .*[/\\\\]([^/\\\\]+\\.zip)",
                "sets": { "saveName": "$1" }
              }
            ]
          },
          "clipboardMatcher": {
            "displayName": "Factorio Blueprints",
            "rules": [
              {
                "id": "blueprint-string",
                "kind": "blueprint",
                "startsWith": "0eN",
                "pattern": "\\A0eN[A-Za-z0-9+/=]{24,}\\z",
                "labelTemplate": "Factorio Blueprint",
                "detailTemplate": "{length} chars"
              }
            ]
          },
          "companionCards": [
            {
              "id": "factorio-live",
              "title": "Factorio",
              "icon": "IconActivity",
              "layout": "keyValueGrid",
              "showInOverview": true,
              "overviewSubtitleTemplate": "{state.saveName|Waiting for Factorio log}",
              "emptyText": "Launch Factorio to track your active save automatically.",
              "rows": [
                { "label": "Status", "bind": "state.connected", "fallback": "Waiting for log", "tone": "ready" },
                { "label": "Save", "bind": "state.saveName", "fallback": "None loaded" }
              ]
            }
          ]
        }
        """;

        using ZipArchive archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        WriteEntry(archive, "pack.json", manifest);
        WriteEntry(archive, "prompt.md", "# Factorio Copilot\n\nLead with exact ratios and belt counts.\n");
        return zipPath;
    }

    private static void WriteEntry(ZipArchive archive, string name, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }
}
