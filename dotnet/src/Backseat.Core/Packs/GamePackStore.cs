using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Packs;

/// <summary>
/// Disk-backed library of installed Game Packs under
/// <c>&lt;workspaceRoot&gt;/profiles/packs/&lt;pack-id&gt;/</c>.
/// </summary>
public interface IGamePackStore
{
    string GetPacksRoot();

    IReadOnlyList<InstalledGamePack> ListInstalled();

    bool TryGetInstalled(string packId, [NotNullWhen(true)] out InstalledGamePack? pack);

    string ReadUpstreamPrompt(string packId);

    PackInstallMetadata UpdateInstallMetadata(
        string packId,
        Func<PackInstallMetadata, PackInstallMetadata> updater);

    bool Uninstall(string packId);
}

public sealed class GamePackStore : IGamePackStore
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly object _lock = new();
    private readonly string _workspaceRoot;
    private readonly string _profilesRoot;
    private readonly string _packsRoot;
    private readonly IAtomicFileStore _fileStore;
    private readonly ILogger _logger;
    private readonly GamePackValidator _validator;

    public GamePackStore(
        string workspaceRoot,
        IAtomicFileStore? fileStore = null,
        ILogger? logger = null,
        GamePackValidator? validator = null)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            throw new ArgumentException("Workspace root is required.", nameof(workspaceRoot));
        }

        _workspaceRoot = Path.GetFullPath(workspaceRoot);
        _profilesRoot = Path.Combine(_workspaceRoot, "profiles");
        _packsRoot = Path.Combine(_profilesRoot, "packs");
        _fileStore = fileStore ?? new AtomicFileStore();
        _logger = logger ?? NullLogger.Instance;
        _validator = validator ?? new GamePackValidator();
    }

    public string GetPacksRoot() => _packsRoot;

    public string GetPackDirectory(string packId)
    {
        ValidatePackId(packId, nameof(packId));
        return BuildPackDirectory(packId);
    }

    public IReadOnlyList<InstalledGamePack> ListInstalled()
    {
        lock (_lock)
        {
            var result = new List<InstalledGamePack>();
            if (!Directory.Exists(_packsRoot))
            {
                return result;
            }

            if (IsPacksRootBlocked())
            {
                _logger.LogWarning(
                    "Ignoring game pack root that is a symlink or reparse point: {Root}",
                    _packsRoot);
                return result;
            }

            IEnumerable<string> directories;
            try
            {
                directories = Directory.EnumerateDirectories(_packsRoot)
                    .OrderBy(path => Path.GetFileName(path) ?? "", StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                _logger.LogWarning("Could not enumerate installed game packs: {Reason}", ex.Message);
                return result;
            }

            foreach (string directory in directories)
            {
                string? name = Path.GetFileName(directory);
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                if (name.StartsWith(".", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!GamePackLimits.IsValidPackId(name))
                {
                    _logger.LogWarning("Ignoring game pack folder with invalid id: {Folder}", name);
                    continue;
                }

                if (!TryGetIsReparsePoint(directory, out bool isReparse) || isReparse)
                {
                    _logger.LogWarning("Ignoring game pack folder that is a symlink or reparse point: {Folder}", name);
                    continue;
                }

                if (TryLoadPackCore(name, directory, out InstalledGamePack? pack))
                {
                    result.Add(pack);
                }
            }

            return result;
        }
    }

    public bool TryGetInstalled(string packId, [NotNullWhen(true)] out InstalledGamePack? pack)
    {
        lock (_lock)
        {
            pack = null;
            if (string.IsNullOrWhiteSpace(packId) || !GamePackLimits.IsValidPackId(packId))
            {
                return false;
            }

            if (IsPacksRootBlocked())
            {
                return false;
            }

            string directory = BuildPackDirectory(packId);
            if (!Directory.Exists(directory))
            {
                return false;
            }

            if (!TryGetIsReparsePoint(directory, out bool isReparse) || isReparse)
            {
                return false;
            }

            return TryLoadPackCore(packId, directory, out pack);
        }
    }

    public string ReadUpstreamPrompt(string packId)
    {
        lock (_lock)
        {
            ValidatePackId(packId, nameof(packId));
            if (IsPacksRootBlocked())
            {
                throw new InvalidOperationException(
                    "The game packs directory is a symlink or reparse point.");
            }

            string packDirectory = BuildPackDirectory(packId);
            if (!Directory.Exists(packDirectory))
            {
                throw new InvalidOperationException($"Game pack '{packId}' is not installed.");
            }

            if (!TryGetIsReparsePoint(packDirectory, out bool isReparse) || isReparse)
            {
                throw new InvalidOperationException(
                    $"Game pack '{packId}' directory is a symlink or reparse point.");
            }

            string manifestPath = Path.Combine(packDirectory, GamePackLimits.ManifestFileName);
            if (!File.Exists(manifestPath))
            {
                throw new InvalidOperationException($"Game pack '{packId}' is missing pack.json.");
            }

            if (!TryGetIsReparsePoint(manifestPath, out bool manifestIsReparse) || manifestIsReparse)
            {
                throw new InvalidOperationException(
                    $"Game pack '{packId}' manifest is a symlink or reparse point.");
            }

            if (!TryReadTextFile(manifestPath, GamePackLimits.MaxManifestBytes, out string manifestText, out string? manifestError))
            {
                throw new InvalidOperationException(
                    $"Game pack '{packId}' manifest could not be read: {manifestError}");
            }

            GamePackValidationResult validation = _validator.Validate(manifestText);
            if (!validation.IsValid || validation.Manifest is null)
            {
                string firstError = validation.Errors.Count > 0 ? validation.Errors[0].Message : "invalid manifest";
                throw new InvalidOperationException($"Game pack '{packId}' is invalid: {firstError}");
            }

            GamePackManifest manifest = validation.Manifest;
            if (!string.Equals(manifest.Id, packId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Game pack '{packId}' manifest id '{manifest.Id}' does not match its folder.");
            }

            if (!TryResolvePackRelativePath(packDirectory, manifest.PromptFile, out string promptPath, out string? promptPathError))
            {
                throw new InvalidOperationException(
                    $"Game pack '{packId}' prompt path is invalid: {promptPathError}");
            }

            if (!File.Exists(promptPath))
            {
                throw new FileNotFoundException(
                    $"Game pack '{packId}' prompt file '{manifest.PromptFile}' was not found.",
                    promptPath);
            }

            if (!TryReadTextFile(promptPath, GamePackLimits.MaxPromptBytes, out string promptText, out string? promptReadError))
            {
                throw new InvalidOperationException(
                    $"Game pack '{packId}' prompt file could not be read: {promptReadError}");
            }

            GamePackValidationResult fullValidation = _validator.Validate(
                manifestText,
                promptText,
                manifest.PromptFile);
            if (!fullValidation.IsValid)
            {
                string firstError = fullValidation.Errors.Count > 0
                    ? fullValidation.Errors[0].Message
                    : "invalid pack";
                throw new InvalidOperationException(
                    $"Game pack '{packId}' failed validation: {firstError}");
            }

            return promptText;
        }
    }

    public PackInstallMetadata UpdateInstallMetadata(
        string packId,
        Func<PackInstallMetadata, PackInstallMetadata> updater)
    {
        ArgumentNullException.ThrowIfNull(updater);
        lock (_lock)
        {
            ValidatePackId(packId, nameof(packId));
            if (IsPacksRootBlocked())
            {
                throw new InvalidOperationException(
                    "The game packs directory is a symlink or reparse point.");
            }

            string packDirectory = BuildPackDirectory(packId);
            if (!Directory.Exists(packDirectory))
            {
                throw new InvalidOperationException($"Game pack '{packId}' is not installed.");
            }

            if (!TryGetIsReparsePoint(packDirectory, out bool isReparse) || isReparse)
            {
                throw new InvalidOperationException(
                    $"Game pack '{packId}' directory is a symlink or reparse point.");
            }

            string manifestPath = Path.Combine(packDirectory, GamePackLimits.ManifestFileName);
            if (!TryGetIsReparsePoint(manifestPath, out bool manifestIsReparse) || manifestIsReparse)
            {
                throw new InvalidOperationException(
                    $"Game pack '{packId}' manifest is a symlink or reparse point.");
            }

            if (!File.Exists(manifestPath))
            {
                throw new InvalidOperationException($"Game pack '{packId}' is missing pack.json.");
            }

            PackInstallMetadata current = ReadMetadata(packDirectory);
            PackInstallMetadata? updated = updater(current);
            if (updated is null)
            {
                throw new InvalidOperationException("Install metadata updater returned null.");
            }

            PackInstallMetadata normalized = NormalizeMetadata(updated);
            string metadataPath = Path.Combine(packDirectory, GamePackLimits.InstalledMetadataFileName);
            if (!TryGetIsReparsePoint(metadataPath, out bool metadataIsReparse) || metadataIsReparse)
            {
                throw new InvalidOperationException(
                    $"Game pack '{packId}' metadata path is a symlink or reparse point.");
            }

            try
            {
                _fileStore.WriteText(metadataPath, GamePackJson.Serialize(normalized));
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new InvalidOperationException(
                    $"Could not write install metadata for game pack '{packId}': {ex.Message}",
                    ex);
            }

            return normalized;
        }
    }

    public bool Uninstall(string packId)
    {
        lock (_lock)
        {
            ValidatePackId(packId, nameof(packId));
            if (IsPacksRootBlocked())
            {
                throw new InvalidOperationException(
                    "The game packs directory is a symlink or reparse point.");
            }

            string packDirectory = BuildPackDirectory(packId);
            if (!Directory.Exists(packDirectory))
            {
                return false;
            }

            if (!TryGetIsReparsePoint(packDirectory, out bool isReparse) || isReparse)
            {
                throw new InvalidOperationException(
                    $"Game pack '{packId}' directory is a symlink or reparse point and cannot be removed.");
            }

            EnsureNoNestedReparsePoints(packDirectory, packId);

            try
            {
                Directory.Delete(packDirectory, recursive: true);
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new InvalidOperationException(
                    $"Could not delete game pack '{packId}': {ex.Message}",
                    ex);
            }

            return true;
        }
    }

    private string BuildPackDirectory(string packId)
    {
        string candidate = Path.GetFullPath(Path.Combine(_packsRoot, packId));
        string prefix = _packsRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(prefix, PathComparison))
        {
            throw new ArgumentException($"Game pack id '{packId}' escapes the packs directory.", nameof(packId));
        }

        return candidate;
    }

    private bool TryLoadPackCore(
        string packId,
        string packDirectory,
        [NotNullWhen(true)] out InstalledGamePack? pack)
    {
        pack = null;
        string manifestPath = Path.Combine(packDirectory, GamePackLimits.ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            _logger.LogWarning("Ignoring game pack folder without pack.json: {PackId}", packId);
            return false;
        }

        if (!TryGetIsReparsePoint(manifestPath, out bool manifestIsReparse) || manifestIsReparse)
        {
            _logger.LogWarning(
                "Ignoring game pack '{PackId}' whose manifest is a symlink or reparse point.",
                packId);
            return false;
        }

        if (!TryReadTextFile(
            manifestPath,
            GamePackLimits.MaxManifestBytes,
            out string manifestText,
            out string? manifestError))
        {
            _logger.LogWarning("Ignoring game pack '{PackId}' with unreadable manifest: {Reason}", packId, manifestError);
            return false;
        }

        GamePackValidationResult manifestOnly = _validator.Validate(manifestText);
        if (!manifestOnly.IsValid || manifestOnly.Manifest is null)
        {
            string firstError = manifestOnly.Errors.Count > 0 ? manifestOnly.Errors[0].Message : "invalid manifest";
            _logger.LogWarning("Ignoring game pack '{PackId}' with invalid manifest: {Reason}", packId, firstError);
            return false;
        }

        GamePackManifest manifest = manifestOnly.Manifest;
        if (!string.Equals(manifest.Id, packId, StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "Ignoring game pack folder '{PackId}' whose manifest id is '{ManifestId}'.",
                packId,
                manifest.Id);
            return false;
        }

        if (!TryResolvePackRelativePath(packDirectory, manifest.PromptFile, out string promptPath, out string? promptPathError))
        {
            _logger.LogWarning("Ignoring game pack '{PackId}' with invalid prompt path: {Reason}", packId, promptPathError);
            return false;
        }

        if (!File.Exists(promptPath))
        {
            _logger.LogWarning("Ignoring game pack '{PackId}' that is missing its prompt file.", packId);
            return false;
        }

        if (!TryReadTextFile(
            promptPath,
            GamePackLimits.MaxPromptBytes,
            out string promptText,
            out string? promptReadError))
        {
            _logger.LogWarning("Ignoring game pack '{PackId}' with unreadable prompt file: {Reason}", packId, promptReadError);
            return false;
        }

        GamePackValidationResult fullValidation = _validator.Validate(manifestText, promptText, manifest.PromptFile);
        if (!fullValidation.IsValid || fullValidation.Manifest is null)
        {
            string firstError = fullValidation.Errors.Count > 0 ? fullValidation.Errors[0].Message : "invalid pack";
            _logger.LogWarning("Ignoring game pack '{PackId}' that failed validation: {Reason}", packId, firstError);
            return false;
        }

        pack = new InstalledGamePack
        {
            PackId = packId,
            InstallDirectory = packDirectory,
            Manifest = fullValidation.Manifest,
            Metadata = ReadMetadata(packDirectory),
        };
        return true;
    }

    private PackInstallMetadata ReadMetadata(string packDirectory)
    {
        string metadataPath = Path.Combine(packDirectory, GamePackLimits.InstalledMetadataFileName);
        if (!File.Exists(metadataPath))
        {
            return CreateDefaultMetadata(packDirectory);
        }

        if (!TryGetIsReparsePoint(metadataPath, out bool isReparse) || isReparse)
        {
            _logger.LogWarning(
                "Ignoring symlink or reparse point install metadata in {Directory}.",
                packDirectory);
            return CreateDefaultMetadata(packDirectory);
        }

        if (!TryReadTextFile(
            metadataPath,
            GamePackLimits.MaxMetadataBytes,
            out string text,
            out string? readError))
        {
            _logger.LogWarning("Could not read install metadata in {Directory}: {Reason}", packDirectory, readError);
            return CreateDefaultMetadata(packDirectory);
        }

        try
        {
            PackInstallMetadata? parsed = GamePackJson.Deserialize<PackInstallMetadata>(text);
            if (parsed is not null)
            {
                return NormalizeMetadata(parsed);
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning("Could not parse install metadata in {Directory}: {Reason}", packDirectory, ex.Message);
        }
        catch (NotSupportedException ex)
        {
            _logger.LogWarning("Could not parse install metadata in {Directory}: {Reason}", packDirectory, ex.Message);
        }

        return CreateDefaultMetadata(packDirectory);
    }

    private static PackInstallMetadata CreateDefaultMetadata(string packDirectory)
    {
        DateTimeOffset installedAt = DateTimeOffset.MinValue;
        try
        {
            DateTime written = Directory.GetLastWriteTimeUtc(packDirectory);
            if (written.Kind == DateTimeKind.Utc)
            {
                installedAt = new DateTimeOffset(written, TimeSpan.Zero);
            }
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            installedAt = DateTimeOffset.MinValue;
        }

        return new PackInstallMetadata
        {
            InstalledAtUtc = installedAt,
            SourceKind = "",
            Sha256 = "",
            ClipboardAutoStageEnabled = false,
            ManualLogPath = "",
        };
    }

    private static PackInstallMetadata NormalizeMetadata(PackInstallMetadata metadata) =>
        new()
        {
            InstalledAtUtc = metadata.InstalledAtUtc,
            SourceKind = metadata.SourceKind ?? "",
            Sha256 = metadata.Sha256 ?? "",
            ClipboardAutoStageEnabled = metadata.ClipboardAutoStageEnabled,
            ManualLogPath = metadata.ManualLogPath ?? "",
        };

    private static bool TryResolvePackRelativePath(
        string packDirectory,
        string? relativePath,
        out string fullPath,
        out string? error)
    {
        fullPath = "";
        error = null;
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            error = "relative path is empty";
            return false;
        }

        if (relativePath.Contains('\\', StringComparison.Ordinal)
            || relativePath.StartsWith('/')
            || relativePath.Contains(':', StringComparison.Ordinal)
            || relativePath.Contains('\0', StringComparison.Ordinal))
        {
            error = "relative path contains disallowed characters";
            return false;
        }

        string[] segments = relativePath.Split('/');
        foreach (string segment in segments)
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                error = "relative path contains empty or traversal segments";
                return false;
            }

            if (segment.EndsWith('.') || segment.EndsWith(' '))
            {
                error = "relative path segments must not end with a dot or space";
                return false;
            }

            if (GamePackLimits.IsWindowsReservedName(segment))
            {
                error = $"relative path uses reserved Windows device name '{segment}'";
                return false;
            }

            foreach (char ch in segment)
            {
                if (char.IsControl(ch) || ch is '<' or '>' or '"' or '|' or '?' or '*')
                {
                    error = "relative path contains disallowed characters";
                    return false;
                }
            }
        }

        string root = Path.GetFullPath(packDirectory);
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(
            Path.Combine(root, string.Join(Path.DirectorySeparatorChar, segments)));
        if (!candidate.StartsWith(prefix, PathComparison))
        {
            error = "relative path escapes the pack directory";
            return false;
        }

        string current = root;
        foreach (string segment in segments)
        {
            current = Path.Combine(current, segment);
            if (!TryGetIsReparsePoint(current, out bool isReparse) || isReparse)
            {
                error = "path must not traverse symlinks or reparse points";
                return false;
            }

            if (!File.Exists(current) && !Directory.Exists(current))
            {
                break;
            }
        }

        fullPath = candidate;
        return true;
    }

    private static void EnsureNoNestedReparsePoints(string directory, string packId)
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(current).ToList();
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new InvalidOperationException(
                    $"Could not inspect game pack '{packId}' before removal: {ex.Message}",
                    ex);
            }

            foreach (string entry in entries)
            {
                if (!TryGetIsReparsePoint(entry, out bool isReparse) || isReparse)
                {
                    throw new InvalidOperationException(
                        $"Game pack '{packId}' contains a symlink or reparse point and cannot be removed.");
                }

                if (Directory.Exists(entry))
                {
                    pending.Push(entry);
                }
            }
        }
    }

    private static bool TryReadTextFile(
        string path,
        int maxBytes,
        out string text,
        out string? error)
    {
        text = "";
        error = null;
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[8192];
            int total = 0;
            while (true)
            {
                int read = stream.Read(chunk, 0, chunk.Length);
                if (read <= 0)
                {
                    break;
                }

                total += read;
                if (total > maxBytes)
                {
                    error = $"file exceeds {maxBytes} bytes";
                    return false;
                }

                buffer.Write(chunk, 0, read);
            }

            byte[] bytes = buffer.ToArray();
            string decoded = StrictUtf8.GetString(bytes);
            if (decoded.Length > 0 && decoded[0] == '\uFEFF')
            {
                decoded = decoded[1..];
            }

            text = decoded;
            return true;
        }
        catch (DecoderFallbackException)
        {
            error = "file is not valid UTF-8";
            return false;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryGetIsReparsePoint(string path, out bool isReparse)
    {
        isReparse = false;
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            isReparse = (attributes & FileAttributes.ReparsePoint) != 0;
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            return false;
        }
    }

    private bool IsPacksRootBlocked()
    {
        foreach (string path in new[] { _workspaceRoot, _profilesRoot, _packsRoot })
        {
            if (!Directory.Exists(path) && !File.Exists(path))
            {
                continue;
            }

            if (!TryGetIsReparsePoint(path, out bool isReparse) || isReparse)
            {
                return true;
            }
        }

        return false;
    }

    private static void ValidatePackId(string? packId, string paramName)
    {
        if (string.IsNullOrWhiteSpace(packId) || !GamePackLimits.IsValidPackId(packId))
        {
            throw new ArgumentException($"'{packId}' is not a valid game pack id.", paramName);
        }
    }

    private static bool IsFileAccessException(Exception ex) =>
        ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;
}
