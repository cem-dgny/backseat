using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2.Trade;
using Backseat.Core.Tests.Config;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Poe2.Trade;

public sealed class Poe2TradeLeagueConfigTests
{
    [Fact]
    public void Defaults_use_conquerors_of_wraeclast()
    {
        var cfg = new AppConfig();
        Assert.Equal(Poe2TradeLeagues.DefaultSeasonalLeague, cfg.Poe2.TradeLeague);
        Assert.Equal("Conquerors of Wraeclast", cfg.Poe2.TradeLeague);

        ConfigView view = ConfigService.ToView(cfg);
        Assert.Equal("Conquerors of Wraeclast", view.Poe2.TradeLeague);
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(view));
    }

    [Fact]
    public void Loader_defaults_when_missing_and_normalizes_valid_league()
    {
        using var temp = new TempDirectory();

        string missingSection = temp.WriteFile("missing.toml", "[hotkeys]\nptt_vision = \"F9\"\n");
        Assert.Equal("Conquerors of Wraeclast", new ConfigLoader().Load(missingSection).Poe2.TradeLeague);

        string spaced = temp.WriteFile(
            "spaced.toml",
            "[poe2]\ntrade_league = \"  HC   Conquerors   of   Wraeclast  \"\n");
        AppConfig loaded = new ConfigLoader().Load(spaced);
        Assert.Equal("HC Conquerors of Wraeclast", loaded.Poe2.TradeLeague);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../Standard")]
    [InlineData("Standard/Evil")]
    [InlineData("Standard..")]
    [InlineData("---")]
    [InlineData("'''")]
    [InlineData("League?q=1")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void Validator_and_patch_reject_invalid_trade_leagues(string invalid)
    {
        var cfg = new AppConfig();
        cfg.Poe2.TradeLeague = invalid;

        ConfigValidationException valEx = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(cfg));
        Assert.Contains("poe2.trade_league", valEx.Message, StringComparison.Ordinal);

        using var temp = new TempDirectory();
        string original = "[poe2]\nenabled = true\ntrade_league = \"Standard\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig loaded = new ConfigLoader().Load(path);
        var service = new ConfigService(path, loaded);

        ConfigValidationException patchEx = Assert.Throws<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Poe2 = new Poe2ConfigPatch { TradeLeague = invalid },
            }).GetAwaiter().GetResult());
        Assert.Contains("poe2.trade_league", patchEx.Message, StringComparison.Ordinal);
        Assert.Equal("Standard", loaded.Poe2.TradeLeague);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_trade_league_hot_reloads_preserves_comments_and_roundtrips()
    {
        using var temp = new TempDirectory();
        const string original =
            "# PoE2 companion settings\n"
            + "[poe2]\n"
            + "enabled = true # keep enabled comment\n"
            + "trade_league = \"Conquerors of Wraeclast\" # default seasonal\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Poe2 = new Poe2ConfigPatch { TradeLeague = "  Custom   League-2  " },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("Custom League-2", result.Config.Poe2.TradeLeague);
        Assert.Equal("Custom League-2", cfg.Poe2.TradeLeague);
        Assert.Equal("Custom League-2", service.GetView().Poe2.TradeLeague);

        string updated = File.ReadAllText(path);
        Assert.Equal(original.Count(static c => c == '#'), updated.Count(static c => c == '#'));
        Assert.Contains("# PoE2 companion settings", updated, StringComparison.Ordinal);
        Assert.Contains("enabled = true # keep enabled comment", updated, StringComparison.Ordinal);
        Assert.Contains("trade_league = \"Custom League-2\" # default seasonal", updated, StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("Custom League-2", reloaded.Poe2.TradeLeague);

        Assert.False(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(result.Config));
        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildGamesAndProfilesResetPatch());
        Assert.DoesNotContain("poe2.trade_league", reset.RestartRequired);
        Assert.Equal("Conquerors of Wraeclast", reset.Config.Poe2.TradeLeague);
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(reset.Config));
    }

    [Fact]
    public void Config_example_toml_preserves_60_hash_characters()
    {
        string content = File.ReadAllText(ConfigTestSupport.ExampleConfigPath);
        int hashCount = content.Count(static c => c == '#');
        Assert.Equal(60, hashCount);
    }
}
