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
        ("BgSidebar", "#111214"),
        ("BgCanvas", "#17181c"),
        ("BgPanel", "#14151a"),
        ("BgCard", "#1f2127"),
        ("BgHover", "#272a32"),
        ("BgActive", "#2e3139"),
        ("BgInset", "#0f1013"),
        ("Divider", "#25272e"),
        ("FillKey", "#12FFFFFF"),
        ("FillTrack", "#363943"),
        ("TextPrimary", "#eceef2"),
        ("TextSecondary", "#b6bbc4"),
        ("TextMuted", "#8c929d"),
        ("Accent", "#5b9cf6"),
        ("AccentHover", "#7db1f8"),
        ("AccentFg", "#0b1220"),
        ("AccentTint", "#245b9cf6"),
        ("StateReady", "#48b86e"),
        ("StateListening", "#f0704f"),
        ("StateThinking", "#e8ad3e"),
        ("StateSpeaking", "#5b9cf6"),
        ("StateStarting", "#9ba2ad"),
        ("StateError", "#f2555d"),
        ("StateErrorBg", "#2b1c20"),
        ("RarityNormal", "#d9dce2"),
        ("RarityMagic", "#8eaaf2"),
        ("RarityRare", "#e7cf6f"),
        ("RarityUnique", "#de8c4c"),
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
    ];

    private static readonly (string Key, double Expected)[] Radii =
    [
        ("RXs", 4),
        ("RSm", 6),
        ("RMd", 8),
        ("RLg", 10),
        ("RXl", 14),
    ];

    private static readonly string[] RequiredIcons =
    [
        "IconMark",
        "IconLive",
        "IconMic",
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
                "QuietButtonStyle",
                "DangerButtonStyle",
                "IconButtonStyle",
                "NavButtonStyle",
                "PillButtonStyle",
                "DarkTextBoxStyle",
                "DarkMultilineTextBoxStyle",
                "DarkComboBoxStyle",
                "DarkToggleSwitchStyle",
                "DarkSliderStyle",
                "DarkScrollViewerStyle",
                "CardBorderStyle",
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
