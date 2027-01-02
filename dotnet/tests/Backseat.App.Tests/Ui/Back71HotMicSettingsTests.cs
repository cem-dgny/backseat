using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class Back71HotMicSettingsTests
{
    [Fact]
    public void Hot_mic_hotkey_row_binds_validates_autosaves_and_clears()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        KeybindFieldViewModel row = Assert.Single(vm.HotkeyRows, candidate => candidate.Field == "toggle_hot_mic");

        Assert.Equal("Hot Mic", row.Label);
        Assert.Equal("Toggle hands-free open mic on or off", row.Description);
        Assert.Equal("Not set", row.DisplayText);
        Assert.Contains(row, vm.MoreHotkeyRows);

        row.StartCommand.Execute(null);
        Assert.True(row.IsRecording);
        Assert.True(vm.HandleKeyInput("H", ctrl: true, shift: false, alt: true));

        Assert.False(row.IsRecording);
        Assert.Null(row.Error);
        Assert.Equal("CTRL+ALT+H", row.Binding);
        Assert.Equal("CTRL+ALT+H", vm.Draft!.Hotkeys.ToggleHotMic);
        Assert.False(vm.IsDirty);
        ConfigPatch saved = Assert.Single(configService.Patches);
        Assert.Equal(
            "CTRL+ALT+H",
            Assert.IsType<HotkeysConfigPatch>(saved.Hotkeys).ToggleHotMic);

        row.StartCommand.Execute(null);
        Assert.True(vm.HandleKeyInput("F9", ctrl: false, shift: false, alt: false));
        Assert.False(row.IsRecording);
        Assert.NotNull(row.Error);
        Assert.Contains("hotkeys.toggle_hot_mic", row.Error, StringComparison.Ordinal);
        Assert.Contains("duplicates hotkeys.ptt_vision", row.Error, StringComparison.Ordinal);
        Assert.Equal("CTRL+ALT+H", row.Binding);
        Assert.Single(configService.Patches);

        row.ClearCommand.Execute(null);
        Assert.Equal(string.Empty, row.Binding);
        Assert.Equal("Not set", row.DisplayText);
        Assert.Equal(string.Empty, vm.Draft.Hotkeys.ToggleHotMic);
        ConfigPatch cleared = configService.Patches[^1];
        Assert.Equal(
            string.Empty,
            Assert.IsType<HotkeysConfigPatch>(cleared.Hotkeys).ToggleHotMic);
    }
}
