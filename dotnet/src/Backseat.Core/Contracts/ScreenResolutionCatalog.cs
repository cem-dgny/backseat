namespace Backseat.Core.Contracts;

/// <summary>
/// One screenshot resolution preset mapped directly to <c>screen.max_width</c>.
/// Keys are stable identifiers for UI selection; labels and guidance are
/// user-facing strings.
/// </summary>
public sealed record ScreenResolutionPreset(
    string Key,
    string Label,
    int MaxWidth,
    string Guidance);

/// <summary>
/// Single source of truth for screenshot resolution presets, defaults, and
/// validation bounds for <c>screen.max_width</c>. A max width of 0 means
/// Native (capture at monitor resolution with no downscaling).
/// </summary>
public static class ScreenResolutionCatalog
{
    public const int Preset720pMaxWidth = 1280;
    public const int Preset1080pMaxWidth = 1920;
    public const int Preset1440pMaxWidth = 2560;
    public const int NativeMaxWidth = 0;
    public const int DefaultMaxWidth = 1600;
    public const int MinCustomMaxWidth = 320;
    public const int MaxCustomMaxWidth = 15360;

    private static readonly ScreenResolutionPreset[] PresetArray =
    [
        new ScreenResolutionPreset(
            "720p",
            "720p (1280px)",
            Preset720pMaxWidth,
            "Fastest upload and lowest vision tokens; best for general HUD and action questions."),
        new ScreenResolutionPreset(
            "1080p",
            "1080p (1920px)",
            Preset1080pMaxWidth,
            "Balanced detail and speed; reads most UI text and item tooltips cleanly."),
        new ScreenResolutionPreset(
            "1440p",
            "1440p (2560px)",
            Preset1440pMaxWidth,
            "High detail for dense inventories, passives, and small text; slightly slower turns."),
        new ScreenResolutionPreset(
            "native",
            "Native (Monitor)",
            NativeMaxWidth,
            "Full monitor resolution with no downscaling; sharpest fine text, largest upload and slowest turns."),
    ];

    /// <summary>Selectable presets in display order: 720p, 1080p, 1440p, native.</summary>
    public static IReadOnlyList<ScreenResolutionPreset> Presets { get; } =
        Array.AsReadOnly(PresetArray);

    /// <summary>
    /// Returns the preset whose max width matches exactly (1280, 1920, 2560,
    /// or 0), or null for custom widths such as 1600.
    /// </summary>
    public static ScreenResolutionPreset? FindByMaxWidth(int maxWidth)
    {
        foreach (ScreenResolutionPreset preset in PresetArray)
        {
            if (preset.MaxWidth == maxWidth)
            {
                return preset;
            }
        }

        return null;
    }

    /// <summary>Returns the preset for a key (case-insensitive), or null when unknown.</summary>
    public static ScreenResolutionPreset? FindByKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        string trimmed = key.Trim();
        foreach (ScreenResolutionPreset preset in PresetArray)
        {
            if (string.Equals(preset.Key, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return preset;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the preset label when matched, "1600px (Default)" for the
    /// default custom width, otherwise "&lt;width&gt;px (Custom)".
    /// </summary>
    public static string DescribeMaxWidth(int maxWidth)
    {
        ScreenResolutionPreset? preset = FindByMaxWidth(maxWidth);
        if (preset is not null)
        {
            return preset.Label;
        }

        if (maxWidth == DefaultMaxWidth)
        {
            return $"{DefaultMaxWidth}px (Default)";
        }

        return $"{maxWidth}px (Custom)";
    }

    /// <summary>
    /// Returns the preset guidance when matched, or concise plain-English
    /// guidance for custom widths.
    /// </summary>
    public static string GuidanceForMaxWidth(int maxWidth)
    {
        ScreenResolutionPreset? preset = FindByMaxWidth(maxWidth);
        if (preset is not null)
        {
            return preset.Guidance;
        }

        return $"Custom max width ({maxWidth}px). Higher widths keep fine UI text sharp but increase upload size and turn latency.";
    }

    /// <summary>True when the max width is 0 (native) or between 320 and 15360.</summary>
    public static bool IsValidMaxWidth(int maxWidth)
    {
        return maxWidth == NativeMaxWidth
            || (maxWidth >= MinCustomMaxWidth && maxWidth <= MaxCustomMaxWidth);
    }
}
