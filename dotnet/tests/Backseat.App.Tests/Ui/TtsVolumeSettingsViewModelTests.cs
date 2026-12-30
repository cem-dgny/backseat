using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class TtsVolumeSettingsViewModelTests
{
    [Fact]
    public void Defaults_to_100_percent_and_reports_label()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();

        Assert.Equal(100, vm.TtsVolumePercent);
        Assert.Equal("100%", vm.TtsVolumeLabel);
        Assert.Equal(1.0, vm.Draft!.Tts.Volume, 9);
        Assert.False(vm.IsDirty);
        Assert.Null(vm.BuildPatch());
    }

    [Fact]
    public void Percent_rounds_clamps_updates_draft_and_builds_volume_only_tts_patch()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        vm.TtsVolumePercent = 160;

        Assert.Equal(160, vm.TtsVolumePercent);
        Assert.Equal("160% (Boost)", vm.TtsVolumeLabel);
        Assert.Equal(1.6, vm.Draft!.Tts.Volume, 9);
        Assert.True(vm.IsDirty);
        Assert.Contains(nameof(SettingsViewModel.TtsVolumePercent), changed);
        Assert.Contains(nameof(SettingsViewModel.TtsVolumeLabel), changed);
        ConfigPatch? patch = vm.BuildPatch();
        Assert.NotNull(patch);
        Assert.Null(patch!.Audio);
        TtsConfigPatch tts = Assert.IsType<TtsConfigPatch>(patch.Tts);
        Assert.Equal(1.6, tts.Volume!.Value, 9);
        Assert.Null(tts.Speed);
        Assert.Null(tts.Voice);
        Assert.Null(tts.Device);

        vm.TtsVolumePercent = 150.4;
        Assert.Equal(150, vm.TtsVolumePercent);
        Assert.Equal("150% (Boost)", vm.TtsVolumeLabel);
        Assert.Equal(1.5, vm.Draft.Tts.Volume, 9);

        vm.TtsVolumePercent = 0;
        Assert.Equal(0, vm.TtsVolumePercent);
        Assert.Equal("Muted (0%)", vm.TtsVolumeLabel);
        Assert.Equal(0.0, vm.Draft.Tts.Volume, 9);

        vm.TtsVolumePercent = 250;
        Assert.Equal(200, vm.TtsVolumePercent);
        Assert.Equal("200% (Boost)", vm.TtsVolumeLabel);
        Assert.Equal(2.0, vm.Draft.Tts.Volume, 9);

        vm.TtsVolumePercent = -5;
        Assert.Equal(0, vm.TtsVolumePercent);
        Assert.Equal(0.0, vm.Draft.Tts.Volume, 9);

        vm.TtsVolumePercent = double.NaN;
        Assert.Equal(0, vm.TtsVolumePercent);
        Assert.Equal(0.0, vm.Draft.Tts.Volume, 9);
    }

    [Fact]
    public async Task Save_persists_volume_and_clears_dirty_state()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            autoSaveDebounceDelay: TimeSpan.FromHours(1));

        vm.TtsVolumePercent = 160;
        Assert.True(vm.IsDirty);

        await vm.SaveCommand.ExecuteAsync();

        ConfigPatch patch = Assert.Single(configService.Patches);
        Assert.Equal(1.6, patch.Tts!.Volume!.Value, 9);
        Assert.Equal(1.6, configService.View.Tts.Volume, 9);
        Assert.Equal(160, vm.TtsVolumePercent);
        Assert.Equal("160% (Boost)", vm.TtsVolumeLabel);
        Assert.Equal(1.6, vm.Baseline!.Tts.Volume, 9);
        Assert.Equal(1.6, vm.Draft!.Tts.Volume, 9);
        Assert.False(vm.IsDirty);
        Assert.Equal("Saved", vm.SaveStatusText);
    }

    [Fact]
    public void Revert_restores_persisted_volume_and_label()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
            configureConfig: view => view.Tts.Volume = 1.2);

        Assert.Equal(120, vm.TtsVolumePercent);
        Assert.Equal("120% (Boost)", vm.TtsVolumeLabel);

        vm.TtsVolumePercent = 180;
        Assert.Equal(1.8, vm.Draft!.Tts.Volume, 9);
        Assert.True(vm.IsDirty);

        vm.RevertCommand.Execute(null);

        Assert.Equal(120, vm.TtsVolumePercent);
        Assert.Equal("120% (Boost)", vm.TtsVolumeLabel);
        Assert.Equal(1.2, vm.Draft!.Tts.Volume, 9);
        Assert.False(vm.IsDirty);
        Assert.Null(vm.BuildPatch());
    }

    [Fact]
    public async Task Reset_voice_and_audio_restores_unity_volume()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            configureConfig: view => view.Tts.Volume = 1.6);

        Assert.Equal(160, vm.TtsVolumePercent);
        Assert.Equal("160% (Boost)", vm.TtsVolumeLabel);
        Assert.True(vm.CanResetVoiceAndAudio);

        await ((AsyncRelayCommand)vm.ResetVoiceAndAudioCommand).ExecuteAsync();

        Assert.Equal(1.0, configService.Patches[^1].Tts!.Volume!.Value, 9);
        Assert.Equal(100, vm.TtsVolumePercent);
        Assert.Equal("100%", vm.TtsVolumeLabel);
        Assert.Equal(1.0, vm.Draft!.Tts.Volume, 9);
        Assert.Equal(1.0, vm.Baseline!.Tts.Volume, 9);
        Assert.False(vm.CanResetVoiceAndAudio);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task Load_adopts_external_config_volume_for_hot_reload_parity()
    {
        ConfigView config = SettingsHarness.CreateConfig(view => view.Tts.Volume = 1.75);
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(config);

        Assert.Equal(175, vm.TtsVolumePercent);
        Assert.Equal("175% (Boost)", vm.TtsVolumeLabel);
        Assert.Equal(1.75, vm.Draft!.Tts.Volume, 9);
        Assert.Equal(1.75, vm.Baseline!.Tts.Volume, 9);
        Assert.False(vm.IsDirty);

        configService.View.Tts.Volume = 0.5;
        await vm.LoadAsync();

        Assert.Equal(50, vm.TtsVolumePercent);
        Assert.Equal("50%", vm.TtsVolumeLabel);
        Assert.Equal(0.5, vm.Draft.Tts.Volume, 9);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task Voice_preview_receives_unsaved_draft_volume()
    {
        var preview = new FakeVoicePreviewService();
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            voicePreview: preview,
            voiceCatalog: new FakeVoiceCatalog(),
            autoSaveDebounceDelay: TimeSpan.FromHours(1));
        configService.PatchHandler = patch =>
        {
            FakeConfigService.ApplyPatch(configService.View, patch);
            return Task.FromResult(new ConfigPatchResult
            {
                Config = configService.View,
                RestartRequired = [],
            });
        };

        vm.TtsVolumePercent = 160;
        await vm.ToggleVoicePreviewAsync();

        Assert.Equal(1, preview.PlayCalls);
        Assert.NotNull(preview.LastRequest);
        Assert.Equal(1.6, preview.LastRequest!.Volume, 9);
        Assert.Equal(1.6, configService.Patches[^1].Tts!.Volume!.Value, 9);
    }
}
