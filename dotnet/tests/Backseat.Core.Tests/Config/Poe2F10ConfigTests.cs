using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Config;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class Poe2F10ConfigTests
{
    [Fact]
    public void Defaults_require_poe2_item_on_f10()
    {
        var cfg = new AppConfig();
        Assert.True(cfg.Poe2.RequirePoe2ItemOnF10);

        ConfigView view = ConfigService.ToView(cfg);
        Assert.True(view.Poe2.RequirePoe2ItemOnF10);
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(view));
    }

    [Fact]
    public void Loader_defaults_when_missing_and_parses_explicit_values()
    {
        using var temp = new TempDirectory();

        string missing = temp.WriteFile("missing.toml", "[poe2]\nenabled = true\n");
        AppConfig defaultLoaded = new ConfigLoader().Load(missing);
        Assert.True(defaultLoaded.Poe2.RequirePoe2ItemOnF10);

        string explicitFalse = temp.WriteFile(
            "false.toml",
            "[poe2]\nrequire_poe2_item_on_f10 = false\n");
        AppConfig loaded = new ConfigLoader().Load(explicitFalse);
        Assert.False(loaded.Poe2.RequirePoe2ItemOnF10);

        string explicitTrue = temp.WriteFile(
            "true.toml",
            "[poe2]\nrequire_poe2_item_on_f10 = true\n");
        Assert.True(new ConfigLoader().Load(explicitTrue).Poe2.RequirePoe2ItemOnF10);
    }

    [Fact]
    public async Task Patch_require_poe2_item_on_f10_hot_reloads_preserves_comments_roundtrips_and_resets()
    {
        using var temp = new TempDirectory();
        const string original =
            "# PoE2 F10 guard settings\n"
            + "[poe2]\n"
            + "enabled = true # keep enabled comment\n"
            + "require_poe2_item_on_f10 = true # guard F10 clipboard text\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Poe2 = new Poe2ConfigPatch
            {
                RequirePoe2ItemOnF10 = false,
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.DoesNotContain("poe2.require_poe2_item_on_f10", result.RestartRequired);
        Assert.False(result.Config.Poe2.RequirePoe2ItemOnF10);
        Assert.False(cfg.Poe2.RequirePoe2ItemOnF10);
        Assert.False(service.GetView().Poe2.RequirePoe2ItemOnF10);

        string updated = File.ReadAllText(path);
        Assert.Equal(original.Count(static c => c == '#'), updated.Count(static c => c == '#'));
        Assert.Contains("# PoE2 F10 guard settings", updated, StringComparison.Ordinal);
        Assert.Contains(
            "require_poe2_item_on_f10 = false # guard F10 clipboard text",
            updated,
            StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.False(reloaded.Poe2.RequirePoe2ItemOnF10);
        Assert.False(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(result.Config));

        ConfigPatchResult reset = await service.PatchAsync(
            ConfigDefaultsCatalog.BuildGamesAndProfilesResetPatch());
        Assert.DoesNotContain("poe2.require_poe2_item_on_f10", reset.RestartRequired);
        Assert.True(reset.Config.Poe2.RequirePoe2ItemOnF10);
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(reset.Config));
        Assert.True(new ConfigLoader().Load(path).Poe2.RequirePoe2ItemOnF10);
    }

    [Fact]
    public void Config_example_toml_preserves_60_hash_characters()
    {
        string content = File.ReadAllText(ConfigTestSupport.ExampleConfigPath);
        Assert.Equal(60, content.Count(static c => c == '#'));
    }

    [Fact]
    public async Task Patch_inserts_key_into_example_config_copy_preserves_60_hashes_and_roundtrips()
    {
        using var temp = new TempDirectory();
        string original = File.ReadAllText(ConfigTestSupport.ExampleConfigPath);
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        Assert.True(cfg.Poe2.RequirePoe2ItemOnF10);

        ConfigPatchResult disabled = await service.PatchAsync(new ConfigPatch
        {
            Poe2 = new Poe2ConfigPatch { RequirePoe2ItemOnF10 = false },
        });

        Assert.Empty(disabled.RestartRequired);
        Assert.False(disabled.Config.Poe2.RequirePoe2ItemOnF10);
        string afterDisable = File.ReadAllText(path);
        Assert.Equal(60, afterDisable.Count(static c => c == '#'));
        Assert.Contains(
            "require_poe2_item_on_f10 = false",
            afterDisable,
            StringComparison.Ordinal);
        int poe2Section = afterDisable.IndexOf("[poe2]", StringComparison.Ordinal);
        int insertedKey = afterDisable.IndexOf(
            "require_poe2_item_on_f10 = false",
            StringComparison.Ordinal);
        int profilesSection = afterDisable.IndexOf("[profiles]", StringComparison.Ordinal);
        Assert.True(poe2Section >= 0 && insertedKey > poe2Section && insertedKey < profilesSection);
        Assert.False(new ConfigLoader().Load(path).Poe2.RequirePoe2ItemOnF10);

        ConfigPatchResult enabled = await service.PatchAsync(new ConfigPatch
        {
            Poe2 = new Poe2ConfigPatch { RequirePoe2ItemOnF10 = true },
        });

        Assert.Empty(enabled.RestartRequired);
        Assert.True(enabled.Config.Poe2.RequirePoe2ItemOnF10);
        string afterEnable = File.ReadAllText(path);
        Assert.Equal(60, afterEnable.Count(static c => c == '#'));
        Assert.Contains(
            "require_poe2_item_on_f10 = true",
            afterEnable,
            StringComparison.Ordinal);
        Assert.True(new ConfigLoader().Load(path).Poe2.RequirePoe2ItemOnF10);
    }
}
