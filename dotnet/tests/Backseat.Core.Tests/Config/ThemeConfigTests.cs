using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class ThemeConfigTests
{
    [Fact]
    public void Theme_catalog_exposes_constants_descriptors_and_helpers()
    {
        Assert.Equal("carbon_cobalt", ThemeCatalog.CarbonCobalt);
        Assert.Equal("obsidian_azure", ThemeCatalog.ObsidianAzure);
        Assert.Equal("carbon_cobalt", ThemeCatalog.DefaultTheme);
        Assert.Equal(ThemeCatalog.CarbonCobalt, ThemeCatalog.DefaultTheme);

        Assert.Equal(2, ThemeCatalog.Themes.Count);

        ThemeDescriptor carbon = ThemeCatalog.Themes[0];
        Assert.Equal("carbon_cobalt", carbon.Key);
        Assert.Equal("Carbon & Cobalt", carbon.Label);
        Assert.Equal("Neutral matte charcoal with Studio Cobalt accents", carbon.Subtitle);
        Assert.Equal("#181819", carbon.CanvasHex);
        Assert.Equal("#222224", carbon.SurfaceHex);
        Assert.Equal("#0E67B5", carbon.AccentHex);

        ThemeDescriptor obsidian = ThemeCatalog.Themes[1];
        Assert.Equal("obsidian_azure", obsidian.Key);
        Assert.Equal("Obsidian Azure", obsidian.Label);
        Assert.Equal("Pitch-clean obsidian with warm ivory ink and electric azure", obsidian.Subtitle);
        Assert.Equal("#101217", obsidian.CanvasHex);
        Assert.Equal("#191E28", obsidian.SurfaceHex);
        Assert.Equal("#1C5FD9", obsidian.AccentHex);

        Assert.True(ThemeCatalog.IsKnownTheme("carbon_cobalt"));
        Assert.True(ThemeCatalog.IsKnownTheme(" CARBON_COBALT "));
        Assert.True(ThemeCatalog.IsKnownTheme("Obsidian_Azure"));
        Assert.False(ThemeCatalog.IsKnownTheme(null));
        Assert.False(ThemeCatalog.IsKnownTheme(""));
        Assert.False(ThemeCatalog.IsKnownTheme("   "));
        Assert.False(ThemeCatalog.IsKnownTheme("neon_pink"));

        Assert.Equal(ThemeCatalog.DefaultTheme, ThemeCatalog.NormalizeTheme(null));
        Assert.Equal(ThemeCatalog.DefaultTheme, ThemeCatalog.NormalizeTheme(""));
        Assert.Equal(ThemeCatalog.DefaultTheme, ThemeCatalog.NormalizeTheme("   "));
        Assert.Equal("carbon_cobalt", ThemeCatalog.NormalizeTheme(" Carbon_Cobalt "));
        Assert.Equal("obsidian_azure", ThemeCatalog.NormalizeTheme(" OBSIDIAN_AZURE "));
        Assert.Equal("neon_pink", ThemeCatalog.NormalizeTheme(" NEON_PINK "));

        Assert.Same(carbon, ThemeCatalog.GetDescriptor("carbon_cobalt"));
        Assert.Same(obsidian, ThemeCatalog.GetDescriptor(" OBSIDIAN_AZURE "));
        Assert.Same(carbon, ThemeCatalog.GetDescriptor(null));
        Assert.Same(carbon, ThemeCatalog.GetDescriptor("neon_pink"));
    }

    [Fact]
    public void Loader_defaults_theme_to_carbon_cobalt_when_missing_or_empty()
    {
        using var temp = new TempDirectory();

        string missingPath = temp.WriteFile("missing.toml", "[hotkeys]\nptt_vision = \"F9\"\n");
        Assert.Equal("carbon_cobalt", new ConfigLoader().Load(missingPath).Ui.Theme);

        string emptyUiPath = temp.WriteFile("empty-ui.toml", "[ui]\nspeak_typed_replies = true\n");
        AppConfig emptyUi = new ConfigLoader().Load(emptyUiPath);
        Assert.True(emptyUi.Ui.SpeakTypedReplies);
        Assert.Equal("carbon_cobalt", emptyUi.Ui.Theme);

        string blankThemePath = temp.WriteFile("blank-theme.toml", "[ui]\ntheme = \"   \"\n");
        Assert.Equal("carbon_cobalt", new ConfigLoader().Load(blankThemePath).Ui.Theme);
    }

    [Fact]
    public void Loader_reads_obsidian_azure_and_normalizes_mixed_case()
    {
        using var temp = new TempDirectory();

        string obsidianPath = temp.WriteFile("obsidian.toml", "[ui]\ntheme = \"  Obsidian_Azure  \"\n");
        Assert.Equal("obsidian_azure", new ConfigLoader().Load(obsidianPath).Ui.Theme);

        string carbonPath = temp.WriteFile("carbon.toml", "[ui]\ntheme = \"CARBON_COBALT\"\n");
        Assert.Equal("carbon_cobalt", new ConfigLoader().Load(carbonPath).Ui.Theme);
    }

    [Fact]
    public void Validator_rejects_unknown_theme_with_clear_error()
    {
        var cfg = new AppConfig();
        cfg.Ui.Theme = "neon_pink";

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(cfg));

        Assert.Contains("ui.theme", ex.Message, StringComparison.Ordinal);
        Assert.Contains("neon_pink", ex.Message, StringComparison.Ordinal);
        Assert.Contains("carbon_cobalt", ex.Message, StringComparison.Ordinal);
        Assert.Contains("obsidian_azure", ex.Message, StringComparison.Ordinal);

        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[ui]\ntheme = \"neon_pink\"\n");
        ConfigValidationException loaderEx = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));
        Assert.Contains("carbon_cobalt", loaderEx.Message, StringComparison.Ordinal);
        Assert.Contains("obsidian_azure", loaderEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Patch_theme_hot_reloads_persists_preserves_comments_and_roundtrips()
    {
        using var temp = new TempDirectory();
        const string original =
            "# Top-level UI note\n"
            + "[ui]\n"
            + "# Keep this theme comment\n"
            + "theme = \"carbon_cobalt\" # inline theme note\n"
            + "speak_typed_replies = false # keep typed note\n"
            + "minimize_to_tray = true\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(
            new ConfigPatch { Ui = new UiConfigPatch { Theme = "  Obsidian_Azure  " } });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("obsidian_azure", result.Config.Ui.Theme);
        Assert.Equal("obsidian_azure", cfg.Ui.Theme);
        Assert.Equal("obsidian_azure", service.GetView().Ui.Theme);

        string updated = File.ReadAllText(path);
        Assert.Equal(original.Count(static c => c == '#'), updated.Count(static c => c == '#'));
        Assert.Contains("# Top-level UI note", updated, StringComparison.Ordinal);
        Assert.Contains("# Keep this theme comment", updated, StringComparison.Ordinal);
        Assert.Contains("# keep typed note", updated, StringComparison.Ordinal);
        Assert.Contains("speak_typed_replies = false # keep typed note", updated, StringComparison.Ordinal);
        Assert.Contains("minimize_to_tray = true", updated, StringComparison.Ordinal);
        Assert.Contains("theme = \"obsidian_azure\" # inline theme note", updated, StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("obsidian_azure", reloaded.Ui.Theme);
        Assert.False(reloaded.Ui.SpeakTypedReplies);
        Assert.True(reloaded.Ui.MinimizeToTray);
    }

    [Fact]
    public async Task Patch_theme_creates_ui_section_and_invalid_theme_leaves_state_unchanged()
    {
        using var temp = new TempDirectory();
        const string original = "[hotkeys]\nptt_vision = \"F9\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch { Ui = new UiConfigPatch { Theme = "neon_pink" } }));
        Assert.Contains("carbon_cobalt", ex.Message, StringComparison.Ordinal);
        Assert.Contains("obsidian_azure", ex.Message, StringComparison.Ordinal);
        Assert.Equal("carbon_cobalt", cfg.Ui.Theme);
        Assert.Equal(original, File.ReadAllText(path));

        ConfigPatchResult result = await service.PatchAsync(
            new ConfigPatch { Ui = new UiConfigPatch { Theme = "obsidian_azure" } });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("obsidian_azure", result.Config.Ui.Theme);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("obsidian_azure", reloaded.Ui.Theme);
    }

    [Fact]
    public async Task Defaults_catalog_detects_non_default_theme_and_system_reset_restores_carbon_cobalt()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "# Theme selection\n[ui]\ntheme = \"obsidian_azure\"\nminimize_to_tray = true\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigView modified = service.GetView();
        Assert.Equal("obsidian_azure", modified.Ui.Theme);
        Assert.False(ConfigDefaultsCatalog.IsSystemAndHealthDefault(modified));

        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildSystemAndHealthResetPatch());

        Assert.Equal("carbon_cobalt", reset.Config.Ui.Theme);
        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(reset.Config));
        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(service.GetView()));
        Assert.False(reset.Config.Ui.MinimizeToTray);

        string persisted = File.ReadAllText(path);
        Assert.Contains("theme = \"carbon_cobalt\"", persisted, StringComparison.Ordinal);
        Assert.Contains("# Theme selection", persisted, StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("carbon_cobalt", reloaded.Ui.Theme);
        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(ConfigService.ToView(reloaded)));
    }
}
