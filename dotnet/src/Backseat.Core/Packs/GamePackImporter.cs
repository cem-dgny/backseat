using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

[assembly: InternalsVisibleTo("Backseat.Core.Tests")]

namespace Backseat.Core.Packs;

/// <summary>
/// Imports declarative Game Packs from a bounded, strictly validated ZIP
/// archive or local folder. Preview reads everything in memory without
/// touching the installed pack directory; install stages, validates, writes
/// <c>.installed.json</c>, and atomically moves the pack into
/// <c>profiles/packs/&lt;pack-id&gt;/</c>.
/// </summary>
public sealed class GamePackImporter
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly UTF8Encoding Utf8NoBom =
        new(encoderShouldEmitUTF8Identifier: false);

    private readonly IGamePackStore _store;
    private readonly GamePackValidator _validator;
    private readonly IClock _clock;
    private readonly ILogger _logger;
    private readonly Func<string, string, bool> _moveDirectory;

    public GamePackImporter(
        IGamePackStore? store = null,
        GamePackValidator? validator = null,
        IClock? clock = null,
        ILogger? logger = null)
        : this(store, validator, clock, logger, null)
    {
    }

    internal GamePackImporter(
        IGamePackStore? store,
        GamePackValidator? validator,
        IClock? clock,
        ILogger? logger,
        Func<string, string, bool>? moveDirectory)
    {
        _store = store ?? new GamePackStore(RepoRootLocator.Locate().RepositoryRoot);
        _validator = validator ?? new GamePackValidator();
        _clock = clock ?? new SystemClock();
        _logger = logger ?? NullLogger.Instance;
        _moveDirectory = moveDirectory ?? DefaultMoveDirectory;
    }

    public GamePackInstallPreview PreviewZip(string zipPath) =>
        BuildPreviewOrThrow(LoadZip(zipPath));

    public GamePackInstallPreview PreviewFolder(string folderPath) =>
        BuildPreviewOrThrow(LoadFolder(folderPath));

    public GamePackImportResult TryPreviewZip(string zipPath)
    {
        try
        {
            return new GamePackImportResult { Preview = PreviewZip(zipPath) };
        }
        catch (GamePackImportException ex)
        {
            return new GamePackImportResult { Errors = ex.Errors };
        }
    }

    public GamePackImportResult TryPreviewFolder(string folderPath)
    {
        try
        {
            return new GamePackImportResult { Preview = PreviewFolder(folderPath) };
        }
        catch (GamePackImportException ex)
        {
            return new GamePackImportResult { Errors = ex.Errors };
        }
    }

    public InstalledGamePack InstallFromZip(
        string zipPath,
        bool enableClipboardAutoStage = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return InstallCore(LoadZip(zipPath), enableClipboardAutoStage, cancellationToken);
    }

    public InstalledGamePack InstallFromFolder(
        string folderPath,
        bool enableClipboardAutoStage = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return InstallCore(LoadFolder(folderPath), enableClipboardAutoStage, cancellationToken);
    }

    public Task<InstalledGamePack> InstallFromZipAsync(
        string zipPath,
        bool enableClipboardAutoStage = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(InstallFromZip(zipPath, enableClipboardAutoStage, cancellationToken));
    }

    public Task<InstalledGamePack> InstallFromFolderAsync(
        string folderPath,
        bool enableClipboardAutoStage = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(InstallFromFolder(folderPath, enableClipboardAutoStage, cancellationToken));
    }

    public Task<GamePackImportResult> TryInstallFromZipAsync(
        string zipPath,
        bool enableClipboardAutoStage = false,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<GamePackImportResult>(cancellationToken);
        }

        try
        {
            return Task.FromResult(new GamePackImportResult
            {
                Installed = InstallFromZip(zipPath, enableClipboardAutoStage, cancellationToken),
            });
        }
        catch (GamePackImportException ex)
        {
            return Task.FromResult(new GamePackImportResult { Errors = ex.Errors });
        }
    }

    public Task<GamePackImportResult> TryInstallFromFolderAsync(
        string folderPath,
        bool enableClipboardAutoStage = false,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<GamePackImportResult>(cancellationToken);
        }

        try
        {
            return Task.FromResult(new GamePackImportResult
            {
                Installed = InstallFromFolder(folderPath, enableClipboardAutoStage, cancellationToken),
            });
        }
        catch (GamePackImportException ex)
        {
            return Task.FromResult(new GamePackImportResult { Errors = ex.Errors });
        }
    }

    private GamePackInstallPreview BuildPreviewOrThrow(LoadedPack loaded)
    {
        if (loaded.Errors.Count > 0)
        {
            throw new GamePackImportException(loaded.Errors);
        }

        if (loaded.Manifest is null)
        {
            throw new GamePackImportException(
            [
                new GamePackValidationError(
                    GamePackValidationCodes.InvalidManifest,
                    GamePackLimits.ManifestFileName,
                    "pack manifest could not be validated"),
            ]);
        }

        return BuildPreview(loaded, loaded.Manifest);
    }

    private GamePackInstallPreview BuildPreview(LoadedPack loaded, GamePackManifest manifest)
    {
        string existingVersion = "";
        bool isUpdate = false;
        bool isDowngrade = false;
        var warnings = new List<string>();

        if (_store.TryGetInstalled(manifest.Id, out InstalledGamePack? existing))
        {
            existingVersion = existing.Manifest.Version;
            int comparison = GamePackValidator.CompareSemVer(manifest.Version, existingVersion);
            if (comparison < 0)
            {
                isDowngrade = true;
                warnings.Add(
                    $"Installs older version {manifest.Version} over installed version {existingVersion}.");
            }
            else
            {
                isUpdate = true;
                if (comparison == 0)
                {
                    warnings.Add($"Version {manifest.Version} is already installed and will be reinstalled.");
                }
            }
        }

        IReadOnlyList<string> resolvedCandidates = manifest.LogWatcher is null
            ? []
            : _validator.PathResolver.ResolveCandidates(manifest.LogWatcher.CandidatePaths);

        return new GamePackInstallPreview
        {
            Manifest = manifest,
            PromptText = loaded.PromptText,
            SourceKind = loaded.SourceKind,
            Sha256 = loaded.Sha256,
            ExistingInstalledVersion = existingVersion,
            IsUpdate = isUpdate,
            IsDowngrade = isDowngrade,
            CapabilitiesSummary = BuildCapabilitiesSummary(manifest),
            ResolvedLogCandidates = resolvedCandidates,
            Warnings = warnings,
        };
    }

    private static List<string> BuildCapabilitiesSummary(GamePackManifest manifest)
    {
        var summary = new List<string>
        {
            "Adds game coaching prompt and speech hints",
        };

        if (manifest.TrustedSites.Count > 0)
        {
            int count = manifest.TrustedSites.Count;
            summary.Add($"Adds {count} trusted wiki/guide site{(count == 1 ? "" : "s")}");
        }

        if (manifest.LogWatcher is not null)
        {
            summary.Add(
                $"Reads game log file (read-only): {string.Join(", ", manifest.LogWatcher.CandidatePaths)}");
        }

        if (manifest.ClipboardMatcher is not null)
        {
            string clipboardLabel = string.IsNullOrWhiteSpace(manifest.ClipboardMatcher.DisplayName)
                ? "matching copies"
                : manifest.ClipboardMatcher.DisplayName;
            summary.Add($"Watches clipboard for {clipboardLabel}");
        }

        if (manifest.CompanionCards.Count > 0)
        {
            int count = manifest.CompanionCards.Count;
            summary.Add($"Adds {count} Companion status card{(count == 1 ? "" : "s")}");
        }

        return summary;
    }

    private InstalledGamePack InstallCore(
        LoadedPack loaded,
        bool enableClipboardAutoStage,
        CancellationToken cancellationToken)
    {
        if (loaded.Errors.Count > 0)
        {
            throw new GamePackImportException(loaded.Errors);
        }

        if (loaded.Manifest is null || !GamePackLimits.IsValidPackId(loaded.Manifest.Id))
        {
            throw new GamePackImportException(
            [
                new GamePackValidationError(
                    GamePackValidationCodes.InvalidManifest,
                    "id",
                    "pack manifest is missing a valid id"),
            ]);
        }

        GamePackManifest manifest = loaded.Manifest;
        string packsRoot = _store.GetPacksRoot();
        string stagingRoot = Path.Combine(packsRoot, GamePackLimits.StagingFolderName);
        string stagingDirectory = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
        string backupDirectory = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N") + ".bak");
        string destination = Path.Combine(packsRoot, manifest.Id);
        bool movedExistingToBackup = false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach (string ancestor in GetInstallStorageAncestors(packsRoot))
            {
                if (!Directory.Exists(ancestor) && !File.Exists(ancestor))
                {
                    continue;
                }

                if (IsReparsePoint(ancestor))
                {
                    throw new GamePackImportException(
                    [
                        new GamePackValidationError(
                            GamePackValidationCodes.UnsafeArchivePath,
                            "packs",
                            $"pack storage path must not traverse symlinks or reparse points: {ancestor}"),
                    ]);
                }
            }

            if (File.Exists(packsRoot))
            {
                throw new GamePackImportException(
                [
                    new GamePackValidationError(
                        GamePackValidationCodes.IoError,
                        "packs",
                        "packs root exists and is not a directory"),
                ]);
            }

            if (Directory.Exists(packsRoot) && IsReparsePoint(packsRoot))
            {
                throw new GamePackImportException(
                [
                    new GamePackValidationError(
                        GamePackValidationCodes.UnsafeArchivePath,
                        "packs",
                        "packs root must not be a symlink or reparse point"),
                ]);
            }

            Directory.CreateDirectory(stagingRoot);
            if (IsReparsePoint(stagingRoot))
            {
                throw new GamePackImportException(
                [
                    new GamePackValidationError(
                        GamePackValidationCodes.UnsafeArchivePath,
                        "packs",
                        "staging directory must not be a symlink or reparse point"),
                ]);
            }

            Directory.CreateDirectory(stagingDirectory);
            if (IsReparsePoint(stagingDirectory))
            {
                throw new GamePackImportException(
                [
                    new GamePackValidationError(
                        GamePackValidationCodes.UnsafeArchivePath,
                        manifest.Id,
                        "staging directory must not be a symlink or reparse point"),
                ]);
            }

            string stagingPrefix = Path.GetFullPath(stagingDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            foreach (PackFile file in loaded.Files.Values
                .Where(file => !string.Equals(
                    file.RelativePath,
                    GamePackLimits.InstalledMetadataFileName,
                    StringComparison.OrdinalIgnoreCase))
                .OrderBy(file => file.RelativePath, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string target = Path.GetFullPath(
                    Path.Combine(
                        stagingDirectory,
                        string.Join(Path.DirectorySeparatorChar, file.RelativePath.Split('/'))));
                if (!target.StartsWith(stagingPrefix, PathComparison))
                {
                    throw new GamePackImportException(
                    [
                        new GamePackValidationError(
                            GamePackValidationCodes.UnsafeArchivePath,
                            file.RelativePath,
                            "pack file path escapes the staging directory"),
                    ]);
                }

                string? parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                File.WriteAllBytes(target, file.Bytes);
            }

            var metadata = new PackInstallMetadata
            {
                InstalledAtUtc = _clock.UtcNow,
                SourceKind = loaded.SourceKind,
                Sha256 = loaded.Sha256,
                ClipboardAutoStageEnabled = enableClipboardAutoStage,
                ManualLogPath = "",
            };

            string metadataPath = Path.Combine(stagingDirectory, GamePackLimits.InstalledMetadataFileName);
            File.WriteAllText(metadataPath, GamePackJson.Serialize(metadata), Utf8NoBom);

            cancellationToken.ThrowIfCancellationRequested();

            if (Directory.Exists(destination))
            {
                if (IsReparsePoint(destination))
                {
                    throw new GamePackImportException(
                    [
                        new GamePackValidationError(
                            GamePackValidationCodes.UnsafeArchivePath,
                            manifest.Id,
                            "existing pack directory must not be a symlink or reparse point"),
                    ]);
                }

                MoveDirectoryOrThrow(destination, backupDirectory);
                movedExistingToBackup = true;
            }
            else if (File.Exists(destination))
            {
                throw new GamePackImportException(
                [
                    new GamePackValidationError(
                        GamePackValidationCodes.IoError,
                        manifest.Id,
                        "install destination exists and is not a directory"),
                ]);
            }

            MoveDirectoryOrThrow(stagingDirectory, destination);

            _logger.LogInformation(
                "Installed game pack {PackId} v{Version} with clipboardAutoStage={ClipboardAutoStage}",
                manifest.Id,
                manifest.Version,
                enableClipboardAutoStage);

            return new InstalledGamePack
            {
                PackId = manifest.Id,
                InstallDirectory = destination,
                Manifest = manifest,
                Metadata = metadata,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (GamePackImportException)
        {
            throw;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            throw new GamePackImportException(
            [
                new GamePackValidationError(
                    GamePackValidationCodes.IoError,
                    manifest.Id,
                    $"could not install game pack: {ex.Message}"),
            ]);
        }
        finally
        {
            TryDeleteDirectory(stagingDirectory);
            if (movedExistingToBackup && Directory.Exists(backupDirectory))
            {
                if (!Directory.Exists(destination))
                {
                    try
                    {
                        MoveDirectoryOrThrow(backupDirectory, destination);
                    }
                    catch (Exception ex) when (IsFileAccessException(ex))
                    {
                        _logger.LogWarning(
                            "Could not restore previous game pack {PackId}: {Reason}. Previous pack preserved at {BackupDirectory}",
                            manifest.Id,
                            ex.Message,
                            backupDirectory);
                    }
                }

                if (Directory.Exists(destination))
                {
                    TryDeleteDirectory(backupDirectory);
                }
            }

            TryDeleteDirectoryIfEmpty(stagingRoot);
        }
    }

    private LoadedPack LoadZip(string zipPath)
    {
        var loaded = new LoadedPack { SourceKind = GamePackSourceKinds.Zip };
        if (string.IsNullOrWhiteSpace(zipPath))
        {
            loaded.Errors.Add(new GamePackValidationError(
                GamePackValidationCodes.SourceNotFound,
                "source",
                "ZIP archive path is required"));
            return loaded;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(zipPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            loaded.Errors.Add(new GamePackValidationError(
                GamePackValidationCodes.SourceNotFound,
                "source",
                $"ZIP archive path is not valid: {zipPath}"));
            return loaded;
        }

        if (!File.Exists(fullPath))
        {
            loaded.Errors.Add(new GamePackValidationError(
                GamePackValidationCodes.SourceNotFound,
                "source",
                $"ZIP archive was not found: {zipPath}"));
            return loaded;
        }

        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            ReadZipArchive(archive, loaded);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or ArgumentException)
        {
            if (loaded.Errors.Count == 0)
            {
                loaded.Errors.Add(new GamePackValidationError(
                    GamePackValidationCodes.InvalidArchive,
                    "source",
                    $"File is not a valid ZIP archive: {ex.Message}"));
            }
        }

        return loaded;
    }

    private void ReadZipArchive(ZipArchive archive, LoadedPack loaded)
    {
        var rawFiles = new List<RawFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int fileCount = 0;
        int rawCount = 0;

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            rawCount++;
            if (rawCount > GamePackLimits.MaxArchiveEntries * 4)
            {
                loaded.Errors.Add(new GamePackValidationError(
                    GamePackValidationCodes.TooManyFiles,
                    "archive",
                    $"archive must have at most {GamePackLimits.MaxArchiveEntries} file entries"));
                return;
            }

            string rawName = entry.FullName;
            bool isDirectory = rawName.EndsWith('/')
                || rawName.EndsWith('\\')
                || string.IsNullOrEmpty(entry.Name);
            string? pathError = ValidateAndNormalizePath(rawName, out string normalized);
            if (pathError is not null)
            {
                loaded.Errors.Add(new GamePackValidationError(
                    GamePackValidationCodes.UnsafeArchivePath,
                    "archive",
                    pathError));
                continue;
            }

            if (!seen.Add(normalized))
            {
                loaded.Errors.Add(new GamePackValidationError(
                    GamePackValidationCodes.UnsafeArchivePath,
                    normalized,
                    "duplicate archive entry path"));
                continue;
            }

            uint unixFileType = ((uint)entry.ExternalAttributes >> 16) & 0xF000u;
            if (unixFileType == 0xA000u)
            {
                loaded.Errors.Add(new GamePackValidationError(
                    GamePackValidationCodes.UnsafeArchivePath,
                    normalized,
                    "archive must not contain Unix symlink entries"));
                continue;
            }

            if (isDirectory)
            {
                continue;
            }

            fileCount++;
            if (fileCount > GamePackLimits.MaxArchiveEntries)
            {
                loaded.Errors.Add(new GamePackValidationError(
                    GamePackValidationCodes.TooManyFiles,
                    "archive",
                    $"archive must have at most {GamePackLimits.MaxArchiveEntries} file entries"));
                return;
            }

            ZipArchiveEntry captured = entry;
            rawFiles.Add(new RawFile(normalized, () => captured.Open()));
        }

        if (loaded.Errors.Count > 0)
        {
            return;
        }

        LoadFromRawFiles(rawFiles, GamePackSourceKinds.Zip, loaded);
    }

    private LoadedPack LoadFolder(string folderPath)
    {
        var loaded = new LoadedPack { SourceKind = GamePackSourceKinds.Folder };
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            loaded.Errors.Add(new GamePackValidationError(
                GamePackValidationCodes.SourceNotFound,
                "source",
                "Pack folder path is required"));
            return loaded;
        }

        string root;
        try
        {
            root = Path.GetFullPath(folderPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            loaded.Errors.Add(new GamePackValidationError(
                GamePackValidationCodes.SourceNotFound,
                "source",
                $"Pack folder path is not valid: {folderPath}"));
            return loaded;
        }

        if (!Directory.Exists(root))
        {
            loaded.Errors.Add(new GamePackValidationError(
                GamePackValidationCodes.SourceNotFound,
                "source",
                $"Pack folder was not found: {folderPath}"));
            return loaded;
        }

        if (IsReparsePoint(root))
        {
            loaded.Errors.Add(new GamePackValidationError(
                GamePackValidationCodes.UnsafeArchivePath,
                "source",
                "pack folder must not be a symlink or reparse point"));
            return loaded;
        }

        var rawFiles = new List<RawFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(root);
        int fileCount = 0;
        int entryCount = 0;

        while (pending.Count > 0)
        {
            string current = pending.Pop();
            List<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(current)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                loaded.Errors.Add(new GamePackValidationError(
                    GamePackValidationCodes.IoError,
                    "source",
                    $"Could not read pack folder: {ex.Message}"));
                return loaded;
            }

            foreach (string entry in entries)
            {
                entryCount++;
                if (entryCount > GamePackLimits.MaxArchiveEntries * 4)
                {
                    loaded.Errors.Add(new GamePackValidationError(
                        GamePackValidationCodes.TooManyFiles,
                        "folder",
                        $"pack folder must contain at most {GamePackLimits.MaxArchiveEntries} files"));
                    return loaded;
                }

                string relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                string? pathError = ValidateAndNormalizePath(relative, out string normalized);
                if (pathError is not null)
                {
                    loaded.Errors.Add(new GamePackValidationError(
                        GamePackValidationCodes.UnsafeArchivePath,
                        normalized.Length > 0 ? normalized : relative,
                        pathError));
                    continue;
                }

                if (!seen.Add(normalized))
                {
                    loaded.Errors.Add(new GamePackValidationError(
                        GamePackValidationCodes.UnsafeArchivePath,
                        normalized,
                        "duplicate pack file path"));
                    continue;
                }

                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(entry);
                }
                catch (Exception ex) when (IsFileAccessException(ex))
                {
                    loaded.Errors.Add(new GamePackValidationError(
                        GamePackValidationCodes.IoError,
                        normalized,
                        $"Could not read pack folder entry: {ex.Message}"));
                    return loaded;
                }

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    loaded.Errors.Add(new GamePackValidationError(
                        GamePackValidationCodes.UnsafeArchivePath,
                        normalized,
                        "pack folder must not contain symlinks or reparse points"));
                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                    continue;
                }

                fileCount++;
                if (fileCount > GamePackLimits.MaxArchiveEntries)
                {
                    loaded.Errors.Add(new GamePackValidationError(
                        GamePackValidationCodes.TooManyFiles,
                        "folder",
                        $"pack folder must contain at most {GamePackLimits.MaxArchiveEntries} files"));
                    return loaded;
                }

                string entryFullPath = entry;
                rawFiles.Add(new RawFile(
                    normalized,
                    () => new FileStream(
                        entryFullPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete)));
            }
        }

        if (loaded.Errors.Count > 0)
        {
            return loaded;
        }

        LoadFromRawFiles(rawFiles, GamePackSourceKinds.Folder, loaded);
        return loaded;
    }

    private void LoadFromRawFiles(
        IReadOnlyList<RawFile> rawFiles,
        string sourceKind,
        LoadedPack loaded)
    {
        loaded.SourceKind = sourceKind;

        List<RawFile> manifestCandidates = rawFiles
            .Where(file => string.Equals(
                GetFileName(file.NormalizedPath),
                GamePackLimits.ManifestFileName,
                StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (manifestCandidates.Count == 0)
        {
            loaded.Errors.Add(new GamePackValidationError(
                GamePackValidationCodes.MissingManifest,
                "pack.json",
                "pack must contain a pack.json file"));
            return;
        }

        if (manifestCandidates.Count > 1)
        {
            loaded.Errors.Add(new GamePackValidationError(
                GamePackValidationCodes.MissingManifest,
                "pack.json",
                "pack must contain exactly one pack.json file"));
            return;
        }

        string manifestPath = manifestCandidates[0].NormalizedPath;
        string rootPrefix = "";
        int slash = manifestPath.LastIndexOf('/');
        if (slash >= 0)
        {
            rootPrefix = manifestPath[..(slash + 1)];
            string rootFolder = rootPrefix[..^1];
            if (rootFolder.Contains('/', StringComparison.Ordinal))
            {
                loaded.Errors.Add(new GamePackValidationError(
                    GamePackValidationCodes.UnsafeArchivePath,
                    manifestPath,
                    "pack.json must be at the pack root or inside a single top-level folder"));
                return;
            }

            if (rawFiles.Any(file => !file.NormalizedPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)))
            {
                loaded.Errors.Add(new GamePackValidationError(
                    GamePackValidationCodes.UnsafeArchivePath,
                    manifestPath,
                    "pack mixes files inside and outside its root folder"));
                return;
            }
        }

        var relativeFiles = new List<RawFile>(rawFiles.Count);
        foreach (RawFile file in rawFiles)
        {
            string relativePath = rootPrefix.Length == 0
                ? file.NormalizedPath
                : file.NormalizedPath[rootPrefix.Length..];
            if (relativePath.Length == 0)
            {
                loaded.Errors.Add(new GamePackValidationError(
                    GamePackValidationCodes.UnsafeArchivePath,
                    file.NormalizedPath,
                    "pack file path is empty after unwrapping the root folder"));
                return;
            }

            relativeFiles.Add(new RawFile(relativePath, file.OpenStream));
        }

        foreach (RawFile file in relativeFiles)
        {
            string extension = Path.GetExtension(GetFileName(file.NormalizedPath));
            if (!GamePackLimits.IsAllowedPackExtension(extension))
            {
                loaded.Errors.Add(new GamePackValidationError(
                    GamePackValidationCodes.DisallowedFile,
                    file.NormalizedPath,
                    $"file type '{extension}' is not allowed; only .json, .md, and .txt files are permitted"));
            }
        }

        if (loaded.Errors.Count > 0)
        {
            return;
        }

        RawFile? manifestFile = relativeFiles.FirstOrDefault(file =>
            string.Equals(file.NormalizedPath, GamePackLimits.ManifestFileName, StringComparison.OrdinalIgnoreCase));
        if (manifestFile is null)
        {
            loaded.Errors.Add(new GamePackValidationError(
                GamePackValidationCodes.MissingManifest,
                "pack.json",
                "pack must contain a pack.json file at its root"));
            return;
        }

        PackFile? manifestPackFile = ReadSourceFile(manifestFile, GamePackLimits.MaxManifestBytes, loaded);
        if (manifestPackFile is null)
        {
            return;
        }

        var canonicalManifestFile = new PackFile(
            GamePackLimits.ManifestFileName,
            manifestPackFile.Bytes,
            manifestPackFile.Text);
        loaded.Files[canonicalManifestFile.RelativePath] = canonicalManifestFile;
        string promptHint = ExtractPromptFileHint(manifestPackFile.Text);

        string[] otherOrder = relativeFiles
            .Where(file => !ReferenceEquals(file, manifestFile))
            .Select(file => file.NormalizedPath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        foreach (string relativePath in otherOrder)
        {
            if (string.Equals(
                relativePath,
                GamePackLimits.InstalledMetadataFileName,
                StringComparison.OrdinalIgnoreCase))
            {
                // Local install metadata is generated by Backseat and never treated as pack content.
                continue;
            }

            RawFile? sourceFile = relativeFiles.FirstOrDefault(file =>
                string.Equals(file.NormalizedPath, relativePath, StringComparison.Ordinal));
            if (sourceFile is null)
            {
                continue;
            }

            int maxBytes = string.Equals(relativePath, promptHint, StringComparison.OrdinalIgnoreCase)
                ? GamePackLimits.MaxPromptBytes
                : GamePackLimits.MaxAuxDocBytes;
            PackFile? packFile = ReadSourceFile(sourceFile, maxBytes, loaded);
            if (packFile is null)
            {
                return;
            }

            loaded.Files[packFile.RelativePath] = packFile;
        }

        PackFile? promptFile = loaded.Files.Values.FirstOrDefault(file =>
            string.Equals(file.RelativePath, promptHint, StringComparison.OrdinalIgnoreCase));

        if (promptFile is null)
        {
            loaded.Errors.Add(new GamePackValidationError(
                GamePackValidationCodes.MissingPrompt,
                promptHint,
                $"prompt file '{promptHint}' was not found in the pack"));
            GamePackValidationResult manifestOnly = _validator.Validate(manifestPackFile.Text);
            loaded.Errors.AddRange(manifestOnly.Errors);
            return;
        }

        GamePackValidationResult validation = _validator.Validate(
            manifestPackFile.Text,
            promptFile.Text,
            promptFile.RelativePath);
        if (!validation.IsValid || validation.Manifest is null)
        {
            loaded.Errors.AddRange(validation.Errors);
            return;
        }

        loaded.Manifest = validation.Manifest;
        loaded.PromptText = promptFile.Text;
        loaded.PromptRelativePath = promptFile.RelativePath;
        loaded.Sha256 = ComputeCanonicalSha256(loaded.Files.Values);
    }

    private static PackFile? ReadSourceFile(RawFile file, int maxBytes, LoadedPack loaded)
    {
        try
        {
            using Stream stream = file.OpenStream();
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[8192];
            while (true)
            {
                int read = stream.Read(chunk, 0, chunk.Length);
                if (read <= 0)
                {
                    break;
                }

                int fileBytes = checked((int)buffer.Length + read);
                if (fileBytes > maxBytes)
                {
                    loaded.Errors.Add(new GamePackValidationError(
                        GamePackValidationCodes.FileTooLarge,
                        file.NormalizedPath,
                        $"file must be at most {maxBytes} bytes"));
                    return null;
                }

                loaded.TotalBytes += read;
                if (loaded.TotalBytes > GamePackLimits.MaxTotalUncompressedBytes)
                {
                    loaded.Errors.Add(new GamePackValidationError(
                        GamePackValidationCodes.PackTooLarge,
                        "pack",
                        $"total uncompressed pack size must be at most {GamePackLimits.MaxTotalUncompressedBytes} bytes"));
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }

            byte[] raw = buffer.ToArray();
            string text;
            try
            {
                text = StrictUtf8.GetString(raw);
            }
            catch (DecoderFallbackException)
            {
                loaded.Errors.Add(new GamePackValidationError(
                    GamePackValidationCodes.InvalidEncoding,
                    file.NormalizedPath,
                    "file must be valid UTF-8 text"));
                return null;
            }

            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text[1..];
            }

            return new PackFile(file.NormalizedPath, raw, text);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            loaded.Errors.Add(new GamePackValidationError(
                GamePackValidationCodes.IoError,
                file.NormalizedPath,
                $"could not read pack file: {ex.Message}"));
            return null;
        }
    }

    private static string ExtractPromptFileHint(string manifestText)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(manifestText);
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("promptFile", out JsonElement element)
                && element.ValueKind == JsonValueKind.String)
            {
                string value = element.GetString() ?? "";
                if (value.Length > 0 && value.Length <= GamePackLimits.MaxPromptFileChars)
                {
                    return value;
                }
            }
        }
        catch (JsonException)
        {
            // Invalid manifests are reported by the validator after files are read.
        }

        return GamePackLimits.DefaultPromptFile;
    }

    private static string? ValidateAndNormalizePath(string raw, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrEmpty(raw))
        {
            return "path is empty";
        }

        string path = raw.Replace('\\', '/');
        if (path.EndsWith('/'))
        {
            path = path[..^1];
        }

        if (path.Length == 0)
        {
            return "path is empty";
        }

        if (path.StartsWith('/'))
        {
            return "path must be relative and must not start with '/'";
        }

        foreach (char ch in path)
        {
            if (ch == '\0' || char.IsControl(ch))
            {
                return "path must not contain control characters";
            }
        }

        if (path.Contains(':', StringComparison.Ordinal))
        {
            return "path must not contain drive letters or colons";
        }

        if (path.IndexOfAny(['*', '?', '<', '>', '"', '|']) >= 0)
        {
            return "path must not contain wildcards or invalid file name characters";
        }

        if (path.Length > GamePackLimits.MaxPackRelativePathChars)
        {
            return $"path must be at most {GamePackLimits.MaxPackRelativePathChars} characters";
        }

        string[] segments = path.Split('/');
        foreach (string segment in segments)
        {
            if (segment.Length == 0)
            {
                return "path must not contain empty segments";
            }

            if (segment is "." or "..")
            {
                return "path must not contain '.' or '..' traversal segments";
            }

            if (segment.Length > GamePackLimits.MaxPackPathSegmentChars)
            {
                return $"path segment must be at most {GamePackLimits.MaxPackPathSegmentChars} characters";
            }

            if (segment.EndsWith('.') || segment.EndsWith(' '))
            {
                return "path segments must not end with a dot or space";
            }

            if (GamePackLimits.IsWindowsReservedName(segment))
            {
                return $"path uses reserved Windows device name '{segment}'";
            }
        }

        normalized = path;
        return null;
    }

    private static string GetFileName(string normalizedPath)
    {
        int slash = normalizedPath.LastIndexOf('/');
        return slash < 0 ? normalizedPath : normalizedPath[(slash + 1)..];
    }

    private static string ComputeCanonicalSha256(IEnumerable<PackFile> files)
    {
        using var canonical = new MemoryStream();
        foreach (PackFile file in files
            .Where(file => !string.Equals(
                file.RelativePath,
                GamePackLimits.InstalledMetadataFileName,
                StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.RelativePath, StringComparer.Ordinal))
        {
            AppendHashField(canonical, Encoding.UTF8.GetBytes(file.RelativePath));
            AppendHashField(canonical, file.Bytes);
        }

        byte[] digest = SHA256.HashData(canonical.ToArray());
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static void AppendHashField(Stream stream, byte[] value)
    {
        byte[] length = Encoding.ASCII.GetBytes(
            value.Length.ToString(CultureInfo.InvariantCulture) + ":");
        stream.Write(length, 0, length.Length);
        stream.Write(value, 0, value.Length);
        stream.WriteByte((byte)'\n');
    }

    private static bool DefaultMoveDirectory(string source, string destination)
    {
        Directory.Move(source, destination);
        return true;
    }

    private void MoveDirectoryOrThrow(string source, string destination)
    {
        if (!_moveDirectory(source, destination))
        {
            throw new IOException(
                $"Directory move from '{source}' to '{destination}' was rejected.");
        }
    }

    private static IEnumerable<string> GetInstallStorageAncestors(string packsRoot)
    {
        string? profilesRoot = GetParentDirectory(packsRoot);
        string? workspaceRoot = profilesRoot is null ? null : GetParentDirectory(profilesRoot);
        if (workspaceRoot is not null)
        {
            yield return workspaceRoot;
        }

        if (profilesRoot is not null)
        {
            yield return profilesRoot;
        }

        yield return Path.GetFullPath(packsRoot);
    }

    private static string? GetParentDirectory(string path)
    {
        string full = Path.GetFullPath(path);
        string trimmed = full.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 0)
        {
            return null;
        }

        string? parent = Path.GetDirectoryName(trimmed);
        return string.IsNullOrEmpty(parent) ? null : parent;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            return true;
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            // Best-effort cleanup of staging directories.
        }
    }

    private static void TryDeleteDirectoryIfEmpty(string path)
    {
        try
        {
            if (Directory.Exists(path)
                && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path, recursive: false);
            }
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            // Best-effort cleanup of the staging root.
        }
    }

    private static bool IsFileAccessException(Exception ex) =>
        ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;

    private sealed record RawFile(string NormalizedPath, Func<Stream> OpenStream);

    private sealed record PackFile(string RelativePath, byte[] Bytes, string Text);

    private sealed class LoadedPack
    {
        public string SourceKind { get; set; } = "";

        public List<GamePackValidationError> Errors { get; } = [];

        public Dictionary<string, PackFile> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int TotalBytes { get; set; }

        public GamePackManifest? Manifest { get; set; }

        public string PromptText { get; set; } = "";

        public string PromptRelativePath { get; set; } = "";

        public string Sha256 { get; set; } = "";
    }
}
