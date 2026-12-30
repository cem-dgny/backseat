using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Backseat.Core.Contracts;

namespace Backseat.App.Themes;

/// <summary>
/// Observable color map backing live <see cref="SolidColorBrush"/> bindings in
/// <c>Themes/Tokens.xaml</c>. Because every theme brush carries a OneWay binding
/// to this object, WPF reports <c>CanFreeze == false</c> and <c>Style.Seal()</c>
/// cannot freeze the brush. Updating this object mutates every brush instance
/// in-place across the entire running app with zero restarts and zero broken
/// <c>{StaticResource}</c> references.
/// </summary>
public sealed class ThemePaletteState : INotifyPropertyChanged
{
    private IReadOnlyDictionary<string, Color> _colors;

    internal ThemePaletteState(IReadOnlyDictionary<string, Color> initialColors)
    {
        ArgumentNullException.ThrowIfNull(initialColors);
        _colors = initialColors;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Color this[string key] =>
        _colors.TryGetValue(key, out Color color) ? color : Colors.Transparent;

    internal void Apply(IReadOnlyDictionary<string, Color> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        _colors = colors;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }
}

/// <summary>
/// Applies built-in Backseat color themes to a WPF <see cref="ResourceDictionary"/>
/// instantaneously without restarting the app. Matching <see cref="SolidColorBrush"/>
/// instances keep their object identity and update in-place via OneWay binding to
/// <see cref="ThemePaletteState"/> so every control bound via <c>{StaticResource}</c>
/// and every sealed <see cref="Style"/> updates immediately.
/// </summary>
public static class ThemePaletteService
{
    private static readonly IReadOnlyDictionary<string, Color> CarbonCobaltPalette =
        new ReadOnlyDictionary<string, Color>(new Dictionary<string, Color>(StringComparer.Ordinal)
        {
            // Surfaces (Carbon & Cobalt, DESIGN.md locked values)
            ["BgFrame"] = Parse("#0b0b0c"),
            ["BgInset"] = Parse("#0d0d0e"),
            ["BgSidebar"] = Parse("#121213"),
            ["BgPanel"] = Parse("#151516"),
            ["BgCanvas"] = Parse("#181819"),
            ["BgComposer"] = Parse("#1f2022"),
            ["BgCard"] = Parse("#232325"),
            ["BgUserBubble"] = Parse("#232325"),
            ["BgHover"] = Parse("#2b2b2e"),
            ["BgActive"] = Parse("#34353a"),

            // Dividers, hairline rims, and subtle fills
            ["Divider"] = Parse("#2b2b2e"),
            ["BorderRim"] = Parse("#3f3f44"),
            ["FillKey"] = Parse("#13F4F4F5"),
            ["KeyFg"] = Parse("#b4b6bd"),
            ["FillTrack"] = Parse("#34353a"),
            ["Scrim"] = Parse("#80000000"),

            // Typography colors
            ["TextPrimary"] = Parse("#f4f4f5"),
            ["TextSecondary"] = Parse("#c8c9cd"),
            ["TextMuted"] = Parse("#97989f"),

            // Studio Cobalt brand accent
            ["AccentCta"] = Parse("#0e67b5"),
            ["AccentCtaHover"] = Parse("#1474c7"),
            ["AccentCtaPressed"] = Parse("#0b5394"),
            ["AccentCtaFg"] = Parse("#ffffff"),
            ["AccentRim"] = Parse("#2e8ae0"),
            ["Accent"] = Parse("#58aff8"),
            ["AccentInk"] = Parse("#58aff8"),
            ["AccentHover"] = Parse("#7ac1fa"),
            ["AccentFg"] = Parse("#0b1929"),
            ["AccentTint"] = Parse("#291476d2"),
            ["AccentBorder"] = Parse("#4d58aff8"),

            // Semantic copilot states
            ["StateReady"] = Parse("#4ac487"),
            ["StateListening"] = Parse("#f27468"),
            ["StateThinking"] = Parse("#e8be6c"),
            ["StateSpeaking"] = Parse("#58aff8"),
            ["StateStarting"] = Parse("#9b9da6"),
            ["StateError"] = Parse("#f47179"),
            ["StateErrorBg"] = Parse("#32161a"),
            ["StateErrorHoverBg"] = Parse("#421d23"),
            ["StateErrorPressedBg"] = Parse("#261013"),
            ["StateErrorBorder"] = Parse("#61f47179"),

            // PoE2 rarity tints
            ["RarityNormal"] = Parse("#e0e1e6"),
            ["RarityMagic"] = Parse("#85b8ff"),
            ["RarityRare"] = Parse("#ecd379"),
            ["RarityUnique"] = Parse("#ea9a5d"),

            // Muted dark-mode rarity and flask accent tints for paper-doll bars and slot icons
            ["RarityNormalAccent"] = Parse("#6e7a8d"),
            ["RarityMagicAccent"] = Parse("#5c92f0"),
            ["RarityRareAccent"] = Parse("#cca654"),
            ["RarityUniqueAccent"] = Parse("#cf7d46"),
            ["FlaskLife"] = Parse("#d95353"),
            ["FlaskMana"] = Parse("#4b8bf5"),

            // Warm gold semantic pair for Ascendancy accents
            ["AscendancyAccent"] = Parse("#e8be6c"),
            ["AscendancyTint"] = Parse("#26e8be6c"),
        });

