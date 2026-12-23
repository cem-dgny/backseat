using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class SpeechDeviceConfigTests
{
    [Fact]
    public async Task Patch_stt_device_cuda_to_cpu_persists_and_marks_restart_required()
    {
        using var temp = new TempDirectory();
        const string original =
            "[stt]\n"
            + "model = \"large-v3-turbo\"\n"
            + "device = \"cuda\"  # keep device comment\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Stt = new SttConfigPatch { Device = "cpu" },
        });

        Assert.Equal(["stt.device"], result.RestartRequired);
        Assert.Equal("cpu", cfg.Stt.Device);
        Assert.Equal("cpu", result.Config.Stt.Device);
        Assert.Equal("cpu", service.GetView().Stt.Device);

        string updated = File.ReadAllText(path);
        Assert.Contains("device = \"cpu\"  # keep device comment", updated, StringComparison.Ordinal);
        Assert.Contains("model = \"large-v3-turbo\"", updated, StringComparison.Ordinal);
        Assert.Equal(1, updated.Count(static c => c == '#'));
        Assert.Equal("cpu", new ConfigLoader().Load(path).Stt.Device);
    }

    [Fact]
    public async Task Patch_tts_device_cuda_to_cpu_persists_and_marks_restart_required()
    {
        using var temp = new TempDirectory();
        const string original =
            "[tts]\n"
            + "voice = \"af_heart\"\n"
            + "device = \"cuda\"  # tts device\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Voice = "af_bella", Device = "cpu" },
        });

        Assert.Equal(["tts.device"], result.RestartRequired);
        Assert.Equal("cpu", cfg.Tts.Device);
        Assert.Equal("af_bella", cfg.Tts.Voice);
        Assert.Equal("cpu", result.Config.Tts.Device);
        Assert.Equal("af_bella", result.Config.Tts.Voice);

        string updated = File.ReadAllText(path);
        Assert.Contains("device = \"cpu\"  # tts device", updated, StringComparison.Ordinal);
        Assert.Contains("voice = \"af_bella\"", updated, StringComparison.Ordinal);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("cpu", reloaded.Tts.Device);
        Assert.Equal("af_bella", reloaded.Tts.Voice);
    }

    [Fact]
    public async Task Patch_stt_device_cpu_to_cuda_trims_and_lowercases_value()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[stt]\ndevice = \"cpu\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Stt = new SttConfigPatch { Device = "  CUDA  " },
        });

        Assert.Equal(["stt.device"], result.RestartRequired);
        Assert.Equal("cuda", cfg.Stt.Device);
        Assert.Equal("cuda", result.Config.Stt.Device);
        Assert.Contains("device = \"cuda\"", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal("cuda", new ConfigLoader().Load(path).Stt.Device);
    }

    [Fact]
    public async Task Patch_tts_device_trims_and_lowercases_value()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[tts]\ndevice = \"cuda\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Device = "\tCPU\t" },
        });

        Assert.Equal(["tts.device"], result.RestartRequired);
        Assert.Equal("cpu", cfg.Tts.Device);
        Assert.Equal("cpu", result.Config.Tts.Device);
        Assert.Contains("device = \"cpu\"", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal("cpu", new ConfigLoader().Load(path).Tts.Device);
    }

    [Fact]
    public async Task Patch_both_devices_reports_canonical_restart_order()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Device = "cpu" },
            Stt = new SttConfigPatch { Device = "cpu" },
        });

        Assert.Equal(["stt.device", "tts.device"], result.RestartRequired);
        Assert.Equal("cpu", cfg.Stt.Device);
        Assert.Equal("cpu", cfg.Tts.Device);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("cpu", reloaded.Stt.Device);
        Assert.Equal("cpu", reloaded.Tts.Device);
    }

    [Fact]
    public async Task Patch_unchanged_devices_is_a_suppressed_noop()
    {
        using var temp = new TempDirectory();
        const string original =
            "[stt]\n"
            + "device = \"cuda\"  # stt device\n"
            + "\n"
            + "[tts]\n"
            + "device = \"cuda\"  # tts device\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Stt = new SttConfigPatch { Device = " CUDA " },
            Tts = new TtsConfigPatch { Device = "cuda" },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("cuda", cfg.Stt.Device);
        Assert.Equal("cuda", cfg.Tts.Device);
        Assert.Equal("cuda", result.Config.Stt.Device);
        Assert.Equal("cuda", result.Config.Tts.Device);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_unchanged_device_does_not_mask_other_changes_or_restart_keys()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[stt]\ndevice = \"cuda\"\n\n[tts]\ndevice = \"cuda\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Stt = new SttConfigPatch { Device = "cuda" },
            Tts = new TtsConfigPatch { Device = "cpu", Speed = 1.25 },
        });

        Assert.Equal(["tts.device"], result.RestartRequired);
        Assert.Equal("cuda", cfg.Stt.Device);
        Assert.Equal("cpu", cfg.Tts.Device);
        Assert.Equal(1.25, cfg.Tts.Speed);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("cuda", reloaded.Stt.Device);
        Assert.Equal("cpu", reloaded.Tts.Device);
        Assert.Equal(1.25, reloaded.Tts.Speed);
    }

    [Theory]
    [InlineData("stt", "mps")]
    [InlineData("stt", "")]
    [InlineData("stt", "gpu")]
    [InlineData("tts", "mps")]
    [InlineData("tts", "  ")]
    public async Task Patch_rejects_invalid_device_values_without_changes(string section, string value)
    {
        using var temp = new TempDirectory();
        const string original =
            "[stt]\ndevice = \"cuda\"\n\n[tts]\ndevice = \"cuda\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatch patch = section == "stt"
            ? new ConfigPatch
            {
                Stt = new SttConfigPatch { Device = value },
                Tts = new TtsConfigPatch { Voice = "af_bella" },
            }
            : new ConfigPatch
            {
                Tts = new TtsConfigPatch { Voice = "af_bella", Device = value },
            };

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(patch));

        Assert.Contains($"{section}.device must be 'cuda' or 'cpu', got '{value}'", ex.Message, StringComparison.Ordinal);
        Assert.Equal("cuda", cfg.Stt.Device);
        Assert.Equal("cuda", cfg.Tts.Device);
        Assert.Equal("af_heart", cfg.Tts.Voice);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_devices_preserves_real_config_example_comments_and_roundtrips()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("config.toml");
        File.Copy(ConfigTestSupport.ExampleConfigPath, path);
        string original = File.ReadAllText(path);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Stt = new SttConfigPatch { Device = "cpu" },
            Tts = new TtsConfigPatch { Device = "cpu" },
        });

        Assert.Equal(["stt.device", "tts.device"], result.RestartRequired);
        string updated = File.ReadAllText(path);
        Assert.Equal(60, original.Count(static c => c == '#'));
        Assert.Equal(original.Count(static c => c == '#'), updated.Count(static c => c == '#'));

        string[] oldLines = original.Split('\n');
        string[] newLines = updated.Split('\n');
        Assert.Equal(oldLines.Length, newLines.Length);
        int changed = 0;
        for (int i = 0; i < oldLines.Length; i++)
        {
            if (oldLines[i].Contains("device = \"cuda\"", StringComparison.Ordinal))
            {
                Assert.Equal(
                    oldLines[i].Replace("device = \"cuda\"", "device = \"cpu\"", StringComparison.Ordinal),
                    newLines[i]);
                changed++;
            }
            else
            {
                Assert.Equal(oldLines[i], newLines[i]);
            }
        }

        Assert.Equal(2, changed);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("cpu", reloaded.Stt.Device);
        Assert.Equal("cpu", reloaded.Tts.Device);
    }
}
