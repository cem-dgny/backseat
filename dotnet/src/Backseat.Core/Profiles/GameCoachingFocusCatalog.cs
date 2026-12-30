using System.Globalization;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Packs;

namespace Backseat.Core.Profiles;

/// <summary>
/// Resolves game-scoped Coaching focus options and custom-instruction
/// placeholders. Focus presets come only from an explicitly defining built-in
/// template or an installed Game Pack; generic, custom, and unlisted games get
/// an empty list so ARPG chips never leak onto unrelated games.
/// </summary>
public static class GameCoachingFocusCatalog
{
    public const string Poe2Placeholder =
        "e.g. Remind me to cap chaos resistance before maps...";

    public const string GenericPlaceholder =
        "e.g. Add a standing coaching reminder for this game...";

    public static IReadOnlyList<string> Resolve(
        string? profileKey,
        string? displayName = null,
        string? memorySchema = null,
        GamePackManifest? packManifest = null)
    {
        if (packManifest?.CoachingFocusOptions is { Count: > 0 } packOptions)
        {
            IReadOnlyList<string> normalizedPack = NormalizeOptions(packOptions);
            if (normalizedPack.Count > 0)
            {
                return normalizedPack;
            }
        }

        ProfileTemplate? template = FindTemplate(profileKey, displayName);
        if (template is not null)
        {
            return template.CoachingFocusOptions.Count == 0
                ? Array.Empty<string>()
                : NormalizeOptions(template.CoachingFocusOptions);
        }

        if (IsPoe2(profileKey, displayName, memorySchema) || IsDiablo4(profileKey, displayName))
        {
            return ProfileTemplateCatalog.ArpgCoachingFocusOptions;
        }

        return Array.Empty<string>();
    }

    public static IReadOnlyList<string> Resolve(
        GameProfile? profile,
        GamePackManifest? packManifest = null)
    {
        if (profile is null)
        {
            return Array.Empty<string>();
        }

        return Resolve(profile.Key, profile.DisplayName, profile.MemorySchema, packManifest);
    }

    public static string BuildCustomInstructionsPlaceholder(
        string? profileKey,
        string? displayName = null,
        string? memorySchema = null)
    {
        if (IsPoe2(profileKey, displayName, memorySchema))
        {
            return Poe2Placeholder;
        }

        string resolvedName = ResolveDisplayName(profileKey, displayName);
        if (string.IsNullOrWhiteSpace(resolvedName)
            || string.Equals(resolvedName, "General Gaming", StringComparison.OrdinalIgnoreCase))
        {
            return GenericPlaceholder;
        }

        return $"e.g. Add a standing coaching reminder for {resolvedName}...";
    }

    public static string ResolveDisplayName(string? profileKey, string? displayName = null)
    {
        string provided = (displayName ?? string.Empty).Trim();
        if (provided.Length > 0)
        {
            return provided;
        }

        string key = (profileKey ?? string.Empty).Trim();
        if (key.Length == 0)
        {
            return string.Empty;
        }

        ProfileTemplate? template = ProfileTemplateCatalog.Find(key);
        if (template is not null && !string.IsNullOrWhiteSpace(template.DefaultDisplayName))
        {
            return template.DefaultDisplayName;
        }

        string spaced = key.Replace('_', ' ').Replace('-', ' ').Trim();
        if (spaced.Length == 0)
        {
            return key;
        }

        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(spaced.ToLowerInvariant());
    }

    public static bool IsPoe2(string? profileKey, string? displayName = null, string? memorySchema = null)
    {
        string key = (profileKey ?? string.Empty).Trim();
        string name = (displayName ?? string.Empty).Trim();
        string schema = (memorySchema ?? string.Empty).Trim();
        return string.Equals(key, "poe2", StringComparison.OrdinalIgnoreCase)
            || string.Equals(schema, "poe2", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Path of Exile 2", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "PoE2", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsDiablo4(string? profileKey, string? displayName = null)
    {
        string key = (profileKey ?? string.Empty).Trim();
        string name = (displayName ?? string.Empty).Trim();
        return string.Equals(key, "diablo4", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "diablo_4", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "d4", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "Diablo 4", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "Diablo IV", StringComparison.OrdinalIgnoreCase);
    }

    private static ProfileTemplate? FindTemplate(string? profileKey, string? displayName)
    {
        ProfileTemplate? byKey = ProfileTemplateCatalog.Find(profileKey);
        if (byKey is not null)
        {
            return byKey;
        }

        string name = (displayName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return null;
        }

        foreach (ProfileTemplate template in ProfileTemplateCatalog.Templates)
        {
            if (string.Equals(template.DefaultDisplayName, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(template.Label, name, StringComparison.OrdinalIgnoreCase))
            {
                return template;
            }
        }

        return null;
    }

    private static IReadOnlyList<string> NormalizeOptions(IEnumerable<string> options)
    {
        var result = new List<string>();
        foreach (string raw in options)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string value = raw.Trim();
            bool duplicate = false;
            foreach (string existing in result)
            {
                if (string.Equals(existing, value, StringComparison.OrdinalIgnoreCase))
                {
                    duplicate = true;
                    break;
                }
            }

            if (!duplicate)
            {
                result.Add(value);
            }
        }

        return result.Count == 0 ? Array.Empty<string>() : result;
    }
}