    private static readonly IReadOnlyDictionary<string, Color> ObsidianAzurePalette =
        new ReadOnlyDictionary<string, Color>(new Dictionary<string, Color>(StringComparer.Ordinal)
        {
            // Surfaces (Obsidian Azure, exact Round 3 HTML palette)
            ["BgFrame"] = Parse("#050608"),
            ["BgInset"] = Parse("#07080a"),
            ["BgSidebar"] = Parse("#0a0b0e"),
            ["BgPanel"] = Parse("#0d0f13"),
            ["BgCanvas"] = Parse("#101217"),
            ["BgComposer"] = Parse("#171b22"),
            ["BgCard"] = Parse("#1b2029"),
            ["BgUserBubble"] = Parse("#1b2029"),
            ["BgHover"] = Parse("#242a36"),
            ["BgActive"] = Parse("#2d3544"),

            // Dividers, hairline rims, and subtle fills
            ["Divider"] = Parse("#262c37"),
            ["BorderRim"] = Parse("#3e4656"),
            ["FillKey"] = Parse("#14F6F4EF"),
            ["KeyFg"] = Parse("#d5d2c9"),
            ["FillTrack"] = Parse("#2f3645"),
            ["Scrim"] = Parse("#80000000"),

            // Typography colors (warm ivory primary ink)
            ["TextPrimary"] = Parse("#f6f4ef"),
            ["TextSecondary"] = Parse("#cacdd5"),
            ["TextMuted"] = Parse("#989fae"),

            // Electric studio azure brand accent
            ["AccentCta"] = Parse("#1c5fd9"),
            ["AccentCtaHover"] = Parse("#256be8"),
            ["AccentCtaPressed"] = Parse("#164cb0"),
            ["AccentCtaFg"] = Parse("#ffffff"),
            ["AccentRim"] = Parse("#4b89f8"),
            ["Accent"] = Parse("#6db0ff"),
            ["AccentInk"] = Parse("#6db0ff"),
            ["AccentHover"] = Parse("#8fc2ff"),
            ["AccentFg"] = Parse("#0a1728"),
            ["AccentTint"] = Parse("#29256be8"),
            ["AccentBorder"] = Parse("#526db0ff"),

            // Semantic copilot states
            ["StateReady"] = Parse("#48c990"),
            ["StateListening"] = Parse("#f5756c"),
            ["StateThinking"] = Parse("#edd07c"),
            ["StateSpeaking"] = Parse("#6db0ff"),
            ["StateStarting"] = Parse("#989fae"),
            ["StateError"] = Parse("#f67079"),
            ["StateErrorBg"] = Parse("#32151b"),
            ["StateErrorHoverBg"] = Parse("#421c24"),
            ["StateErrorPressedBg"] = Parse("#261014"),
            ["StateErrorBorder"] = Parse("#61f67079"),

            // PoE2 rarity tints
            ["RarityNormal"] = Parse("#eae7df"),
            ["RarityMagic"] = Parse("#8abaff"),
            ["RarityRare"] = Parse("#efd67e"),
            ["RarityUnique"] = Parse("#ed9e60"),

            // Muted dark-mode rarity and flask accent tints for paper-doll bars and slot icons
            ["RarityNormalAccent"] = Parse("#748196"),
            ["RarityMagicAccent"] = Parse("#6399f5"),
            ["RarityRareAccent"] = Parse("#d1ab59"),
            ["RarityUniqueAccent"] = Parse("#d4824b"),
            ["FlaskLife"] = Parse("#de5b5b"),
            ["FlaskMana"] = Parse("#5694f7"),

            // Warm gold semantic pair for Ascendancy accents
            ["AscendancyAccent"] = Parse("#efd08a"),
            ["AscendancyTint"] = Parse("#26efd08a"),
        });

    private static readonly ConditionalWeakTable<ResourceDictionary, ThemePaletteState> ScopedStates = new();

    /// <summary>
    /// Shared observable palette bound by <c>Themes/Tokens.xaml</c> brushes in the running app.
    /// Defaults to Carbon & Cobalt.
    /// </summary>
    public static ThemePaletteState Palette { get; } = new(CarbonCobaltPalette);

    public static string CurrentThemeKey { get; private set; } = ThemeCatalog.DefaultTheme;

