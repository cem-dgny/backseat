using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class SupertonicConfigContractTests
{
    [Fact]
    public void Load_existing_tts_section_without_supertonic_keys_uses_defaults()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\n"
            + "engine = \"kokoro\"\n"
            + "voice = \"af_bella\"\n"
            + "pocket_voice = \"marius\"\n"
            + "speed = 1.12\n"
            + "device = \"cpu\"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal(TtsEngineCatalog.Kokoro, cfg.Tts.Engine);
        Assert.Equal("F1", cfg.Tts.SupertonicVoice);
        Assert.Equal("en", cfg.Tts.SupertonicLanguage);
        Assert.Equal(5, cfg.Tts.SupertonicSteps);
        Assert.Equal(TtsEngineCatalog.DefaultSupertonicVoice, cfg.Tts.SupertonicVoice);
        Assert.Equal(TtsEngineCatalog.DefaultSupertonicLanguage, cfg.Tts.SupertonicLanguage);
        Assert.Equal(TtsEngineCatalog.DefaultSupertonicSteps, cfg.Tts.SupertonicSteps);

        ConfigView view = ConfigService.ToView(cfg);
        Assert.Equal("F1", view.Tts.SupertonicVoice);
        Assert.Equal("en", view.Tts.SupertonicLanguage);
        Assert.Equal(5, view.Tts.SupertonicSteps);
    }

    [Fact]
    public void Load_empty_config_keeps_kokoro_default_and_supertonic_f1_defaults()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("kokoro", cfg.Tts.Engine);
        Assert.Equal("af_heart", cfg.Tts.Voice);
        Assert.Equal("alba", cfg.Tts.PocketVoice);
        Assert.Equal("F1", cfg.Tts.SupertonicVoice);
        Assert.Equal("en", cfg.Tts.SupertonicLanguage);
        Assert.Equal(5, cfg.Tts.SupertonicSteps);
    }

    [Fact]
    public void Load_normalizes_supertonic_engine_voice_language_and_steps()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\n"
            + "engine = \"  SUPERTONIC \"\n"
            + "supertonic_voice = \"  f1  \"\n"
            + "supertonic_lang = \"  KO  \"\n"
            + "supertonic_steps = 8\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("supertonic", cfg.Tts.Engine);
        Assert.Equal("F1", cfg.Tts.SupertonicVoice);
        Assert.Equal("ko", cfg.Tts.SupertonicLanguage);
        Assert.Equal(8, cfg.Tts.SupertonicSteps);
    }

    [Theory]
    [InlineData("m1", "M1")]
    [InlineData("M5", "M5")]
    [InlineData("f3", "F3")]
    public void Load_accepts_any_case_supertonic_voice(string rawVoice, string expected)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            $"[tts]\nengine = \"supertonic\"\nsupertonic_voice = \"{rawVoice}\"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal(expected, cfg.Tts.SupertonicVoice);
    }

    [Fact]
    public void Load_accepts_language_agnostic_tag_na()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\nsupertonic_lang = \" NA \"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("na", cfg.Tts.SupertonicLanguage);
    }

    [Fact]
    public void Load_invalid_engine_lists_supertonic_in_error()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[tts]\nengine = \"piper\"\n");

        ConfigValidationException error = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Contains(
            "tts.engine must be 'kokoro', 'pocket_tts', 'supertonic', or 'zonos', got 'piper'",
            error.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("M0")]
    [InlineData("M6")]
    [InlineData("F0")]
    [InlineData("F6")]
    [InlineData("male1")]
    public void Load_invalid_supertonic_voice_throws_config_validation_exception(string rawVoice)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            $"[tts]\nsupertonic_voice = \"{rawVoice}\"\n");

        ConfigValidationException error = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Contains(
            $"tts.supertonic_voice must be one of M1..M5, F1..F5, got '{rawVoice}'",
            error.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("zz")]
    [InlineData("english")]
    [InlineData("en-US")]
    public void Load_invalid_supertonic_language_throws_config_validation_exception(string rawLanguage)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            $"[tts]\nsupertonic_lang = \"{rawLanguage}\"\n");

        ConfigValidationException error = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Contains(
            $"tts.supertonic_lang must be one of the 31 supported language codes or 'na', got '{rawLanguage}'",
            error.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(21)]
    [InlineData(100)]
    public void Load_supertonic_steps_out_of_range_throws_config_validation_exception(int steps)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            $"[tts]\nsupertonic_steps = {steps}\n");

        ConfigValidationException error = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Contains(
            $"tts.supertonic_steps must be between 3 and 20, got {steps}",
            error.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(20)]
    public void Load_accepts_supertonic_steps_within_supported_range(int steps)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            $"[tts]\nsupertonic_steps = {steps}\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal(steps, cfg.Tts.SupertonicSteps);
    }

    [Fact]
    public async Task Patch_supertonic_voice_language_and_steps_hot_reload_and_preserve_other_voices()
    {
        using var temp = new TempDirectory();
        const string original =
            "[tts]\n"
            + "engine = \"kokoro\"\n"
            + "voice = \"af_bella\"\n"
            + "pocket_voice = \"marius\"\n"
            + "supertonic_voice = \"F1\"  # keep voice comment\n"
            + "supertonic_lang = \"en\"\n"
            + "supertonic_steps = 5\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch
            {
                Engine = " supertonic ",
                SupertonicVoice = " m5 ",
                SupertonicLanguage = " JA ",
                SupertonicSteps = 8,
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("supertonic", cfg.Tts.Engine);
        Assert.Equal("M5", cfg.Tts.SupertonicVoice);
        Assert.Equal("ja", cfg.Tts.SupertonicLanguage);
        Assert.Equal(8, cfg.Tts.SupertonicSteps);
        Assert.Equal("af_bella", cfg.Tts.Voice);
        Assert.Equal("marius", cfg.Tts.PocketVoice);
        Assert.Equal("M5", result.Config.Tts.SupertonicVoice);
        Assert.Equal("ja", result.Config.Tts.SupertonicLanguage);
        Assert.Equal(8, result.Config.Tts.SupertonicSteps);
        Assert.Equal("af_bella", result.Config.Tts.Voice);
        Assert.Equal("marius", result.Config.Tts.PocketVoice);

        string updated = File.ReadAllText(path);
        Assert.Contains("engine = \"supertonic\"", updated, StringComparison.Ordinal);
        Assert.Contains("supertonic_voice = \"M5\"  # keep voice comment", updated, StringComparison.Ordinal);
        Assert.Contains("supertonic_lang = \"ja\"", updated, StringComparison.Ordinal);
        Assert.Contains("supertonic_steps = 8", updated, StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("supertonic", reloaded.Tts.Engine);
        Assert.Equal("M5", reloaded.Tts.SupertonicVoice);
        Assert.Equal("ja", reloaded.Tts.SupertonicLanguage);
        Assert.Equal(8, reloaded.Tts.SupertonicSteps);
        Assert.Equal("af_bella", reloaded.Tts.Voice);
        Assert.Equal("marius", reloaded.Tts.PocketVoice);
    }

    [Fact]
    public async Task Patch_supertonic_speed_is_supported_without_restart()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\nengine = \"supertonic\"\nspeed = 1.08\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Speed = 1.5 },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal(1.5, cfg.Tts.Speed);
        Assert.Equal(1.5, result.Config.Tts.Speed);
        Assert.Equal(1.5, new ConfigLoader().Load(path).Tts.Speed);
    }

    [Fact]
    public async Task Patch_invalid_supertonic_voice_throws_and_leaves_config_unchanged()
    {
        using var temp = new TempDirectory();
        const string original = "[tts]\nsupertonic_voice = \"F1\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException error = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch { SupertonicVoice = "M6" },
            }));

        Assert.Contains(
            "tts.supertonic_voice must be one of M1..M5, F1..F5, got 'M6'",
            error.Message,
            StringComparison.Ordinal);
        Assert.Equal("F1", cfg.Tts.SupertonicVoice);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_invalid_supertonic_language_throws_and_leaves_config_unchanged()
    {
        using var temp = new TempDirectory();
        const string original = "[tts]\nsupertonic_lang = \"en\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException error = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch { SupertonicLanguage = "zz" },
            }));

        Assert.Contains(
            "tts.supertonic_lang must be one of the 31 supported language codes or 'na', got 'zz'",
            error.Message,
            StringComparison.Ordinal);
        Assert.Equal("en", cfg.Tts.SupertonicLanguage);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(21)]
    public async Task Patch_invalid_supertonic_steps_throws_and_leaves_config_unchanged(int steps)
    {
        using var temp = new TempDirectory();
        const string original = "[tts]\nsupertonic_steps = 5\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException error = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch { SupertonicSteps = steps },
            }));

        Assert.Contains(
            $"tts.supertonic_steps must be between 3 and 20, got {steps}",
            error.Message,
            StringComparison.Ordinal);
        Assert.Equal(5, cfg.Tts.SupertonicSteps);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("cuda", "pocket_tts", false)]
    [InlineData("cuda", "supertonic", false)]
    [InlineData(" CUDA ", " SUPERTONIC ", false)]
    [InlineData("cuda", "kokoro", true)]
    public async Task Patch_tts_device_restart_suppressed_when_engine_is_cpu_only(
        string initialDevice,
        string engine,
        bool expectRestart)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            $"[tts]\nengine = \"{engine.Trim()}\"\ndevice = \"{initialDevice.Trim().ToLowerInvariant()}\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);
        string nextDevice = string.Equals(cfg.Tts.Device, "cuda", StringComparison.Ordinal) ? "cpu" : "cuda";

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Device = nextDevice },
        });

        Assert.Equal(expectRestart, result.RestartRequired.Contains("tts.device"));
        Assert.Equal(nextDevice, cfg.Tts.Device);
    }

    [Fact]
    public async Task Patch_switching_to_supertonic_and_changing_device_skips_restart_banner()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\nengine = \"kokoro\"\ndevice = \"cuda\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Engine = "supertonic", Device = "cpu" },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("supertonic", cfg.Tts.Engine);
        Assert.Equal("cpu", cfg.Tts.Device);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("supertonic", reloaded.Tts.Engine);
        Assert.Equal("cpu", reloaded.Tts.Device);
    }

    [Fact]
    public async Task Patch_switching_from_supertonic_to_kokoro_and_changing_device_reports_restart()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\nengine = \"supertonic\"\ndevice = \"cuda\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Engine = "kokoro", Device = "cpu" },
        });

        Assert.Equal(["tts.device"], result.RestartRequired);
        Assert.Equal("kokoro", cfg.Tts.Engine);
        Assert.Equal("cpu", cfg.Tts.Device);
    }

    [Fact]
    public void Catalog_constants_normalization_and_engine_helpers()
    {
        Assert.Equal("supertonic", TtsEngineCatalog.Supertonic);
        Assert.Equal("F1", TtsEngineCatalog.DefaultSupertonicVoice);
        Assert.Equal("en", TtsEngineCatalog.DefaultSupertonicLanguage);
        Assert.Equal("en", TtsEngineCatalog.DefaultSupertonicLang);
        Assert.Equal(5, TtsEngineCatalog.DefaultSupertonicSteps);
        Assert.Equal("Supertonic 3 (Expressive, 31 langs)", TtsEngineCatalog.SupertonicOptionLabel);

        Assert.True(TtsEngineCatalog.IsKnown("supertonic"));
        Assert.True(TtsEngineCatalog.IsKnown(" SUPERTONIC "));
        Assert.Equal("supertonic", TtsEngineCatalog.NormalizeKey(" SUPERTONIC "));
        Assert.True(TtsEngineCatalog.IsSupertonic("supertonic"));
        Assert.True(TtsEngineCatalog.IsSupertonic(" SUPERTONIC "));
        Assert.False(TtsEngineCatalog.IsSupertonic("kokoro"));
        Assert.False(TtsEngineCatalog.IsSupertonic("pocket_tts"));
        Assert.False(TtsEngineCatalog.IsSupertonic("unknown"));

        Assert.False(TtsEngineCatalog.IsCpuOnly("kokoro"));
        Assert.True(TtsEngineCatalog.IsCpuOnly("pocket_tts"));
        Assert.True(TtsEngineCatalog.IsCpuOnly(" POCKET_TTS "));
        Assert.True(TtsEngineCatalog.IsCpuOnly("supertonic"));
        Assert.True(TtsEngineCatalog.IsCpuOnly(" SUPERTONIC "));
        Assert.False(TtsEngineCatalog.IsCpuOnly("unknown"));
        Assert.False(TtsEngineCatalog.IsCpuOnly(null));

        Assert.True(TtsEngineCatalog.SupportsSpeed("kokoro"));
        Assert.False(TtsEngineCatalog.SupportsSpeed("pocket_tts"));
        Assert.True(TtsEngineCatalog.SupportsSpeed("supertonic"));
        Assert.False(TtsEngineCatalog.SupportsSpeed("unknown"));

        Assert.Equal("Supertonic 3", TtsEngineCatalog.DisplayName("supertonic"));
        Assert.Equal("Supertonic 3 (Expressive, 31 langs)", TtsEngineCatalog.OptionLabel("supertonic"));
        Assert.Same(
            TtsEngineCatalog.FindDescriptor(" POCKET_TTS "),
            TtsEngineCatalog.FindDescriptor("pocket_tts"));
        Assert.Same(
            TtsEngineCatalog.FindDescriptor(" SUPERTONIC "),
            TtsEngineCatalog.FindDescriptor("supertonic"));
        Assert.Equal("supertonic", TtsEngineCatalog.GetDescriptor("supertonic").Key);
        Assert.Equal(TtsEngineCatalog.Kokoro, TtsEngineCatalog.GetDescriptor("piper").Key);
    }

    [Fact]
    public void Catalog_exposes_three_engines_in_display_order_with_supertonic_metadata()
    {
        Assert.Equal(4, TtsEngineCatalog.Engines.Count);
        Assert.Equal(
            ["kokoro", "pocket_tts", "supertonic", "zonos"],
            TtsEngineCatalog.Engines.Select(static e => e.Key).ToArray());

        TtsEngineDescriptor kokoro = TtsEngineCatalog.GetDescriptor(TtsEngineCatalog.Kokoro);
        TtsEngineDescriptor pocket = TtsEngineCatalog.GetDescriptor(TtsEngineCatalog.PocketTts);
        TtsEngineDescriptor supertonic = TtsEngineCatalog.GetDescriptor(TtsEngineCatalog.Supertonic);

        Assert.True(kokoro.IsDefault);
        Assert.True(kokoro.SupportsSpeed);
        Assert.False(kokoro.RequiresDownload);
        Assert.False(pocket.IsDefault);
        Assert.False(pocket.SupportsSpeed);
        Assert.True(pocket.RequiresDownload);
        Assert.False(supertonic.IsDefault);
        Assert.True(supertonic.SupportsSpeed);
        Assert.True(supertonic.RequiresDownload);

        Assert.Equal("Supertonic 3", supertonic.DisplayName);
        Assert.Equal("Supertonic 3 (Expressive, 31 langs)", supertonic.OptionLabel);
        Assert.Equal("Expressive, 31 langs, CPU-only", supertonic.ShortTagline);
        Assert.Equal("~398 MB (+ ~0.3 MB/voice)", supertonic.DownloadSizeText);
        Assert.Equal("F1", supertonic.DefaultVoiceId);
        Assert.True(supertonic.SystemUsage.CpuOnly);
        Assert.False(supertonic.SystemUsage.SupportsCuda);
        Assert.Equal("CPU only", supertonic.SystemUsage.Compute);
        Assert.Equal("0 MB GPU VRAM", supertonic.SystemUsage.Vram);
        Assert.Equal("~550-750 MB RAM", supertonic.SystemUsage.Ram);
        Assert.Equal(
            "CPU only \u00b7 0 MB GPU VRAM \u00b7 ~550-750 MB RAM \u00b7 ~398 MB disk (+ ~0.3 MB/voice)",
            supertonic.SystemUsage.Summary);
        Assert.Equal(TtsEngineCatalog.SupertonicSystemUsageSummary, supertonic.SystemUsage.Summary);
        Assert.Same(supertonic, TtsEngineCatalog.FindDescriptor(" SUPERTONIC "));
        Assert.Equal(TtsEngineCatalog.SupertonicVoices, TtsEngineCatalog.VoicesFor("supertonic"));
    }

    [Fact]
    public void Catalog_lists_ten_supertonic_voices_with_f1_default_and_openrail_license()
    {
        string[] expectedIds =
        [
            "M1",
            "M2",
            "M3",
            "M4",
            "M5",
            "F1",
            "F2",
            "F3",
            "F4",
            "F5",
        ];
        Assert.Equal(expectedIds, TtsEngineCatalog.SupertonicVoiceIds.ToArray());
        Assert.Equal(expectedIds, TtsEngineCatalog.SupertonicVoices.Select(static v => v.Id).ToArray());
        Assert.Equal(10, TtsEngineCatalog.SupertonicVoices.Count);

        TtsVoiceDescriptor defaultVoice = Assert.Single(
            TtsEngineCatalog.SupertonicVoices,
            static voice => voice.IsDefault);
        Assert.Equal("F1", defaultVoice.Id);
        Assert.Equal("F1 (Calm Steady Female, Default)", defaultVoice.Label);

        Assert.Equal("M1 (Upbeat Male)", TtsEngineCatalog.GetSupertonicVoice("M1").Label);
        Assert.Equal("M2 (Deep Calm Male)", TtsEngineCatalog.GetSupertonicVoice("M2").Label);
        Assert.Equal("M3 (Authoritative Male)", TtsEngineCatalog.GetSupertonicVoice("M3").Label);
        Assert.Equal("M4 (Soft Friendly Male)", TtsEngineCatalog.GetSupertonicVoice("M4").Label);
        Assert.Equal("M5 (Warm Storytelling Male)", TtsEngineCatalog.GetSupertonicVoice("M5").Label);
        Assert.Equal("F2 (Bright Cheerful Female)", TtsEngineCatalog.GetSupertonicVoice("F2").Label);
        Assert.Equal("F3 (Clear Announcer Female)", TtsEngineCatalog.GetSupertonicVoice("F3").Label);
        Assert.Equal("F4 (Crisp Confident Female)", TtsEngineCatalog.GetSupertonicVoice("F4").Label);
        Assert.Equal("F5 (Gentle Soothing Female)", TtsEngineCatalog.GetSupertonicVoice("F5").Label);

        Assert.All(TtsEngineCatalog.SupertonicVoices, static voice =>
        {
            Assert.Equal("OpenRAIL-M", voice.License);
            Assert.True(voice.ApproxDownloadBytes > 290_000);
            Assert.True(voice.ApproxDownloadBytes < 300_000);
            Assert.False(string.IsNullOrWhiteSpace(voice.Description));
            Assert.False(string.IsNullOrWhiteSpace(voice.Gender));
            Assert.False(string.IsNullOrWhiteSpace(voice.Accent));
            Assert.False(string.IsNullOrWhiteSpace(voice.Tone));
        });

        Assert.True(TtsEngineCatalog.IsKnownSupertonicVoice(" f1 "));
        Assert.False(TtsEngineCatalog.IsKnownSupertonicVoice("M6"));
        Assert.Equal("M5", TtsEngineCatalog.NormalizeSupertonicVoice(" m5 "));
        Assert.Equal("F1", TtsEngineCatalog.NormalizeSupertonicVoice("unknown"));
        Assert.Equal("F1", TtsEngineCatalog.NormalizeSupertonicVoice(null));
        Assert.Equal("F1", TtsEngineCatalog.GetSupertonicVoice("unknown").Id);
    }

    [Fact]
    public void Catalog_supports_31_languages_plus_na_and_clamps_steps()
    {
        Assert.Equal(32, TtsEngineCatalog.SupertonicSupportedLanguages.Count);
        Assert.Equal(TtsEngineCatalog.SupertonicSupportedLanguages, TtsEngineCatalog.SupertonicLanguages);
        Assert.Equal("en", TtsEngineCatalog.SupertonicSupportedLanguages[0]);
        Assert.Equal("na", TtsEngineCatalog.SupertonicSupportedLanguages[^1]);
        string[] expectedLanguages =
        [
            "en", "ko", "ja", "ar", "bg", "cs", "da", "de", "el", "es",
            "et", "fi", "fr", "hi", "hr", "hu", "id", "it", "lt", "lv",
            "nl", "pl", "pt", "ro", "ru", "sk", "sl", "sv", "tr", "uk",
            "vi", "na",
        ];
        Assert.Equal(expectedLanguages, TtsEngineCatalog.SupertonicSupportedLanguages.ToArray());

        Assert.True(TtsEngineCatalog.IsKnownSupertonicLanguage(" EN "));
        Assert.True(TtsEngineCatalog.IsKnownSupertonicLanguage("na"));
        Assert.False(TtsEngineCatalog.IsKnownSupertonicLanguage("zz"));
        Assert.Equal("ja", TtsEngineCatalog.NormalizeSupertonicLanguage(" JA "));
        Assert.Equal("ja", TtsEngineCatalog.NormalizeSupertonicLang(" JA "));
        Assert.Equal("na", TtsEngineCatalog.NormalizeSupertonicLanguage("NA"));
        Assert.Equal("en", TtsEngineCatalog.NormalizeSupertonicLanguage("zz"));
        Assert.Equal("en", TtsEngineCatalog.NormalizeSupertonicLanguage(null));

        Assert.Equal(3, TtsEngineCatalog.MinSupertonicSteps);
        Assert.Equal(20, TtsEngineCatalog.MaxSupertonicSteps);
        Assert.Equal(5, TtsEngineCatalog.NormalizeSupertonicSteps(5));
        Assert.Equal(8, TtsEngineCatalog.NormalizeSupertonicSteps(8));
        Assert.Equal(3, TtsEngineCatalog.NormalizeSupertonicSteps(0));
        Assert.Equal(20, TtsEngineCatalog.NormalizeSupertonicSteps(99));
    }

    [Fact]
    public void ConfigDefaultsCatalog_resets_and_detects_supertonic_defaults()
    {
        ConfigView view = ConfigService.ToView(new AppConfig());
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));

        ConfigPatch patch = ConfigDefaultsCatalog.BuildVoiceAndAudioResetPatch();
        Assert.NotNull(patch.Tts);
        Assert.Equal("F1", patch.Tts!.SupertonicVoice);
        Assert.Equal("en", patch.Tts.SupertonicLanguage);
        Assert.Equal(5, patch.Tts.SupertonicSteps);

        view.Tts.SupertonicVoice = "M1";
        Assert.False(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));
        view.Tts.SupertonicVoice = "F1";
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));

        view.Tts.SupertonicLanguage = "ja";
        Assert.False(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));
        view.Tts.SupertonicLanguage = "en";
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));

        view.Tts.SupertonicSteps = 8;
        Assert.False(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));
        view.Tts.SupertonicSteps = 5;
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));
    }

    [Fact]
    public async Task Additive_ITtsModelManager_contract_drives_downloadable_engines()
    {
        var manager = new FakeEngineModelManager();
        ITtsModelManager contract = manager;

        Assert.Equal("supertonic", contract.EngineKey);
        Assert.Equal(TtsEngineDownloadState.NotDownloaded, contract.GetStatus().State);

        TtsEngineDownloadStatus status = await contract.EnsureCoreModelsAsync();
        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.Equal(1, manager.EnsureCoreCalls);

        string voicePath = await contract.EnsureVoiceAsync("F1");
        Assert.Equal("voices/F1.json", voicePath);
        Assert.Equal(["F1"], manager.EnsureVoiceCalls);

        contract.CancelActiveDownload();
        Assert.Equal(1, manager.CancelCalls);
    }

    private sealed class FakeEngineModelManager : ITtsModelManager
    {
        public int EnsureCoreCalls { get; private set; }

        public List<string> EnsureVoiceCalls { get; } = [];

        public int CancelCalls { get; private set; }

        public string EngineKey => TtsEngineCatalog.Supertonic;

        public TtsEngineDownloadStatus GetStatus() =>
            new(TtsEngineDownloadState.NotDownloaded, false, 0, 100, 0.0, []);

        public Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            EnsureCoreCalls++;
            progress?.Report(1.0);
            return Task.FromResult(new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                100,
                100,
                1.0,
                []));
        }

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            EnsureVoiceCalls.Add(voiceId);
            progress?.Report(1.0);
            return Task.FromResult($"voices/{voiceId}.json");
        }

        public void CancelActiveDownload() => CancelCalls++;
    }
}
