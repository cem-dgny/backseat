using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Backseat.App.Tests.Infrastructure;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class ThemeTokenTests
{
    private static readonly (string Key, string Hex)[] ColorTokens =
    [
        // Surfaces (Carbon & Cobalt)
        ("BgFrame", "#0b0b0c"),
        ("BgInset", "#0d0d0e"),
        ("BgSidebar", "#121213"),
        ("BgPanel", "#151516"),
        ("BgCanvas", "#181819"),
        ("BgComposer", "#1f2022"),
        ("BgCard", "#232325"),
        ("BgUserBubble", "#232325"),
        ("BgHover", "#2b2b2e"),
        ("BgActive", "#34353a"),

        // Dividers, rims, and subtle fills
        ("Divider", "#2b2b2e"),
        ("BorderRim", "#3f3f44"),
        ("FillKey", "#13F4F4F5"),
        ("KeyFg", "#b4b6bd"),
        ("FillTrack", "#34353a"),
        ("Scrim", "#80000000"),

        // Typography
        ("TextPrimary", "#f4f4f5"),
        ("TextSecondary", "#c8c9cd"),
        ("TextMuted", "#97989f"),

        // Studio Cobalt CTA + luminous cobalt ink
        ("AccentCta", "#0e67b5"),
        ("AccentCtaHover", "#1474c7"),
        ("AccentCtaPressed", "#0b5394"),
        ("AccentCtaFg", "#ffffff"),
        ("AccentRim", "#2e8ae0"),
        ("Accent", "#58aff8"),
        ("AccentInk", "#58aff8"),
        ("AccentHover", "#7ac1fa"),
        ("AccentFg", "#0b1929"),
        ("AccentTint", "#291476d2"),
        ("AccentBorder", "#4d58aff8"),

        // Semantic copilot states
        ("StateReady", "#4ac487"),
        ("StateListening", "#f27468"),
        ("StateThinking", "#e8be6c"),
        ("StateSpeaking", "#58aff8"),
        ("StateStarting", "#9b9da6"),
        ("StateError", "#f47179"),
        ("StateErrorBg", "#32161a"),
        ("StateErrorHoverBg", "#421d23"),
        ("StateErrorPressedBg", "#261013"),
        ("StateErrorBorder", "#61f47179"),

        // PoE2 rarity tints
        ("RarityNormal", "#e0e1e6"),
        ("RarityMagic", "#85b8ff"),
        ("RarityRare", "#ecd379"),
        ("RarityUnique", "#ea9a5d"),

        // Warm gold semantic pair for Ascendancy accents
        ("AscendancyAccent", "#e8be6c"),
        ("AscendancyTint", "#26e8be6c"),
    ];

    private static readonly (string Key, string Expected)[] FontTokens =
    [
        ("FontUi", "Segoe UI Variable Text, Segoe UI"),
        ("FontDisplay", "Segoe UI Variable Display, Segoe UI"),
        ("FontMono", "Cascadia Mono, Consolas"),
    ];

    private static readonly (string Key, double Expected)[] FontSizes =
    [
        ("FsXs", 12),
        ("FsSm", 13),
        ("FsBase", 14),
        ("FsMd", 15),
        ("FsLg", 16),
        ("FsXl", 20),
    ];

    private static readonly (string Key, double Expected)[] Spacing =
    [
        ("Sp1", 4),
        ("Sp2", 8),
        ("Sp3", 12),
        ("Sp4", 16),
        ("Sp5", 20),
        ("Sp6", 24),
        ("Sp8", 32),
        ("LaneMaxWidth", 780),
        ("PageMaxWidth", 1080),
    ];

    private static readonly (string Key, double Expected)[] Radii =
    [
        ("RXs", 4),
        ("RSm", 6),
        ("RMd", 8),
        ("RLg", 10),
        ("RXl", 14),
        ("R2Xl", 16),
        ("RFull", 999),
    ];

    private static readonly string[] RequiredIcons =
    [
        "IconLive",
        "IconMic",
        "IconMicOff",
        "IconCharacter",
        "IconUser",
        "IconGear",
        "IconShield",
        "IconSkills",
        "IconGem",
        "IconPassives",
        "IconNodes",
        "IconLoadout",
        "IconLayers",
        "IconGuides",
        "IconBook",
        "IconSettings",
        "IconSliders",
        "IconHistory",
        "IconClock",
        "IconCompact",
        "IconFold",
        "IconUndo",
        "IconTrash",
        "IconPlus",
        "IconCheck",
        "IconClose",
        "IconCopy",
        "IconCompare",
        "IconUserPlus",
        "IconSearch",
        "IconRefresh",
        "IconStop",
        "IconWarning",
        "IconAlert",
        "IconInfo",
        "IconChevronLeft",
        "IconChevronRight",
        "IconChevronDown",
        "IconPanelRight",
        "IconFile",
        "IconUpload",
        "IconDownload",
        "IconScreen",
        "IconClipboard",
        "IconEdit",
        "IconPin",
        "IconSwords",
        "IconGamepad",
        "IconSpark",
        "IconSkip",
        "IconSend",
        "IconSpeaker",
        "IconSpeakerMuted",
    ];

    private static readonly double[] AllowedFontSizes = [12, 13, 14, 15, 16, 20];

    private static readonly string[] LegacyColorAllowlistFiles = ["Views/MainWindow.xaml"];

    private static readonly string[] LegacyAllowedColorLiterals = ["#17181c", "#eceef2"];

    [Fact]
    public void App_resources_merge_theme_dictionaries()
    {
        StaTestApplication.RunOnSta(() =>
        {
            var app = Application.Current;
            Assert.NotNull(app);
            IList<ResourceDictionary> merged = app.Resources.MergedDictionaries;
            string[] sources = merged
                .Select(dictionary => dictionary.Source?.OriginalString ?? string.Empty)
                .ToArray();

            Assert.Contains(sources, source => source.EndsWith("Themes/Tokens.xaml", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(sources, source => source.EndsWith("Themes/Icons.xaml", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(sources, source => source.EndsWith("Themes/Controls.xaml", StringComparison.OrdinalIgnoreCase));
        });
    }

    [Fact]
    public void Tokens_match_design_md_color_values_and_brushes()
    {
        StaTestApplication.RunOnSta(() =>
        {
            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");

            foreach ((string key, string hex) in ColorTokens)
            {
                Color expected = (Color)ColorConverter.ConvertFromString(hex)!;
                Color actual = Assert.IsType<Color>(app.FindResource(key));
                Assert.Equal(expected, actual);

                SolidColorBrush brush = Assert.IsType<SolidColorBrush>(app.FindResource(key + "Brush"));
                Assert.Equal(expected, brush.Color);
            }
        });
    }

    [Fact]
    public void Carbon_and_cobalt_tokens_meet_wcag_aa_contrast_ratios()
    {
        StaTestApplication.RunOnSta(() =>
        {
            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");

            Color GetColor(string key) => Assert.IsType<Color>(app.FindResource(key));

            (string Label, string ForegroundKey, string BackgroundKey, double MinimumRatio)[] pairs =
            [
                ("Primary text on canvas", "TextPrimary", "BgCanvas", 12.0),
                ("Primary text on card", "TextPrimary", "BgCard", 12.0),
                ("Primary text on composer", "TextPrimary", "BgComposer", 12.0),
                ("Primary text on user bubble", "TextPrimary", "BgUserBubble", 12.0),
                ("Secondary text on canvas", "TextSecondary", "BgCanvas", 7.0),
                ("Secondary text on card", "TextSecondary", "BgCard", 7.0),
                ("Muted text on canvas", "TextMuted", "BgCanvas", 4.5),
                ("Muted text on card", "TextMuted", "BgCard", 4.5),
                ("Muted text on composer", "TextMuted", "BgComposer", 4.5),
                ("White ink on Studio Cobalt CTA", "AccentCtaFg", "AccentCta", 4.5),
                ("White ink on Studio Cobalt CTA hover", "AccentCtaFg", "AccentCtaHover", 4.5),
                ("White ink on Studio Cobalt CTA pressed", "AccentCtaFg", "AccentCtaPressed", 4.5),
                ("Cobalt ink on canvas", "AccentInk", "BgCanvas", 4.5),
                ("Cobalt ink on card", "AccentInk", "BgCard", 4.5),
                ("Cobalt ink on sidebar", "AccentInk", "BgSidebar", 4.5),
                ("Legacy AccentFg on Accent", "AccentFg", "Accent", 4.5),
                ("Ready state on canvas", "StateReady", "BgCanvas", 4.5),
                ("Ready state on card", "StateReady", "BgCard", 4.5),
                ("Listening state on canvas", "StateListening", "BgCanvas", 4.5),
                ("Thinking state on canvas", "StateThinking", "BgCanvas", 4.5),
                ("Speaking state on canvas", "StateSpeaking", "BgCanvas", 4.5),
                ("Starting state on canvas", "StateStarting", "BgCanvas", 4.5),
                ("Error state on canvas", "StateError", "BgCanvas", 4.5),
                ("Error state on error surface", "StateError", "StateErrorBg", 4.5),
                ("Error state on error hover surface", "StateError", "StateErrorHoverBg", 4.5),
                ("Error state on card", "StateError", "BgCard", 4.5),
                ("Keycap ink on sidebar", "KeyFg", "BgSidebar", 4.5),
                ("Rarity normal on card", "RarityNormal", "BgCard", 4.5),
                ("Rarity magic on card", "RarityMagic", "BgCard", 4.5),
                ("Rarity rare on card", "RarityRare", "BgCard", 4.5),
                ("Rarity unique on card", "RarityUnique", "BgCard", 4.5),
            ];

            foreach ((string label, string fgKey, string bgKey, double minimum) in pairs)
            {
                double ratio = ComputeContrastRatio(GetColor(fgKey), GetColor(bgKey));
                Assert.True(
                    ratio >= minimum,
                    $"{label} ({fgKey} on {bgKey}) contrast ratio {ratio:F2}:1 is below {minimum:F1}:1.");
            }
        });
    }

    [Fact]
    public void Primary_button_style_uses_studio_cobalt_cta_tokens()
    {
        StaTestApplication.RunOnSta(() =>
        {
            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");
            Style style = Assert.IsType<Style>(app.FindResource("PrimaryButtonStyle"));
            var setters = style.Setters.OfType<Setter>().ToDictionary(setter => setter.Property, setter => setter.Value);

            Assert.Same(app.FindResource("AccentCtaBrush"), setters[Control.BackgroundProperty]);
            Assert.Same(app.FindResource("AccentCtaFgBrush"), setters[Control.ForegroundProperty]);
            Assert.Same(app.FindResource("AccentRimBrush"), setters[Control.BorderBrushProperty]);
        });
    }

    [Fact]
    public void Tokens_match_design_md_typography_spacing_radii_and_shadow()
    {
        StaTestApplication.RunOnSta(() =>
        {
            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");

            foreach ((string key, string expected) in FontTokens)
            {
                FontFamily family = Assert.IsType<FontFamily>(app.FindResource(key));
                Assert.Equal(expected, family.Source);
            }

            foreach ((string key, double expected) in FontSizes)
            {
                Assert.Equal(expected, Assert.IsType<double>(app.FindResource(key)));
            }

            foreach ((string key, double expected) in Spacing)
            {
                Assert.Equal(expected, Assert.IsType<double>(app.FindResource(key)));
            }

            foreach ((string key, double expected) in Radii)
            {
                var radius = Assert.IsType<CornerRadius>(app.FindResource(key));
                Assert.Equal(expected, radius.TopLeft);
                Assert.Equal(expected, radius.TopRight);
                Assert.Equal(expected, radius.BottomRight);
                Assert.Equal(expected, radius.BottomLeft);
            }

            var userBubbleRadius = Assert.IsType<CornerRadius>(app.FindResource("RUserBubble"));
            Assert.Equal(new CornerRadius(16, 16, 5, 16), userBubbleRadius);

            DropShadowEffect shadow = Assert.IsType<DropShadowEffect>(app.FindResource("ShadowPop"));
            Assert.Equal(Colors.Black, shadow.Color);
            Assert.Equal(0.5, shadow.Opacity, 3);
            Assert.Equal(32, shadow.BlurRadius);
            Assert.Equal(12, shadow.ShadowDepth);
            Assert.Equal(270, shadow.Direction);
            Assert.Equal(RenderingBias.Performance, shadow.RenderingBias);
        });
    }

    [Fact]
    public void Icons_define_geometry_for_every_required_glyph()
    {
        StaTestApplication.RunOnSta(() =>
        {
            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");

            foreach (string key in RequiredIcons)
            {
                Geometry geometry = Assert.IsAssignableFrom<Geometry>(app.FindResource(key));
                Assert.False(geometry.Bounds.IsEmpty, $"{key} has empty bounds.");
            }

            double stroke = Assert.IsType<double>(app.FindResource("IconStrokeThickness"));
            Assert.InRange(stroke, 1.6, 1.75);
        });
    }

    [Fact]
    public void Controls_expose_required_style_resources()
    {
        StaTestApplication.RunOnSta(() =>
        {
            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");

            string[] styles =
            [
                "PrimaryButtonStyle",
                "SecondaryButtonStyle",
                "QuietButtonStyle",
                "DangerButtonStyle",
                "IconButtonStyle",
                "NavButtonStyle",
                "PillButtonStyle",
                "ComposerToolButtonStyle",
                "SegmentedTabContainerStyle",
                "SegmentedTabRadioButtonStyle",
                "DarkTextBoxStyle",
                "DarkMultilineTextBoxStyle",
                "DarkComboBoxStyle",
                "DarkToggleSwitchStyle",
                "DarkSliderStyle",
                "DarkScrollViewerStyle",
                "CardBorderStyle",
                "ElevatedCardBorderStyle",
                "FloatingComposerBorderStyle",
                "UserBubbleBorderStyle",
                "InsetWellStyle",
                "ViewHeaderBorderStyle",
                "FocusRingStyle",
                "DarkContextMenuStyle",
                "DarkMenuPopupBorderStyle",
                "DarkMenuItemStyle",
                "DarkMenuSeparatorStyle",
            ];

            foreach (string key in styles)
            {
                Assert.IsType<Style>(app.FindResource(key));
            }
        });
    }

    [Fact]
    public void Implicit_tooltip_style_uses_locked_design_tokens()
    {
        StaTestApplication.RunOnSta(() =>
        {
            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");
            Style style = Assert.IsType<Style>(app.FindResource(typeof(ToolTip)));
            Assert.Equal(typeof(ToolTip), style.TargetType);
            var setters = style.Setters.OfType<Setter>().ToDictionary(setter => setter.Property, setter => setter.Value);
            Assert.Same(app.FindResource("FontUi"), setters[Control.FontFamilyProperty]);
            Assert.Equal((double)app.FindResource("FsSm"), setters[Control.FontSizeProperty]);
            Assert.Same(app.FindResource("TextPrimaryBrush"), setters[Control.ForegroundProperty]);
            Assert.Same(app.FindResource("BgCardBrush"), setters[Control.BackgroundProperty]);
            Assert.Same(app.FindResource("DividerBrush"), setters[Control.BorderBrushProperty]);
            Assert.Equal(new Thickness(1), setters[Control.BorderThicknessProperty]);
            Assert.Equal((Thickness)app.FindResource("PadControlSm"), setters[Control.PaddingProperty]);
            Assert.NotNull(setters[Control.TemplateProperty]);
        });
    }

    [Fact]
    public void Xaml_files_enforce_anti_slop_rules()
    {
        string appDir = FindAppProjectDirectory();
        string[] xamlFiles = Directory
            .EnumerateFiles(appDir, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.NotEmpty(xamlFiles);

        var violations = new List<string>();
        Regex colorLiteral = new(
            @"#[0-9A-Fa-f]{3,8}(?![0-9A-Fa-f])|rgba?\s*\(",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        Regex fontSizeAttribute = new(
            @"FontSize\s*=\s*""([^""]+)""",
            RegexOptions.Compiled);
        Regex fontSizeSetter = new(
            @"Property\s*=\s*""FontSize""\s+Value\s*=\s*""([^""]+)""",
            RegexOptions.Compiled | RegexOptions.Singleline);
        Regex emoji = new(
            @"[\u2600-\u27BF]|[\uD83C-\uD83E][\uDC00-\uDFFF]",
            RegexOptions.Compiled);

        foreach (string file in xamlFiles)
        {
            string relative = Path.GetRelativePath(appDir, file).Replace('\\', '/');
            string content = File.ReadAllText(file);
            bool isTokens = string.Equals(relative, "Themes/Tokens.xaml", StringComparison.OrdinalIgnoreCase);

            if (content.Contains("LinearGradientBrush", StringComparison.Ordinal)
                || content.Contains("RadialGradientBrush", StringComparison.Ordinal))
            {
                violations.Add($"{relative}: gradient brush is banned.");
            }

            if (content.Contains("BlurEffect", StringComparison.Ordinal))
            {
                violations.Add($"{relative}: BlurEffect is banned.");
            }

            if (!isTokens && content.Contains("DropShadowEffect", StringComparison.Ordinal))
            {
                violations.Add($"{relative}: DropShadowEffect is only allowed for ShadowPop.");
            }

            if (emoji.IsMatch(content))
            {
                violations.Add($"{relative}: emoji characters are banned as icons.");
            }

            foreach (string rawValue in ExtractFontSizes(content, fontSizeAttribute, fontSizeSetter))
            {
                if (rawValue.StartsWith('{'))
                {
                    continue;
                }

                if (!double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double size)
                    || !AllowedFontSizes.Contains(size))
                {
                    violations.Add($"{relative}: FontSize '{rawValue}' is outside the 6-step type scale.");
                }
            }

            if (isTokens)
            {
                continue;
            }

            foreach (Match match in colorLiteral.Matches(content))
            {
                string literal = match.Value;
                bool allowedLegacy = LegacyColorAllowlistFiles.Contains(relative, StringComparer.OrdinalIgnoreCase)
                    && LegacyAllowedColorLiterals.Contains(literal, StringComparer.OrdinalIgnoreCase);
                if (!allowedLegacy)
                {
                    violations.Add($"{relative}: color literal '{literal}' must live in Themes/Tokens.xaml.");
                }
            }
        }

        Assert.Empty(violations);
    }

    private static double ComputeContrastRatio(Color foreground, Color background)
    {
        double l1 = RelativeLuminance(foreground);
        double l2 = RelativeLuminance(background);
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(Color color)
    {
        static double Linearize(byte channel)
        {
            double srgb = channel / 255.0;
            return srgb <= 0.03928
                ? srgb / 12.92
                : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linearize(color.R))
            + (0.7152 * Linearize(color.G))
            + (0.0722 * Linearize(color.B));
    }

    private static IEnumerable<string> ExtractFontSizes(string content, Regex attribute, Regex setter)
    {
        foreach (Match match in attribute.Matches(content))
        {
            yield return match.Groups[1].Value;
        }

        foreach (Match match in setter.Matches(content))
        {
            yield return match.Groups[1].Value;
        }
    }

    private static string FindAppProjectDirectory()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(directory.FullName, "src", "Backseat.App");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(directory.FullName, "Backseat.sln")))
            {
                return candidate;
            }

            string dotnetCandidate = Path.Combine(directory.FullName, "dotnet", "src", "Backseat.App");
            if (Directory.Exists(dotnetCandidate))
            {
                return dotnetCandidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException($"Could not locate Backseat.App from {AppContext.BaseDirectory}.");
    }
}
