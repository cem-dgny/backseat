namespace Backseat.Core.Contracts;

/// <summary>
/// Describes one built-in UI theme. Keys are the stable values persisted in
/// config.toml as <c>[ui].theme</c>.
/// </summary>
public sealed record ThemeDescriptor(
    string Key,
    string Label,
    string Subtitle,
    string CanvasHex,
    string SurfaceHex,
    string AccentHex);

/// <summary>
/// Single source of truth for selectable UI theme keys, defaults, and palette
/// metadata. Carbon and Cobalt remains the default theme.
/// </summary>
public static class ThemeCatalog
{
    public const string CarbonCobalt = "carbon_cobalt";

    public const string ObsidianAzure = "obsidian_azure";

    public const string DefaultTheme = CarbonCobalt;

    public static IReadOnlyList<ThemeDescriptor> Themes { get; } =
    [
        new ThemeDescriptor(
            CarbonCobalt,
            "Carbon & Cobalt",
            "Neutral matte charcoal with Studio Cobalt accents",
            "#181819",
            "#222224",
            "#0E67B5"),
        new ThemeDescriptor(
            ObsidianAzure,
            "Obsidian Azure",
            "Pitch-clean obsidian with warm ivory ink and electric azure",
            "#101217",
            "#191E28",
            "#1C5FD9"),
    ];

    public static bool IsKnownTheme(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        string normalized = key.Trim();
        return string.Equals(normalized, CarbonCobalt, StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, ObsidianAzure, StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeTheme(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return DefaultTheme;
        }

        return key.Trim().ToLowerInvariant();
    }

    public static ThemeDescriptor GetDescriptor(string? key)
    {
        if (IsKnownTheme(key))
        {
            string normalized = key!.Trim().ToLowerInvariant();
            foreach (ThemeDescriptor descriptor in Themes)
            {
                if (string.Equals(descriptor.Key, normalized, StringComparison.Ordinal))
                {
                    return descriptor;
                }
            }
        }

        return Themes[0];
    }
}
