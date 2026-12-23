using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class ScreenResolutionConfigTests
{
    [Fact]
    public void Catalog_constants_presets_and_labels_match_spec()
    {
        Assert.Equal(1280, ScreenResolutionCatalog.Preset720pMaxWidth);
        Assert.Equal(1920, ScreenResolutionCatalog.Preset1080pMaxWidth);
        Assert.Equal(2560, ScreenResolutionCatalog.Preset1440pMaxWidth);
        Assert.Equal(0, ScreenResolutionCatalog.NativeMaxWidth);
        Assert.Equal(1600, ScreenResolutionCatalog.DefaultMaxWidth);
        Assert.Equal(320, ScreenResolutionCatalog.MinCustomMaxWidth);
        Assert.Equal(15360, ScreenResolutionCatalog.MaxCustomMaxWidth);

        IReadOnlyList<ScreenResolutionPreset> presets = ScreenResolutionCatalog.Presets;
        Assert.Equal(4, presets.Count);
        Assert.Equal(["720p", "1080p", "1440p", "native"], presets.Select(static p => p.Key).ToArray());
        Assert.Equal([1280, 1920, 2560, 0], presets.Select(static p => p.MaxWidth).ToArray());

        Assert.Equal("720p (1280px)", presets[0].Label);
        Assert.Equal(
            "Fastest upload and lowest vision tokens; best for general HUD and action questions.",
            presets[0].Guidance);
        Assert.Equal("1080p (1920px)", presets[1].Label);
        Assert.Equal(
            "Balanced detail and speed; reads most UI text and item tooltips cleanly.",
            presets[1].Guidance);
        Assert.Equal("1440p (2560px)", presets[2].Label);
        Assert.Equal(
            "High detail for dense inventories, passives, and small text; slightly slower turns.",
            presets[2].Guidance);
        Assert.Equal("Native (Monitor)", presets[3].Label);
        Assert.Equal(
            "Full monitor resolution with no downscaling; sharpest fine text, largest upload and slowest turns.",
            presets[3].Guidance);

        Assert.Same(presets[0], ScreenResolutionCatalog.FindByMaxWidth(1280));
        Assert.Same(presets[1], ScreenResolutionCatalog.FindByMaxWidth(1920));
        Assert.Same(presets[2], ScreenResolutionCatalog.FindByMaxWidth(2560));
        Assert.Same(presets[3], ScreenResolutionCatalog.FindByMaxWidth(0));
        Assert.Null(ScreenResolutionCatalog.FindByMaxWidth(1600));
        Assert.Null(ScreenResolutionCatalog.FindByMaxWidth(200));
        Assert.Null(ScreenResolutionCatalog.FindByMaxWidth(-10));
    }

    [Fact]
    public void Catalog_finds_presets_by_key_case_insensitively()
    {
        Assert.Equal("720p", ScreenResolutionCatalog.FindByKey("720p")?.Key);
        Assert.Equal("1080p", ScreenResolutionCatalog.FindByKey("1080P")?.Key);
        Assert.Equal("1440p", ScreenResolutionCatalog.FindByKey(" 1440p ")?.Key);
        Assert.Equal("native", ScreenResolutionCatalog.FindByKey("NATIVE")?.Key);
        Assert.Null(ScreenResolutionCatalog.FindByKey(null));
        Assert.Null(ScreenResolutionCatalog.FindByKey(""));
        Assert.Null(ScreenResolutionCatalog.FindByKey("   "));
        Assert.Null(ScreenResolutionCatalog.FindByKey("4k"));
    }

    [Fact]
    public void Catalog_describes_widths_and_returns_guidance()
    {
        Assert.Equal("720p (1280px)", ScreenResolutionCatalog.DescribeMaxWidth(1280));
        Assert.Equal("1080p (1920px)", ScreenResolutionCatalog.DescribeMaxWidth(1920));
        Assert.Equal("1440p (2560px)", ScreenResolutionCatalog.DescribeMaxWidth(2560));
        Assert.Equal("Native (Monitor)", ScreenResolutionCatalog.DescribeMaxWidth(0));
        Assert.Equal("1600px (Default)", ScreenResolutionCatalog.DescribeMaxWidth(1600));
        Assert.Equal("1024px (Custom)", ScreenResolutionCatalog.DescribeMaxWidth(1024));

        Assert.Equal(
            "Balanced detail and speed; reads most UI text and item tooltips cleanly.",
            ScreenResolutionCatalog.GuidanceForMaxWidth(1920));
        Assert.Equal(
            "Full monitor resolution with no downscaling; sharpest fine text, largest upload and slowest turns.",
            ScreenResolutionCatalog.GuidanceForMaxWidth(0));
        Assert.Equal(
            "Custom max width (1600px). Higher widths keep fine UI text sharp but increase upload size and turn latency.",
            ScreenResolutionCatalog.GuidanceForMaxWidth(1600));
        Assert.Equal(
            "Custom max width (1024px). Higher widths keep fine UI text sharp but increase upload size and turn latency.",
            ScreenResolutionCatalog.GuidanceForMaxWidth(1024));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(1, false)]
    [InlineData(319, false)]
    [InlineData(0, true)]
    [InlineData(320, true)]
    [InlineData(1280, true)]
    [InlineData(1600, true)]
    [InlineData(1920, true)]
    [InlineData(2560, true)]
    [InlineData(15360, true)]
    [InlineData(15361, false)]
    public void Catalog_validates_max_width_boundaries(int maxWidth, bool expected)
    {
        Assert.Equal(expected, ScreenResolutionCatalog.IsValidMaxWidth(maxWidth));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(319)]
    [InlineData(15361)]
    public void Validator_rejects_invalid_screen_max_width(int maxWidth)
    {
        var cfg = new AppConfig();
        cfg.Screen.MaxWidth = maxWidth;

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(cfg));

        Assert.Equal(
            $"screen.max_width must be 0 (native) or between 320 and 15360, got {maxWidth}",
            ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(320)]
    [InlineData(1280)]
    [InlineData(1600)]
    [InlineData(1920)]
    [InlineData(2560)]
    [InlineData(15360)]
    public void Loader_accepts_native_default_and_custom_max_widths(int maxWidth)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", $"[screen]\nmax_width = {maxWidth}\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal(maxWidth, cfg.Screen.MaxWidth);
    }

    [Fact]
    public void Loader_reads_zero_max_width_as_native_without_default_fallback()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[screen]\nmax_width = 0\nformat = \"jpeg\"\nquality = 85\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal(0, cfg.Screen.MaxWidth);
        Assert.Equal("Native (Monitor)", ScreenResolutionCatalog.DescribeMaxWidth(cfg.Screen.MaxWidth));
        Assert.Equal("native", ScreenResolutionCatalog.FindByMaxWidth(cfg.Screen.MaxWidth)?.Key);
        Assert.Equal(0, ConfigService.ToView(cfg).Screen.MaxWidth);
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(1920)]
    [InlineData(2560)]
    [InlineData(0)]
    public async Task Patch_screen_max_width_presets_roundtrip_without_restart_and_keep_comments(int maxWidth)
    {
        using var temp = new TempDirectory();
        const string original =
            "[screen]\n"
            + "max_width = 1600  # keep max width comment\n"
            + "format = \"jpeg\"\n"
            + "quality = 85\n"
            + "capture_active_monitor = true\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Screen = new ScreenConfigPatch { MaxWidth = maxWidth },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal(maxWidth, cfg.Screen.MaxWidth);
        Assert.Equal(maxWidth, result.Config.Screen.MaxWidth);
        Assert.Equal(maxWidth, service.GetView().Screen.MaxWidth);
        Assert.Equal("jpeg", cfg.Screen.Format);
        Assert.Equal(85, cfg.Screen.Quality);
        Assert.True(cfg.Screen.CaptureActiveMonitor);

        string updated = File.ReadAllText(path);
        Assert.Contains(
            $"max_width = {maxWidth}  # keep max width comment",
            updated,
            StringComparison.Ordinal);
        Assert.Equal(1, updated.Count(static c => c == '#'));

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal(maxWidth, reloaded.Screen.MaxWidth);
        Assert.Equal("jpeg", reloaded.Screen.Format);
        Assert.Equal(85, reloaded.Screen.Quality);
        Assert.True(reloaded.Screen.CaptureActiveMonitor);
        if (maxWidth == ScreenResolutionCatalog.NativeMaxWidth)
        {
            Assert.Equal("native", ScreenResolutionCatalog.FindByMaxWidth(reloaded.Screen.MaxWidth)?.Key);
        }
    }

    [Fact]
    public async Task Patch_screen_format_quality_and_monitor_roundtrip_without_restart_and_keep_comments()
    {
        using var temp = new TempDirectory();
        const string original =
            "[screen]\n"
            + "max_width = 1600  # keep max width comment\n"
            + "format = \"jpeg\"  # keep format comment\n"
            + "quality = 85  # keep quality comment\n"
            + "capture_active_monitor = true  # keep monitor comment\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Screen = new ScreenConfigPatch
            {
                Format = " PNG ",
                Quality = 92,
                CaptureActiveMonitor = false,
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("png", cfg.Screen.Format);
        Assert.Equal(92, cfg.Screen.Quality);
        Assert.False(cfg.Screen.CaptureActiveMonitor);
        Assert.Equal(1600, cfg.Screen.MaxWidth);

        string updated = File.ReadAllText(path);
        Assert.Contains("format = \"png\"  # keep format comment", updated, StringComparison.Ordinal);
        Assert.Contains("quality = 92  # keep quality comment", updated, StringComparison.Ordinal);
        Assert.Contains(
            "capture_active_monitor = false  # keep monitor comment",
            updated,
            StringComparison.Ordinal);
        Assert.Equal(4, updated.Count(static c => c == '#'));

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("png", reloaded.Screen.Format);
        Assert.Equal(92, reloaded.Screen.Quality);
        Assert.False(reloaded.Screen.CaptureActiveMonitor);

        ConfigPatchResult jpgResult = await service.PatchAsync(new ConfigPatch
        {
            Screen = new ScreenConfigPatch { Format = "JPG" },
        });

        Assert.Empty(jpgResult.RestartRequired);
        Assert.Equal("jpeg", cfg.Screen.Format);
        Assert.Equal("jpeg", new ConfigLoader().Load(path).Screen.Format);
        Assert.Contains("format = \"jpeg\"  # keep format comment", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(-10)]
    [InlineData(319)]
    [InlineData(15361)]
    public async Task Patch_rejects_invalid_screen_max_width_and_leaves_disk_and_memory_unchanged(int maxWidth)
    {
        using var temp = new TempDirectory();
        const string original =
            "[screen]\n"
            + "max_width = 1600\n"
            + "format = \"jpeg\"\n"
            + "quality = 85\n"
            + "capture_active_monitor = true\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Screen = new ScreenConfigPatch { MaxWidth = maxWidth, Format = "png" },
            }));

        Assert.Contains(
            $"screen.max_width must be 0 (native) or between 320 and 15360, got {maxWidth}",
            ex.Message,
            StringComparison.Ordinal);
        Assert.Equal(1600, cfg.Screen.MaxWidth);
        Assert.Equal("jpeg", cfg.Screen.Format);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("gif")]
    [InlineData("bmp")]
    public async Task Patch_rejects_invalid_screen_format_and_leaves_disk_and_memory_unchanged(string format)
    {
        using var temp = new TempDirectory();
        const string original = "[screen]\nformat = \"jpeg\"\nquality = 85\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Screen = new ScreenConfigPatch { MaxWidth = 1280, Format = format },
            }));

        Assert.Contains("screen.format", ex.Message, StringComparison.Ordinal);
        Assert.Equal("jpeg", cfg.Screen.Format);
        Assert.Equal(1600, cfg.Screen.MaxWidth);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(101)]
    public async Task Patch_rejects_invalid_screen_quality_and_leaves_disk_and_memory_unchanged(int quality)
    {
        using var temp = new TempDirectory();
        const string original = "[screen]\nformat = \"jpeg\"\nquality = 85\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Screen = new ScreenConfigPatch { MaxWidth = 1280, Quality = quality },
            }));

        Assert.Contains("screen.quality", ex.Message, StringComparison.Ordinal);
        Assert.Equal(85, cfg.Screen.Quality);
        Assert.Equal(1600, cfg.Screen.MaxWidth);
        Assert.Equal(original, File.ReadAllText(path));
    }
}
