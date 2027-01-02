using System.IO;
using Backseat.App.Services;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.State;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class HotMicToggleTests
{
    [Fact]
    public async Task Toggle_from_hold_switches_open_mic_on_and_restores_hold()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", string.Empty);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);
        var store = new UiWindowStateStore(temp.Combine("state"));
        var toggle = new HotMicToggle(service, store);

        Assert.False(toggle.IsOn);

        HotMicToggleResult on = await toggle.ToggleAsync();
        Assert.True(on.IsOn);
        Assert.Equal("open_mic", on.RecordingMode);
        Assert.Equal("open_mic", cfg.Audio.RecordingMode);
        Assert.Equal("hold", store.Load().State.PreviousRecordingMode);
        Assert.Equal("open_mic", new ConfigLoader().Load(path).Audio.RecordingMode);

        HotMicToggleResult off = await toggle.ToggleAsync();
        Assert.False(off.IsOn);
        Assert.Equal("hold", off.RecordingMode);
        Assert.Equal("hold", cfg.Audio.RecordingMode);
    }

    [Fact]
    public async Task Toggle_from_tap_silence_remembers_fallback_across_restart()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", string.Empty);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);
        await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { RecordingMode = "tap_silence" },
        });
        var store = new UiWindowStateStore(temp.Combine("state"));
        var toggle = new HotMicToggle(service, store);

        await toggle.ToggleAsync();

        Assert.Equal("open_mic", cfg.Audio.RecordingMode);
        Assert.Equal("tap_silence", store.Load().State.PreviousRecordingMode);

        var restarted = new HotMicToggle(service, store);
        HotMicToggleResult off = await restarted.ToggleAsync();

        Assert.False(off.IsOn);
        Assert.Equal("tap_silence", off.RecordingMode);
        Assert.Equal("tap_silence", cfg.Audio.RecordingMode);
    }

    [Fact]
    public async Task Persisted_invalid_fallback_defaults_to_hold()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", string.Empty);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);
        await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { RecordingMode = "open_mic" },
        });
        var store = new UiWindowStateStore(temp.Combine("state"));
        Assert.True(store.Save(new UiWindowState { PreviousRecordingMode = "open_mic" }));
        var toggle = new HotMicToggle(service, store);

        HotMicToggleResult off = await toggle.ToggleAsync();

        Assert.False(off.IsOn);
        Assert.Equal("hold", cfg.Audio.RecordingMode);
    }

    [Fact]
    public async Task Failed_patches_keep_current_mode_and_remembered_fallback()
    {
        using var temp = new TempDirectory();
        var store = new UiWindowStateStore(temp.Combine("state"));
        Assert.True(store.Save(new UiWindowState { PreviousRecordingMode = "tap_silence" }));
        var openConfig = new InMemoryConfigService("open_mic");
        var openToggle = new HotMicToggle(openConfig, store);

        openConfig.FailPatches = true;
        await Assert.ThrowsAsync<IOException>(() => openToggle.ToggleAsync());

        Assert.True(openToggle.IsOn);
        Assert.Equal("open_mic", openConfig.Config.Audio.RecordingMode);
        Assert.Equal("tap_silence", store.Load().State.PreviousRecordingMode);

        openConfig.FailPatches = false;
        HotMicToggleResult off = await openToggle.ToggleAsync();
        Assert.False(off.IsOn);
        Assert.Equal("tap_silence", openConfig.Config.Audio.RecordingMode);

        var holdConfig = new InMemoryConfigService("hold");
        var holdToggle = new HotMicToggle(holdConfig, store);
        holdConfig.FailPatches = true;
        await Assert.ThrowsAsync<IOException>(() => holdToggle.ToggleAsync());
        Assert.False(holdToggle.IsOn);
        Assert.Equal("hold", holdConfig.Config.Audio.RecordingMode);
        Assert.Equal("tap_silence", store.Load().State.PreviousRecordingMode);
    }

    private sealed class InMemoryConfigService : IConfigService
    {
        public InMemoryConfigService(string recordingMode)
        {
            Config = new AppConfig();
            Config.Audio.RecordingMode = recordingMode;
        }

        public AppConfig Config { get; }

        public bool FailPatches { get; set; }

        public ConfigView GetView() => ConfigService.ToView(Config);

        public Task<ConfigPatchResult> PatchAsync(ConfigPatch patch)
        {
            if (FailPatches)
            {
                throw new IOException("Simulated patch failure.");
            }

            if (patch.Audio?.RecordingMode is string mode)
            {
                Config.Audio.RecordingMode = mode;
            }

            return Task.FromResult(new ConfigPatchResult
            {
                Config = GetView(),
                RestartRequired = [],
            });
        }
    }
}