    /// <summary>
    /// Returns the complete <see cref="Color"/> token map for the given theme key,
    /// falling back to <see cref="ThemeCatalog.DefaultTheme"/> when unknown or blank.
    /// </summary>
    public static IReadOnlyDictionary<string, Color> GetPaletteColors(string? themeKey)
    {
        string normalized = ResolveKnownTheme(themeKey);
        return string.Equals(normalized, ThemeCatalog.ObsidianAzure, StringComparison.Ordinal)
            ? ObsidianAzurePalette
            : CarbonCobaltPalette;
    }

    /// <summary>
    /// Applies the specified theme to <paramref name="resources"/> (or
    /// <see cref="Application.Current"/>'s resources when null), updating
    /// <see cref="Color"/> entries and updating unfrozen
    /// <see cref="SolidColorBrush"/> instances in-place.
    /// </summary>
    public static string ApplyTheme(string? themeKey, ResourceDictionary? resources = null)
    {
        string canonical = ResolveKnownTheme(themeKey);
        IReadOnlyDictionary<string, Color> palette = GetPaletteColors(canonical);

        if (resources is not null)
        {
            Application? currentApp = Application.Current;
            bool isAppResources = currentApp is not null && ReferenceEquals(resources, currentApp.Resources);
            if (isAppResources)
            {
                ApplyToApplicationResources(resources, palette, canonical);
            }
            else
            {
                ThemePaletteState scopedState = ScopedStates.GetValue(
                    resources,
                    static _ => new ThemePaletteState(CarbonCobaltPalette));
                scopedState.Apply(palette);
                ApplyToDictionary(resources, palette, scopedState, rebindBrushes: true);
                CurrentThemeKey = canonical;
            }

            return canonical;
        }

        Application? app = Application.Current;
        if (app is null)
        {
            Palette.Apply(palette);
            CurrentThemeKey = canonical;
            return canonical;
        }

        if (app.Dispatcher is not null && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(() => ApplyToApplicationResources(app.Resources, palette, canonical));
            return canonical;
        }

        ApplyToApplicationResources(app.Resources, palette, canonical);
        return canonical;
    }

    private static void ApplyToApplicationResources(
        ResourceDictionary appResources,
        IReadOnlyDictionary<string, Color> palette,
        string canonical)
    {
        Palette.Apply(palette);
        ApplyToDictionary(appResources, palette, Palette, rebindBrushes: false);
        CurrentThemeKey = canonical;
    }

    private static string ResolveKnownTheme(string? themeKey)
    {
        string normalized = ThemeCatalog.NormalizeTheme(themeKey);
        return ThemeCatalog.IsKnownTheme(normalized)
            ? normalized
            : ThemeCatalog.DefaultTheme;
    }

    private static void ApplyToDictionary(
        ResourceDictionary dictionary,
        IReadOnlyDictionary<string, Color> palette,
        ThemePaletteState state,
        bool rebindBrushes)
    {
        foreach (ResourceDictionary merged in dictionary.MergedDictionaries)
        {
            ApplyToDictionary(merged, palette, state, rebindBrushes);
        }

        var localColorKeys = new List<string>();
        var localBrushKeys = new List<string>();
        foreach (object key in dictionary.Keys)
        {
            if (key is not string stringKey)
            {
                continue;
            }

            if (palette.ContainsKey(stringKey))
            {
                localColorKeys.Add(stringKey);
            }
            else if (stringKey.EndsWith("Brush", StringComparison.Ordinal)
                && palette.ContainsKey(stringKey[..^5]))
            {
                localBrushKeys.Add(stringKey);
            }
        }

        foreach (string colorKey in localColorKeys)
        {
            if (dictionary[colorKey] is Color)
            {
                dictionary[colorKey] = palette[colorKey];
            }
        }

        foreach (string brushKey in localBrushKeys)
        {
            string colorKey = brushKey[..^5];
            Color color = palette[colorKey];
            if (dictionary[brushKey] is not SolidColorBrush brush)
            {
                continue;
            }

            if (brush.IsFrozen)
            {
                // Safety fallback for any externally frozen brush instance.
                var replacement = new SolidColorBrush(color);
                BindBrushColor(replacement, colorKey, state);
                dictionary[brushKey] = replacement;
                continue;
            }

            if (rebindBrushes)
            {
                BindingBase? existing = BindingOperations.GetBindingBase(brush, SolidColorBrush.ColorProperty);
                if (existing is not Binding b || !ReferenceEquals(b.Source, state))
                {
                    BindBrushColor(brush, colorKey, state);
                }
            }
            else if (BindingOperations.GetBindingBase(brush, SolidColorBrush.ColorProperty) is null)
            {
                brush.Color = color;
            }
        }
    }

    private static void BindBrushColor(
        SolidColorBrush brush,
        string colorKey,
        ThemePaletteState state)
    {
        BindingOperations.SetBinding(
            brush,
            SolidColorBrush.ColorProperty,
            new Binding($"[{colorKey}]")
            {
                Source = state,
                Mode = BindingMode.OneWay,
            });
    }

    private static Color Parse(string hex) =>
        (Color)ColorConverter.ConvertFromString(hex)!;
}
