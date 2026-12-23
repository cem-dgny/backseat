using System.IO;
using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.App.Services;

/// <summary>
/// Profile prompt document adapter: reads and atomically saves
/// <c>prompt_file</c>, syncs the active guide copy, and asks the orchestrator
/// to reload the prompt session.
/// </summary>
public sealed class ProfileDocumentService : IProfileDocumentService
{
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly AppConfig _config;
    private readonly IOrchestrator _orchestrator;
    private readonly GuideStore? _guideStore;
    private readonly string _workspaceRoot;
    private readonly IAtomicFileStore _fileStore;
    private readonly ILogger _logger;

    public ProfileDocumentService(
        AppConfig config,
        IOrchestrator orchestrator,
        GuideStore? guideStore = null,
        string? workspaceRoot = null,
        IAtomicFileStore? fileStore = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(orchestrator);
        _config = config;
        _orchestrator = orchestrator;
        _guideStore = guideStore;
        _workspaceRoot = string.IsNullOrWhiteSpace(workspaceRoot)
            ? DeriveWorkspaceRoot(config)
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        _fileStore = fileStore ?? new AtomicFileStore();
        _logger = logger ?? NullLogger.Instance;
    }

    public string WorkspaceRoot => _workspaceRoot;

    public Task<ProfileDocument> GetAsync(string profileKey)
    {
        if (!_config.Profiles.TryGetValue(profileKey, out GameProfile? profile))
        {
            return Task.FromException<ProfileDocument>(
                new KeyNotFoundException($"Unknown profile: {profileKey}"));
        }

        try
        {
            string? promptPath = ResolvePromptPath(profile, required: false);
            string content = string.Empty;
            if (promptPath is not null && File.Exists(promptPath))
            {
                try
                {
                    content = File.ReadAllText(promptPath, StrictUtf8);
                }
                catch (DecoderFallbackException ex)
                {
                    throw new InvalidOperationException("Could not read profile prompt_file", ex);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    throw new InvalidOperationException("Could not read profile prompt_file", ex);
                }
            }

            return Task.FromResult(new ProfileDocument
            {
                Key = profile.Key,
                DisplayName = profile.DisplayName,
                PromptFile = profile.PromptFile,
                GearFile = profile.GearFile,
                Content = content,
            });
        }
        catch (Exception ex)
        {
            return Task.FromException<ProfileDocument>(ex);
        }
    }

    public async Task SaveAsync(string profileKey, string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!_config.Profiles.TryGetValue(profileKey, out GameProfile? profile))
        {
            throw new KeyNotFoundException($"Unknown profile: {profileKey}");
        }

        string promptPath = ResolvePromptPath(profile, required: true)
            ?? throw new GuideValidationException(GuidePath.PromptNotConfiguredMessage);
        _fileStore.WriteText(promptPath, content);

        if (_guideStore is not null)
        {
            try
            {
                _guideStore.SyncManualPrompt(profileKey, content);
            }
            catch (Exception ex) when (
                ex is GuideException
                    or IOException
                    or UnauthorizedAccessException
                    or NotSupportedException)
            {
                _logger.LogWarning(
                    ex,
                    "Could not sync active guide for profile {Profile}: {Reason}",
                    profileKey,
                    ex.Message);
            }
        }

        await _orchestrator.ReloadProfilePromptAsync(profileKey, content).ConfigureAwait(false);
    }

    public async Task ActivateProfileAsync(string profileKey)
    {
        if (!_config.Profiles.ContainsKey(profileKey))
        {
            throw new KeyNotFoundException($"Unknown profile: {profileKey}");
        }

        await _orchestrator.SwitchProfileToAsync(profileKey).ConfigureAwait(false);
        _config.ActiveProfileKey = profileKey;
    }

    private string? ResolvePromptPath(GameProfile profile, bool required)
    {
        string raw = (profile.PromptFile ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            if (required)
            {
                throw new GuideValidationException(GuidePath.PromptNotConfiguredMessage);
            }

            return null;
        }

        if (!string.IsNullOrWhiteSpace(_workspaceRoot))
        {
            return GuidePath.ConfinePromptPath(_workspaceRoot, raw);
        }

        return Path.IsPathFullyQualified(raw) ? Path.GetFullPath(raw) : Path.GetFullPath(Path.Combine(_workspaceRoot, raw));
    }

    private static string DeriveWorkspaceRoot(AppConfig config)
    {
        foreach (GameProfile profile in config.Profiles.Values)
        {
            string raw = (profile.PromptFile ?? string.Empty).Trim();
            if (raw.Length == 0)
            {
                continue;
            }

            try
            {
                string full = Path.GetFullPath(raw);
                string? directory = Path.GetDirectoryName(full);
                if (string.IsNullOrEmpty(directory))
                {
                    continue;
                }

                if (string.Equals(Path.GetFileName(directory), "profiles", StringComparison.OrdinalIgnoreCase))
                {
                    string? parent = Path.GetDirectoryName(directory);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        return Path.TrimEndingDirectorySeparator(parent);
                    }
                }

                return Path.TrimEndingDirectorySeparator(directory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }
        }

        return string.Empty;
    }
}
