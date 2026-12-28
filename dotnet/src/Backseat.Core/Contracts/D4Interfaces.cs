using Backseat.Core.Guides;
using Backseat.Core.Poe2;

namespace Backseat.Core.Contracts;

public interface IBuildStageMatcher
{
    ActiveBuildStageInfo? Match(string? markdown, ClientLogState? live);
}

public interface IGearDiffCalculator
{
    GearComparisonResult? Compare(ParsedPoe2Item? candidate, IReadOnlyList<GearSlotInfo>? equippedSlots);
}

public interface IProfileConfigStore
{
    AppConfig Config { get; }

    string ConfigPath { get; }

    Task AddProfileAsync(GameProfile profile, CancellationToken ct = default);

    Task UpdateProfileDisplayNameAsync(string key, string displayName, CancellationToken ct = default);

    Task RemoveProfileAsync(string key, string nextActiveKey, CancellationToken ct = default);
}

public interface IProfileManager
{
    IReadOnlyList<ProfileTemplate> Templates { get; }

    IReadOnlyList<ProfileRecord> List();

    /// <summary>Auto-generates a valid, unique, 32-char-max lowercase key from a display name.</summary>
    string SuggestKey(string? displayName);

    /// <summary>Returns null when valid and unused (ignoring ignoreExistingKey), else a user-facing message.</summary>
    string? ValidateKey(string? key, string? ignoreExistingKey = null);

    Task<ProfilePromptSnapshot> ReadPromptAsync(string key, CancellationToken ct = default);

    Task<ProfileRecord> CreateAsync(ProfileCreateRequest request, CancellationToken ct = default);

    /// <summary>
    /// One-step Quick Add Game: validates the trimmed game name, derives a unique
    /// lowercase URL/file-safe slug key, writes a game-aware default prompt, and
    /// initializes the per-game memory workspace for the new named game profile.
    /// </summary>
    Task<ProfileRecord> CreateQuickGameProfileAsync(
        string gameName,
        bool activate = true,
        CancellationToken ct = default) =>
        Task.FromException<ProfileRecord>(
            new NotSupportedException("Quick Add Game is not supported by this profile manager."));

    /// <summary>
    /// Creates an editable profile from an installed Game Pack, copying the
    /// upstream prompt into <c>profiles/&lt;key&gt;.md</c> and linking
    /// <c>pack_id</c> in config.
    /// </summary>
    Task<ProfileRecord> CreateFromPackAsync(
        string packId,
        string? profileKey = null,
        string? displayName = null,
        CancellationToken ct = default) =>
        Task.FromException<ProfileRecord>(
            new NotSupportedException("Game Pack profile creation is not supported by this profile manager."));

    Task<ProfileRecord> DuplicateAsync(ProfileDuplicateRequest request, CancellationToken ct = default);

    Task<ProfileRecord> UpdateAsync(string key, ProfileUpdateRequest request, CancellationToken ct = default);

    Task<ProfileDeleteResult> DeleteAsync(string key, CancellationToken ct = default);
}
