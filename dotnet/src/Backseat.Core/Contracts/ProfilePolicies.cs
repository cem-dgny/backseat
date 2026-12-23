namespace Backseat.Core.Contracts;

/// <summary>
/// Central policy for which profiles keep durable per-game memory.
/// General Gaming ("general") is a stateless drop-in profile; every named
/// game profile supports memory and the adaptive player interview.
/// </summary>
public static class ProfilePolicies
{
    public const string GeneralKey = "general";

    public static bool IsStateless(string? profileKey) =>
        string.Equals((profileKey ?? string.Empty).Trim(), GeneralKey, StringComparison.OrdinalIgnoreCase);

    public static bool SupportsMemory(string? profileKey) => !IsStateless(profileKey);

    public static bool IsStateless(GameProfile? profile) =>
        profile is null || IsStateless(profile.Key);

    public static bool SupportsMemory(GameProfile? profile) => !IsStateless(profile);
}
