using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class TtsVolumeConfigTests
{
    [Fact]
    public void Defaults_tts_volume_to_unity_and_reports_catalog_default()
    {
        var cfg = new AppConfig();
        Assert.Equal(1.0, cfg.Tts.Volume);

        ConfigView view = ConfigService.ToView(cfg);
        Assert.Equal(1.0, view.Tts.Volume);
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));
        Assert.Equal(1.0, ConfigDefaultsCatalog.BuildVoiceAndAudioResetPatch().Tts!.Volume);
    }

    [Fact]
    public void Loader_defaults_when_missing_and_parses_explicit_values()
    {
        using var temp = new TempDirectory();

        string missing = temp.WriteFile("missing.toml", "[tts]\nvoice = \"af_heart\"\n");
        Assert.Equal(1.0, new ConfigLoader().Load(missing).Tts.Volume);

        foreach (double expected in new[] { 0.0, 1.0, 1.6, 2.0 })
        {
            string path = temp.WriteFile(
                "explicit.toml",
                $"[tts]\nvolume = {expected.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}\n");
            Assert.Equal(expected, new ConfigLoader().Load(path).Tts.Volume);
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    [InlineData(2.0)]
    public void Validator_accepts_inclusive_range(double volume)
    {
        var cfg = new AppConfig();
        cfg.Tts.Volume = volume;
        ConfigValidator.ValidateConfig(cfg);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(2.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Validator_rejects_non_finite_or_out_of_range_values(double volume)
    {
        var cfg = new AppConfig();
        cfg.Tts.Volume = volume;

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(cfg));
        Assert.Contains("tts.volume", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Config_example_toml_preserves_60_hash_characters()
    {
        string content = File.ReadAllText(ConfigTestSupport.ExampleConfigPath);
        Assert.Equal(60, content.Count(static c => c == '#'));
    }

    [Fact]
    public async Task Patch_hot_reloads_roundtrips_and_preserves_example_config_hashes()
    {
        using var temp = new TempDirectory();
        string original = File.ReadAllText(ConfigTestSupport.ExampleConfigPath);
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        Assert.Equal(1.0, cfg.Tts.Volume);

        ConfigPatchResult boosted = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Volume = 1.6 },
        });

        Assert.Empty(boosted.RestartRequired);
        Assert.DoesNotContain("tts.volume", boosted.RestartRequired);
        Assert.Equal(1.6, boosted.Config.Tts.Volume);
        Assert.Equal(1.6, cfg.Tts.Volume);
        Assert.Equal(1.6, service.GetView().Tts.Volume);
        string afterBoost = File.ReadAllText(path);
        Assert.Equal(60, afterBoost.Count(static c => c == '#'));
        Assert.Contains("volume = 1.6", afterBoost, StringComparison.Ordinal);
        Assert.Equal(1.6, new ConfigLoader().Load(path).Tts.Volume);
        Assert.False(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(boosted.Config));

        ConfigPatchResult muted = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Volume = 0.0 },
        });

        Assert.Empty(muted.RestartRequired);
        Assert.Equal(0.0, muted.Config.Tts.Volume);
        Assert.Equal(60, File.ReadAllText(path).Count(static c => c == '#'));
        Assert.Equal(0.0, new ConfigLoader().Load(path).Tts.Volume);

        ConfigPatchResult reset = await service.PatchAsync(
            ConfigDefaultsCatalog.BuildVoiceAndAudioResetPatch());

        Assert.DoesNotContain("tts.volume", reset.RestartRequired);
        Assert.Equal(1.0, reset.Config.Tts.Volume);
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(reset.Config));
        Assert.Equal(60, File.ReadAllText(path).Count(static c => c == '#'));
        Assert.Equal(1.0, new ConfigLoader().Load(path).Tts.Volume);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(2.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task Patch_rejects_invalid_volume_without_memory_or_disk_changes(double volume)
    {
        using var temp = new TempDirectory();
        const string original = "[tts]\nvoice = \"af_heart\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch { Volume = volume },
            }));

        Assert.Contains("tts.volume", ex.Message, StringComparison.Ordinal);
        Assert.Equal(1.0, cfg.Tts.Volume);
        Assert.Equal(original, File.ReadAllText(path));
    }
}
