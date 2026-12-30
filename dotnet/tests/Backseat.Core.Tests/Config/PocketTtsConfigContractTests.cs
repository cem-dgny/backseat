using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class PocketTtsConfigContractTests
{
    [Fact]
    public void Load_existing_tts_section_without_new_keys_uses_defaults()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\n"
            + "voice = \"af_bella\"\n"
            + "speed = 1.12\n"
            + "device = \"cpu\"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal(TtsEngineCatalog.Kokoro, cfg.Tts.Engine);
        Assert.Equal(TtsEngineCatalog.DefaultPocketVoice, cfg.Tts.PocketVoice);
        Assert.Equal("af_bella", cfg.Tts.Voice);
        Assert.Equal(1.12, cfg.Tts.Speed);
        Assert.Equal("cpu", cfg.Tts.Device);

        ConfigView view = ConfigService.ToView(cfg);
        Assert.Equal("kokoro", view.Tts.Engine);
        Assert.Equal("alba", view.Tts.PocketVoice);
        Assert.Equal("af_bella", view.Tts.Voice);
    }

    [Fact]
    public void Load_empty_config_uses_kokoro_and_alba_defaults()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("kokoro", cfg.Tts.Engine);
        Assert.Equal("af_heart", cfg.Tts.Voice);
        Assert.Equal("alba", cfg.Tts.PocketVoice);
        Assert.Equal("cuda", cfg.Tts.Device);
    }

    [Fact]
    public void Load_normalizes_engine_and_pocket_voice_case_and_whitespace()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\n"
            + "engine = \"  POCKET_TTS \"\n"
            + "pocket_voice = \"  Marius \"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("pocket_tts", cfg.Tts.Engine);
        Assert.Equal("marius", cfg.Tts.PocketVoice);
    }

    [Theory]
    [InlineData("piper")]
    [InlineData("kokoro_tts")]
    [InlineData("  ")]
    public void Load_invalid_engine_throws_config_validation_exception(string rawEngine)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", $"[tts]\nengine = \"{rawEngine}\"\n");

        ConfigValidationException error = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Contains(
            "tts.engine must be 'kokoro', 'pocket_tts', 'supertonic', or 'zonos'",
            error.Message,
            StringComparison.Ordinal);
        Assert.Contains($"got '{rawEngine.Trim()}'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_unknown_but_well_formed_pocket_voice_falls_back_to_alba()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\nengine = \"pocket_tts\"\npocket_voice = \"cosette\"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("pocket_tts", cfg.Tts.Engine);
        Assert.Equal("alba", cfg.Tts.PocketVoice);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("has space")]
    [InlineData("bad/voice")]
    [InlineData("bad.voice")]
    [InlineData("caf\u00e9")]
    [InlineData("01234567890123456789012345678901234567890123456789012345678901234")]
    public void Load_invalid_pocket_voice_slug_throws_config_validation_exception(string rawVoice)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", $"[tts]\npocket_voice = \"{rawVoice}\"\n");

        ConfigValidationException error = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Contains(
            "tts.pocket_voice must be 1 to 64 characters of [a-z0-9_-]",
            error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Patch_tts_engine_roundtrips_without_restart_and_preserves_voices()
    {
        using var temp = new TempDirectory();
        const string original =
            "[tts]\n"
            + "engine = \"kokoro\"  # keep engine comment\n"
            + "voice = \"af_bella\"\n"
            + "pocket_voice = \"marius\"\n"
            + "device = \"cuda\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Engine = "  POCKET_TTS  " },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("pocket_tts", cfg.Tts.Engine);
        Assert.Equal("af_bella", cfg.Tts.Voice);
        Assert.Equal("marius", cfg.Tts.PocketVoice);
        Assert.Equal("pocket_tts", result.Config.Tts.Engine);
        Assert.Equal("af_bella", result.Config.Tts.Voice);
        Assert.Equal("marius", result.Config.Tts.PocketVoice);

        string updated = File.ReadAllText(path);
        Assert.Contains("engine = \"pocket_tts\"  # keep engine comment", updated, StringComparison.Ordinal);
        Assert.Contains("voice = \"af_bella\"", updated, StringComparison.Ordinal);
        Assert.Contains("pocket_voice = \"marius\"", updated, StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("pocket_tts", reloaded.Tts.Engine);
        Assert.Equal("af_bella", reloaded.Tts.Voice);
        Assert.Equal("marius", reloaded.Tts.PocketVoice);
    }

    [Fact]
    public async Task Patch_tts_pocket_voice_roundtrips_without_restart_and_preserves_kokoro_voice()
    {
        using var temp = new TempDirectory();
        const string original =
            "[tts]\n"
            + "engine = \"pocket_tts\"\n"
            + "voice = \"af_bella\"\n"
            + "pocket_voice = \"alba\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { PocketVoice = " Anna " },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("af_bella", cfg.Tts.Voice);
        Assert.Equal("anna", cfg.Tts.PocketVoice);
        Assert.Equal("af_bella", result.Config.Tts.Voice);
        Assert.Equal("anna", result.Config.Tts.PocketVoice);
        Assert.Contains("pocket_voice = \"anna\"", File.ReadAllText(path), StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("pocket_tts", reloaded.Tts.Engine);
        Assert.Equal("af_bella", reloaded.Tts.Voice);
        Assert.Equal("anna", reloaded.Tts.PocketVoice);
    }

    [Fact]
    public async Task Patch_invalid_engine_throws_and_leaves_config_unchanged()
    {
        using var temp = new TempDirectory();
        const string original = "[tts]\nengine = \"kokoro\"\nvoice = \"af_bella\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException error = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch { Engine = "piper", Voice = "af_nicole" },
            }));

        Assert.Contains(
            "tts.engine must be 'kokoro', 'pocket_tts', 'supertonic', or 'zonos', got 'piper'",
            error.Message,
            StringComparison.Ordinal);
        Assert.Equal("kokoro", cfg.Tts.Engine);
        Assert.Equal("af_bella", cfg.Tts.Voice);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_invalid_pocket_voice_throws_and_leaves_config_unchanged()
    {
        using var temp = new TempDirectory();
        const string original = "[tts]\npocket_voice = \"alba\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException error = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch { PocketVoice = "bad voice" },
            }));

        Assert.Contains(
            "tts.pocket_voice must be 1 to 64 characters of [a-z0-9_-]",
            error.Message,
            StringComparison.Ordinal);
        Assert.Equal("alba", cfg.Tts.PocketVoice);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_unknown_pocket_voice_slug_falls_back_to_alba()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[tts]\npocket_voice = \"alba\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { PocketVoice = "custom_voice" },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("alba", cfg.Tts.PocketVoice);
        Assert.Equal("alba", result.Config.Tts.PocketVoice);
        Assert.Contains("pocket_voice = \"alba\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Patch_tts_device_requires_restart_when_kokoro_is_active()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\nengine = \"kokoro\"\ndevice = \"cuda\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Device = "cpu" },
        });

        Assert.Equal(["tts.device"], result.RestartRequired);
        Assert.Equal("cpu", cfg.Tts.Device);
        Assert.Equal("cpu", new ConfigLoader().Load(path).Tts.Device);
    }

    [Fact]
    public async Task Patch_tts_device_is_persisted_without_restart_when_pocket_tts_is_active()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\nengine = \"pocket_tts\"\ndevice = \"cuda\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Device = "cpu" },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("cpu", cfg.Tts.Device);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("pocket_tts", reloaded.Tts.Engine);
        Assert.Equal("cpu", reloaded.Tts.Device);
    }

    [Fact]
    public async Task Patch_switching_to_pocket_tts_and_changing_device_skips_restart_banner()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\nengine = \"kokoro\"\ndevice = \"cuda\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Engine = "pocket_tts", Device = "cpu" },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("pocket_tts", cfg.Tts.Engine);
        Assert.Equal("cpu", cfg.Tts.Device);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("pocket_tts", reloaded.Tts.Engine);
        Assert.Equal("cpu", reloaded.Tts.Device);
    }

    [Fact]
    public async Task Patch_switching_back_to_kokoro_and_changing_device_reports_restart()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\nengine = \"pocket_tts\"\ndevice = \"cuda\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Engine = "kokoro", Device = "cpu" },
        });

        Assert.Equal(["tts.device"], result.RestartRequired);
        Assert.Equal("kokoro", cfg.Tts.Engine);
        Assert.Equal("cpu", cfg.Tts.Device);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("kokoro", reloaded.Tts.Engine);
        Assert.Equal("cpu", reloaded.Tts.Device);
    }

    [Fact]
    public async Task Patch_switching_engine_alone_never_requires_restart()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[tts]\nengine = \"kokoro\"\ndevice = \"cuda\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult toPocket = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Engine = "pocket_tts" },
        });
        ConfigPatchResult backToKokoro = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Engine = "kokoro" },
        });

        Assert.Empty(toPocket.RestartRequired);
        Assert.Empty(backToKokoro.RestartRequired);
        Assert.Equal("kokoro", cfg.Tts.Engine);
        Assert.Equal("kokoro", new ConfigLoader().Load(path).Tts.Engine);
    }

    [Fact]
    public void Catalog_constants_normalization_and_display_names()
    {
        Assert.Equal("kokoro", TtsEngineCatalog.Kokoro);
        Assert.Equal("pocket_tts", TtsEngineCatalog.PocketTts);
        Assert.Equal(TtsEngineCatalog.Kokoro, TtsEngineCatalog.DefaultEngine);
        Assert.Equal("af_heart", TtsEngineCatalog.DefaultKokoroVoice);
        Assert.Equal("alba", TtsEngineCatalog.DefaultPocketVoice);

        Assert.Equal("kokoro", TtsEngineCatalog.NormalizeKey(null));
        Assert.Equal("kokoro", TtsEngineCatalog.NormalizeKey(""));
        Assert.Equal("kokoro", TtsEngineCatalog.NormalizeKey("   "));
        Assert.Equal("kokoro", TtsEngineCatalog.NormalizeKey("  KOKORO "));
        Assert.Equal("pocket_tts", TtsEngineCatalog.NormalizeKey(" POCKET_TTS "));
        Assert.Equal("unknown", TtsEngineCatalog.NormalizeKey(" UNKNOWN "));

        Assert.True(TtsEngineCatalog.IsKnown("kokoro"));
        Assert.True(TtsEngineCatalog.IsKnown(" POCKET_TTS "));
        Assert.False(TtsEngineCatalog.IsKnown("piper"));
        Assert.False(TtsEngineCatalog.IsKnown(""));
        Assert.True(TtsEngineCatalog.IsPocketTts("pocket_tts"));
        Assert.False(TtsEngineCatalog.IsPocketTts("kokoro"));
        Assert.False(TtsEngineCatalog.IsPocketTts("unknown"));

        Assert.Equal("Kokoro-82M", TtsEngineCatalog.DisplayName("kokoro"));
        Assert.Equal("Kyutai Pocket TTS", TtsEngineCatalog.DisplayName("pocket_tts"));
        Assert.Equal("Kokoro-82M (Fast)", TtsEngineCatalog.OptionLabel("kokoro"));
        Assert.Equal("Kyutai Pocket TTS (Natural)", TtsEngineCatalog.OptionLabel("pocket_tts"));

        Assert.Equal("Kokoro-82M", TtsEngineCatalog.DisplayName("piper"));
        Assert.Null(TtsEngineCatalog.FindDescriptor("piper"));
        Assert.Equal(TtsEngineCatalog.Kokoro, TtsEngineCatalog.GetDescriptor("piper").Key);
    }

    [Fact]
    public void Catalog_exposes_system_usage_metadata_for_all_engines()
    {
        Assert.Equal(4, TtsEngineCatalog.Engines.Count);
        Assert.Equal(
            ["kokoro", "pocket_tts", "supertonic", "zonos"],
            TtsEngineCatalog.Engines.Select(static e => e.Key).ToArray());

        TtsEngineDescriptor kokoro = TtsEngineCatalog.GetDescriptor(TtsEngineCatalog.Kokoro);
        Assert.Equal("Kokoro-82M", kokoro.DisplayName);
        Assert.Equal("Kokoro-82M (Fast)", kokoro.OptionLabel);
        Assert.False(string.IsNullOrWhiteSpace(kokoro.ShortTagline));
        Assert.Equal("~80-320 MB", kokoro.DownloadSizeText);
        Assert.Equal("af_heart", kokoro.DefaultVoiceId);
        Assert.True(kokoro.IsDefault);
        Assert.Empty(kokoro.Voices);
        Assert.False(kokoro.SystemUsage.CpuOnly);
        Assert.True(kokoro.SystemUsage.SupportsCuda);
        Assert.Equal("CPU or CUDA GPU", kokoro.SystemUsage.Compute);
        Assert.False(string.IsNullOrWhiteSpace(kokoro.SystemUsage.Vram));
        Assert.False(string.IsNullOrWhiteSpace(kokoro.SystemUsage.Ram));
        Assert.Equal("CPU or CUDA GPU \u00b7 ~80-320 MB disk", kokoro.SystemUsage.Summary);

        TtsEngineDescriptor pocket = TtsEngineCatalog.GetDescriptor(TtsEngineCatalog.PocketTts);
        Assert.Equal("Kyutai Pocket TTS", pocket.DisplayName);
        Assert.Equal("Kyutai Pocket TTS (Natural)", pocket.OptionLabel);
        Assert.False(string.IsNullOrWhiteSpace(pocket.ShortTagline));
        Assert.Equal("~132 MB (+ ~6 MB/voice)", pocket.DownloadSizeText);
        Assert.Equal("alba", pocket.DefaultVoiceId);
        Assert.False(pocket.IsDefault);
        Assert.True(pocket.SystemUsage.CpuOnly);
        Assert.False(pocket.SystemUsage.SupportsCuda);
        Assert.Equal("CPU only", pocket.SystemUsage.Compute);
        Assert.Equal("0 MB GPU VRAM", pocket.SystemUsage.Vram);
        Assert.Equal("~250-350 MB RAM", pocket.SystemUsage.Ram);
        Assert.Equal(
            "CPU only \u00b7 0 MB GPU VRAM \u00b7 ~250-350 MB RAM \u00b7 ~132 MB disk (+ ~6 MB/voice)",
            pocket.SystemUsage.Summary);

        Assert.Same(pocket, TtsEngineCatalog.FindDescriptor(" POCKET_TTS "));
        Assert.Equal(TtsEngineCatalog.PocketVoices, TtsEngineCatalog.VoicesFor("pocket_tts"));
    }

    [Fact]
    public void Catalog_lists_ten_curated_cc_licensed_pocket_voices_with_alba_default()
    {
        string[] expectedIds =
        [
            "alba",
            "marius",
            "javert",
            "anna",
            "vera",
            "fantine",
            "eponine",
            "azelma",
            "charles",
            "george",
        ];
        Assert.Equal(expectedIds, TtsEngineCatalog.PocketVoiceIds.ToArray());
        Assert.Equal(expectedIds, TtsEngineCatalog.PocketVoices.Select(static v => v.Id).ToArray());
        Assert.Equal(10, TtsEngineCatalog.PocketVoices.Count);

        TtsVoiceDescriptor alba = TtsEngineCatalog.PocketVoices[0];
        Assert.Equal("Alba (Warm Female, Default)", alba.Label);
        Assert.True(alba.IsDefault);
        Assert.Equal("alba", TtsEngineCatalog.DefaultPocketVoice);
        Assert.Single(TtsEngineCatalog.PocketVoices, static voice => voice.IsDefault);

        Assert.Equal("Marius (Calm Male)", TtsEngineCatalog.GetPocketVoice("marius").Label);
        Assert.Equal("Javert (Resonant Male)", TtsEngineCatalog.GetPocketVoice("javert").Label);
        Assert.Equal("Anna (UK Female)", TtsEngineCatalog.GetPocketVoice("anna").Label);
        Assert.Equal("Vera (UK Female)", TtsEngineCatalog.GetPocketVoice("vera").Label);
        Assert.Equal("Fantine (UK Female)", TtsEngineCatalog.GetPocketVoice("fantine").Label);
        Assert.Equal("Eponine (Scottish Female)", TtsEngineCatalog.GetPocketVoice("eponine").Label);
        Assert.Equal("Azelma (Canadian Female)", TtsEngineCatalog.GetPocketVoice("azelma").Label);
        Assert.Equal("Charles (UK Male)", TtsEngineCatalog.GetPocketVoice("charles").Label);
        Assert.Equal("George (US Male)", TtsEngineCatalog.GetPocketVoice("george").Label);

        Assert.All(TtsEngineCatalog.PocketVoices, static voice =>
        {
            Assert.Contains(voice.License, new[] { "CC0 1.0", "CC BY 4.0" });
            Assert.True(voice.ApproxDownloadBytes > 6_000_000);
            Assert.False(string.IsNullOrWhiteSpace(voice.Description));
            Assert.False(string.IsNullOrWhiteSpace(voice.Gender));
            Assert.False(string.IsNullOrWhiteSpace(voice.Accent));
            Assert.False(string.IsNullOrWhiteSpace(voice.Tone));
        });
        Assert.DoesNotContain(TtsEngineCatalog.PocketVoices, static voice => voice.Id is "cosette" or "jean");

        Assert.True(TtsEngineCatalog.IsKnownPocketVoice(" ALBA "));
        Assert.False(TtsEngineCatalog.IsKnownPocketVoice("cosette"));
        Assert.Equal("anna", TtsEngineCatalog.NormalizePocketVoice(" Anna "));
        Assert.Equal("alba", TtsEngineCatalog.NormalizePocketVoice("custom_voice"));
        Assert.Equal("alba", TtsEngineCatalog.NormalizePocketVoice(null));
        Assert.Equal("alba", TtsEngineCatalog.GetPocketVoice("unknown").Id);
    }

    [Fact]
    public void Engine_status_and_snapshot_builder_carry_tts_engine_and_device()
    {
        var defaults = new EngineStatus();
        Assert.Equal("kokoro", defaults.TtsEngine);
        Assert.Equal("cuda", defaults.TtsDevice);

        var cfg = new AppConfig();
        EngineStatus initial = SnapshotBuilder.DefaultEngine(cfg);
        Assert.Equal("kokoro", initial.TtsEngine);
        Assert.Equal("cuda", initial.TtsDevice);

        cfg.Tts.Engine = " POCKET_TTS ";
        cfg.Tts.Device = "cpu";
        EngineStatus pocket = SnapshotBuilder.DefaultEngine(cfg);
        Assert.Equal("pocket_tts", pocket.TtsEngine);
        Assert.Equal("cpu", pocket.TtsDevice);

        EngineStatus cloned = SnapshotBuilder.CloneEngine(pocket);
        Assert.Equal("pocket_tts", cloned.TtsEngine);
        Assert.Equal("cpu", cloned.TtsDevice);
        Assert.NotSame(pocket, cloned);

        EngineStatus legacy = SnapshotBuilder.CloneEngine(new EngineStatus { TtsEngine = "", TtsDevice = "cuda" });
        Assert.Equal("kokoro", legacy.TtsEngine);
    }

    [Fact]
    public void Additive_contracts_keep_existing_tts_and_preview_callers_compiling()
    {
        var request = new VoicePreviewRequest("hello", "af_heart", 1.0);
        Assert.Null(request.Engine);
        var engineRequest = new VoicePreviewRequest("hello", "alba", 1.0, null, "pocket_tts");
        Assert.Equal("pocket_tts", engineRequest.Engine);

        ITextToSpeech minimal = new MinimalTts();
        Assert.Equal("af_heart", minimal.Voice);
        IStreamingTextToSpeech streaming = new MinimalStreamingTts();
        var chunks = new List<SpeechPcm>();
        streaming.SynthesizeStream("hello", "alba", 1.0, chunks.Add, CancellationToken.None);
        Assert.Single(chunks);

        var manager = new FakeModelManager();
        IPocketTtsModelManager contract = manager;
        Assert.Equal(PocketTtsDownloadState.NotDownloaded, contract.GetStatus().State);
        Assert.Equal(0, contract.GetStatus().TotalCoreBytes);
        contract.CancelActiveDownload();
        Assert.Equal(1, manager.CancelCalls);
    }

    private sealed class MinimalTts : ITextToSpeech
    {
        public string Voice => "af_heart";

        public string ConfiguredDevice => "cuda";

        public string ActiveDevice => "cuda";

        public void Warmup()
        {
        }

        public SpeechPcm Synthesize(string text) => new([0.1f], 24000);
    }

    private sealed class MinimalStreamingTts : IStreamingTextToSpeech
    {
        public string Voice => "af_heart";

        public string ConfiguredDevice => "cuda";

        public string ActiveDevice => "cuda";

        public void Warmup()
        {
        }

        public SpeechPcm Synthesize(string text) => new([0.1f], 24000);

        public void SynthesizeStream(
            string text,
            string voice,
            double speed,
            Action<SpeechPcm> onChunk,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            onChunk(new SpeechPcm([0.25f], 24000));
        }
    }

    private sealed class FakeModelManager : IPocketTtsModelManager
    {
        public int CancelCalls { get; private set; }

        public PocketTtsModelStatus GetStatus() =>
            new(PocketTtsDownloadState.NotDownloaded, false, 0, 0, 0.0, []);

        public Task<PocketTtsModelStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            progress?.Report(1.0);
            return Task.FromResult(new PocketTtsModelStatus(PocketTtsDownloadState.Ready, true, 1, 1, 1.0, []));
        }

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            progress?.Report(1.0);
            return Task.FromResult($"voices/{voiceId}.safetensors");
        }

        public void CancelActiveDownload() => CancelCalls++;
    }
}
