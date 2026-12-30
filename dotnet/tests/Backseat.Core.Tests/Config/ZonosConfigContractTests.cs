using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class ZonosConfigContractTests
{
    [Fact]
    public void Defaults_match_locked_zonos_decisions()
    {
        var cfg = new AppConfig();
        Assert.Equal("savannah", cfg.Tts.ZonosVoice);
        Assert.False(cfg.Tts.ZonosUseGpu);
        Assert.Equal(5, cfg.Tts.ZonosIdleUnloadMinutes);

        ConfigView view = ConfigService.ToView(cfg);
        Assert.Equal("savannah", view.Tts.ZonosVoice);
        Assert.False(view.Tts.ZonosUseGpu);
        Assert.Equal(5, view.Tts.ZonosIdleUnloadMinutes);

        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));
    }

    [Fact]
    public void Catalog_exposes_zonos_descriptor_and_27_curated_voices()
    {
        Assert.Equal(4, TtsEngineCatalog.Engines.Count);
        Assert.Equal(
            ["kokoro", "pocket_tts", "supertonic", "zonos"],
            TtsEngineCatalog.Engines.Select(static e => e.Key).ToArray());

        TtsEngineDescriptor zonos = TtsEngineCatalog.GetDescriptor(TtsEngineCatalog.Zonos);
        Assert.Equal("zonos", zonos.Key);
        Assert.Equal("Studio Natural (ZONOS3-Mini)", zonos.DisplayName);
        Assert.Equal("Most natural human-like speech (27 preset voices)", zonos.ShortTagline);
        Assert.Equal("~1.06 GB", zonos.DownloadSizeText);
        Assert.Equal("savannah", zonos.DefaultVoiceId);
        Assert.False(zonos.IsDefault);
        Assert.True(zonos.RequiresDownload);
        Assert.True(zonos.SupportsSpeed);
        Assert.False(zonos.SystemUsage.CpuOnly);
        Assert.True(zonos.SystemUsage.SupportsCuda);
        Assert.True(TtsEngineCatalog.IsKnown("ZONOS"));
        Assert.True(TtsEngineCatalog.IsZonos(" zonos "));
        Assert.False(TtsEngineCatalog.IsCpuOnly(TtsEngineCatalog.Zonos));
        Assert.True(TtsEngineCatalog.SupportsSpeed(TtsEngineCatalog.Zonos));

        Assert.Equal(27, TtsEngineCatalog.ZonosVoices.Count);
        Assert.Equal(27, zonos.Voices.Count);
        Assert.Equal("savannah", TtsEngineCatalog.ZonosVoices[0].Id);
        Assert.True(TtsEngineCatalog.ZonosVoices[0].IsDefault);
        Assert.All(TtsEngineCatalog.ZonosVoices, static v => Assert.Equal("Apache-2.0", v.License));

        Assert.Equal([2, 5, 10, 15], TtsEngineCatalog.ZonosIdleUnloadMinutePresets);
        Assert.Equal(TtsEngineCatalog.ZonosCpuSystemUsageSummary, TtsEngineCatalog.ZonosSystemUsageSummary(false));
        Assert.Equal(TtsEngineCatalog.ZonosGpuSystemUsageSummary, TtsEngineCatalog.ZonosSystemUsageSummary(true));
        Assert.DoesNotContain("Apache-2.0", TtsEngineCatalog.ZonosCpuSystemUsageSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("Apache-2.0", TtsEngineCatalog.ZonosGpuSystemUsageSummary, StringComparison.Ordinal);
        Assert.Equal("cillian", TtsEngineCatalog.NormalizeZonosVoice(" CILLIAN "));
        Assert.Equal("savannah", TtsEngineCatalog.NormalizeZonosVoice("unknown_future_voice"));
        Assert.Equal(1, TtsEngineCatalog.NormalizeZonosIdleUnloadMinutes(0));
        Assert.Equal(60, TtsEngineCatalog.NormalizeZonosIdleUnloadMinutes(120));
    }

    [Fact]
    public void ConfigValidator_accepts_zonos_and_validates_voice_slug_and_idle_unload_range()
    {
        var valid = new AppConfig();
        valid.Tts.Engine = " ZONOS ";
        valid.Tts.ZonosVoice = "  IMOGEN ";
        valid.Tts.ZonosUseGpu = true;
        valid.Tts.ZonosIdleUnloadMinutes = 15;
        ConfigValidator.ValidateConfig(valid);
        Assert.Equal("zonos", valid.Tts.Engine);
        Assert.Equal("imogen", valid.Tts.ZonosVoice);
        Assert.True(valid.Tts.ZonosUseGpu);
        Assert.Equal(15, valid.Tts.ZonosIdleUnloadMinutes);

        var unknownWellFormedVoice = new AppConfig();
        unknownWellFormedVoice.Tts.ZonosVoice = "future_voice_v2";
        ConfigValidator.ValidateConfig(unknownWellFormedVoice);
        Assert.Equal("savannah", unknownWellFormedVoice.Tts.ZonosVoice);

        var badVoice = new AppConfig();
        badVoice.Tts.ZonosVoice = "../savannah";
        Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(badVoice));

        var emptyVoice = new AppConfig();
        emptyVoice.Tts.ZonosVoice = "   ";
        Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(emptyVoice));

        var tooLowIdle = new AppConfig();
        tooLowIdle.Tts.ZonosIdleUnloadMinutes = 0;
        Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(tooLowIdle));

        var tooHighIdle = new AppConfig();
        tooHighIdle.Tts.ZonosIdleUnloadMinutes = 61;
        Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(tooHighIdle));

        var badEngine = new AppConfig();
        badEngine.Tts.Engine = "invalid_tts";
        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(badEngine));
        Assert.Contains("zonos", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("savannah\nmalicious")]
    [InlineData("savannah\rmalicious")]
    [InlineData("voices\\savannah")]
    [InlineData("savannah\0")]
    [InlineData("savannah\t1")]
    public void ConfigValidator_rejects_control_chars_and_backslashes_in_zonos_voice(string rawVoice)
    {
        var cfg = new AppConfig();
        cfg.Tts.ZonosVoice = rawVoice;
        Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(cfg));
    }

    [Theory]
    [InlineData("zonos_idle_unload_minutes = -1")]
    [InlineData("zonos_idle_unload_minutes = 5.5")]
    [InlineData("zonos_idle_unload_minutes = \"five\"")]
    public void ConfigLoader_rejects_invalid_zonos_idle_unload_values(string tomlLine)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"backseat-zonos-bad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.toml");
            File.WriteAllText(configPath, $"[tts]\n{tomlLine}\n");
            Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(configPath, createIfMissing: false));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void SnapshotBuilder_DefaultEngine_resolves_active_engine_voice_for_zonos()
    {
        var cfg = new AppConfig();
        cfg.Tts.Engine = TtsEngineCatalog.Zonos;
        cfg.Tts.Voice = "af_heart";
        cfg.Tts.ZonosVoice = "cillian";
        cfg.Tts.ZonosUseGpu = true;

        EngineStatus engine = SnapshotBuilder.DefaultEngine(cfg);
        Assert.Equal(TtsEngineCatalog.Zonos, engine.TtsEngine);
        Assert.Equal("cillian", engine.TtsVoice);
        Assert.Equal("cuda", engine.TtsDevice);

        cfg.Tts.ZonosUseGpu = false;
        EngineStatus cpuEngine = SnapshotBuilder.DefaultEngine(cfg);
        Assert.Equal("cpu", cpuEngine.TtsDevice);
    }

    [Fact]
    public async Task Patch_zonos_keys_hot_reloads_roundtrips_and_preserves_60_example_comments()
    {
        string repoRoot = LocateRepoRoot();
        string examplePath = Path.Combine(repoRoot, "config.example.toml");
        string exampleText = File.ReadAllText(examplePath);
        Assert.Equal(60, exampleText.Count(static c => c == '#'));

        string tempDir = Path.Combine(Path.GetTempPath(), $"backseat-zonos-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = Path.Combine(tempDir, "config.toml");
            File.WriteAllText(configPath, exampleText);

            var loader = new ConfigLoader();
            AppConfig loaded = loader.Load(configPath, createIfMissing: false);
            var service = new ConfigService(configPath, loaded);

            ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch
                {
                    Engine = "zonos",
                    ZonosVoice = "morgana",
                    ZonosUseGpu = true,
                    ZonosIdleUnloadMinutes = 10,
                },
            });

            Assert.Empty(result.RestartRequired);
            Assert.Equal("zonos", result.Config.Tts.Engine);
            Assert.Equal("morgana", result.Config.Tts.ZonosVoice);
            Assert.True(result.Config.Tts.ZonosUseGpu);
            Assert.Equal(10, result.Config.Tts.ZonosIdleUnloadMinutes);

            string written = File.ReadAllText(configPath);
            Assert.Equal(60, written.Count(static c => c == '#'));

            AppConfig reloaded = loader.Load(configPath, createIfMissing: false);
            Assert.Equal("zonos", reloaded.Tts.Engine);
            Assert.Equal("morgana", reloaded.Tts.ZonosVoice);
            Assert.True(reloaded.Tts.ZonosUseGpu);
            Assert.Equal(10, reloaded.Tts.ZonosIdleUnloadMinutes);

            Assert.False(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(result.Config));

            ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildVoiceAndAudioResetPatch());
            Assert.DoesNotContain(reset.RestartRequired, static key => key.StartsWith("tts.", StringComparison.Ordinal));
            Assert.Equal("kokoro", reset.Config.Tts.Engine);
            Assert.Equal("savannah", reset.Config.Tts.ZonosVoice);
            Assert.False(reset.Config.Tts.ZonosUseGpu);
            Assert.Equal(5, reset.Config.Tts.ZonosIdleUnloadMinutes);
            Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(reset.Config));

            // Changing tts.device while zonos is active does not require restart.
            await service.PatchAsync(new ConfigPatch { Tts = new TtsConfigPatch { Engine = "zonos" } });
            ConfigPatchResult devicePatch = await service.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch { Device = "cpu" },
            });
            Assert.Empty(devicePatch.RestartRequired);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "config.example.toml")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate config.example.toml from test output directory.");
    }
}
