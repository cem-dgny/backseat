using Backseat.App.ViewModels;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class KeybindRecorderTests
{
    private static KeybindFieldViewModel Row(SettingsViewModel vm, string field)
    {
        return vm.HotkeyRows.Single(row => row.Field == field);
    }

    [Fact]
    public void Clicking_row_enters_recording_and_normal_key_commits_binding()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        KeybindFieldViewModel row = Row(vm, "ptt_voice_only");
        Assert.Equal("Not set", row.DisplayText);
        Assert.False(row.HasBinding);
        Assert.False(row.CanClear);
        Assert.False(vm.IsDirty);

        row.StartCommand.Execute(null);

        Assert.True(row.IsRecording);
        Assert.True(vm.Recorder.IsRecording);
        Assert.Equal("ptt_voice_only", vm.Recorder.RecordingField);
        Assert.Equal("Press key or mouse button...", row.DisplayText);
        Assert.Contains("Press key or mouse button...", row.AutomationName);

        bool handled = vm.HandleKeyInput("F7", ctrl: false, shift: false, alt: false);

        Assert.True(handled);
        Assert.False(row.IsRecording);
        Assert.False(vm.Recorder.IsRecording);
        Assert.Equal("F7", row.Binding);
        Assert.Equal("F7", row.DisplayText);
        Assert.True(row.HasBinding);
        Assert.True(row.CanClear);
        Assert.Null(row.Error);
        Assert.Equal("F7", vm.Draft!.Hotkeys.PttVoiceOnly);
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSave);
        Assert.Null(vm.BuildPatch());

        ConfigPatch sent = Assert.Single(configService.Patches);
        HotkeysConfigPatch hotkeys = Assert.IsType<HotkeysConfigPatch>(sent.Hotkeys);
        Assert.Equal("F7", hotkeys.PttVoiceOnly);
        Assert.Null(hotkeys.PttVision);
    }

    [Fact]
    public void Modifier_chords_capture_in_canonical_order()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        KeybindFieldViewModel row = Row(vm, "switch_profile");
        row.StartCommand.Execute(null);

        vm.HandleKeyInput("K", ctrl: true, shift: true, alt: false);

        Assert.Equal("CTRL+SHIFT+K", row.Binding);
        Assert.Equal("CTRL+SHIFT+K", vm.Draft!.Hotkeys.SwitchProfile);

        row = Row(vm, "ptt_voice_only");
        row.StartCommand.Execute(null);
        vm.HandleKeyInput("C", ctrl: true, shift: false, alt: true);
        Assert.Equal("CTRL+ALT+C", row.Binding);

        row = Row(vm, "ptt_voice_only");
        row.StartCommand.Execute(null);
        vm.HandleKeyInput("C", ctrl: false, shift: true, alt: true);
        Assert.Equal("SHIFT+ALT+C", row.Binding);
    }

    [Fact]
    public void Mouse_buttons_map_to_mbutton_mouse4_and_mouse5()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        KeybindFieldViewModel row = Row(vm, "ptt_voice_only");

        row.StartCommand.Execute(null);
        Assert.True(vm.HandleMouseDown(1, ctrl: false, shift: false, alt: false));
        Assert.Equal("MBUTTON", row.Binding);

        row = Row(vm, "ptt_voice_only");
        row.StartCommand.Execute(null);
        vm.HandleMouseDown(3, ctrl: false, shift: false, alt: false);
        Assert.Equal("MOUSE4", row.Binding);

        row = Row(vm, "ptt_voice_only");
        row.StartCommand.Execute(null);
        vm.HandleMouseDown(4, ctrl: true, shift: false, alt: true);
        Assert.Equal("CTRL+ALT+MOUSE5", row.Binding);

        row = Row(vm, "ptt_voice_only");
        row.StartCommand.Execute(null);
        vm.HandleMouseDown(2, ctrl: false, shift: false, alt: false);
        Assert.True(row.IsRecording);
        Assert.Equal("CTRL+ALT+MOUSE5", row.Binding);
    }

    [Fact]
    public void Left_click_on_keybind_control_is_ignored_and_left_click_elsewhere_cancels()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        KeybindFieldViewModel row = Row(vm, "ptt_vision");

        row.StartCommand.Execute(null);
        Assert.True(vm.HandleMouseDown(0, ctrl: false, shift: false, alt: false, onKeybindControl: true));
        Assert.True(row.IsRecording);
        Assert.Equal("F9", row.Binding);

        Assert.True(vm.HandleMouseDown(0, ctrl: false, shift: false, alt: false, onKeybindControl: false));
        Assert.False(row.IsRecording);
        Assert.Equal("F9", row.Binding);
        Assert.Null(row.Error);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public void Modifier_only_unknown_keys_and_auto_repeat_are_ignored_while_capturing()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        KeybindFieldViewModel row = Row(vm, "ptt_voice_only");
        row.StartCommand.Execute(null);

        foreach (string key in new[] { "LeftCtrl", "RightCtrl", "LeftShift", "RightShift", "LeftAlt", "RightAlt", "LWin", "RWin", "OemPlus", "Return" })
        {
            Assert.True(vm.HandleKeyInput(key, ctrl: false, shift: false, alt: false));
            Assert.True(row.IsRecording);
            Assert.Equal("Press key or mouse button...", row.DisplayText);
            Assert.Equal(string.Empty, row.Binding);
        }

        Assert.True(vm.HandleKeyInput("F7", ctrl: false, shift: false, alt: false, isRepeat: true));
        Assert.True(row.IsRecording);
        Assert.Equal("Press key or mouse button...", row.DisplayText);
        Assert.Equal(string.Empty, row.Binding);

        Assert.True(vm.HandleKeyInput("F7", ctrl: false, shift: false, alt: false));
        Assert.False(row.IsRecording);
        Assert.Equal("F7", row.Binding);
    }

    [Fact]
    public void Escape_cancels_and_restores_prior_binding_and_HandleEscape_reports_consumption()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        KeybindFieldViewModel row = Row(vm, "ptt_vision");

        Assert.False(vm.HandleEscape());

        row.StartCommand.Execute(null);
        Assert.True(vm.HandleKeyInput("Escape", ctrl: false, shift: false, alt: false));
        Assert.False(row.IsRecording);
        Assert.Equal("F9", row.Binding);
        Assert.False(vm.IsDirty);
        Assert.Null(row.Error);
        Assert.False(vm.HandleEscape());

        row.StartCommand.Execute(null);
        Assert.True(vm.HandleEscape());
        Assert.False(row.IsRecording);
        Assert.Equal("F9", row.Binding);
        Assert.False(vm.IsDirty);
        Assert.False(vm.HandleEscape());

        vm.OpenSection(SettingsSection.Hotkeys);
        row.StartCommand.Execute(null);
        Assert.True(vm.HandleEscape());
        Assert.False(row.IsRecording);
        Assert.Equal(SettingsSection.Hotkeys, vm.ActiveSection);
        Assert.True(vm.HandleEscape());
        Assert.Equal(SettingsSection.Overview, vm.ActiveSection);
        Assert.False(vm.HandleEscape());
    }

    [Fact]
    public void Conflict_shows_inline_error_exits_recording_and_disables_save()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            autoSaveDebounceDelay: TimeSpan.FromHours(1));
        vm.TtsSpeedText = "1.25";
        Assert.True(vm.IsDirty);
        Assert.True(vm.CanSave);

        KeybindFieldViewModel row = Row(vm, "switch_profile");
        row.StartCommand.Execute(null);
        Assert.False(vm.CanSave);

        vm.HandleKeyInput("F9", ctrl: false, shift: false, alt: false);

        Assert.False(row.IsRecording);
        Assert.Equal("CTRL+SHIFT+P", row.Binding);
        Assert.Equal("CTRL+SHIFT+P", vm.Draft!.Hotkeys.SwitchProfile);
        Assert.True(row.HasError);
        Assert.NotNull(row.Error);
        Assert.Contains("duplicates hotkeys.ptt_vision", row.Error);
        Assert.True(vm.HasValidationErrors);
        Assert.False(vm.CanSave);
        Assert.False(vm.SaveCommand.CanExecute(null));

        row.StartCommand.Execute(null);
        Assert.Null(row.Error);
        Assert.True(row.IsRecording);
        Assert.False(vm.CanSave);

        vm.HandleKeyInput("K", ctrl: true, shift: true, alt: true);
        Assert.False(row.IsRecording);
        Assert.Null(row.Error);
        Assert.Equal("CTRL+SHIFT+ALT+K", row.Binding);
        Assert.Equal("CTRL+SHIFT+ALT+K", vm.Draft.Hotkeys.SwitchProfile);
        Assert.False(vm.HasValidationErrors);
        Assert.Equal("Saved", vm.SaveStatusText);
        HotkeysConfigPatch saved = Assert.IsType<HotkeysConfigPatch>(configService.Patches[^1].Hotkeys);
        Assert.Equal("CTRL+SHIFT+ALT+K", saved.SwitchProfile);
    }

    [Fact]
    public void Clear_button_empties_binding_and_resolves_conflict_error()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        KeybindFieldViewModel row = Row(vm, "ptt_vision");
        Assert.True(row.CanClear);
        Assert.True(row.ClearCommand.CanExecute(null));

        row.StartCommand.Execute(null);
        vm.HandleKeyInput("F8", ctrl: false, shift: false, alt: false);
        Assert.True(row.HasError);
        Assert.False(vm.CanSave);

        row.ClearCommand.Execute(null);

        Assert.False(row.IsRecording);
        Assert.Equal(string.Empty, row.Binding);
        Assert.Equal("Not set", row.DisplayText);
        Assert.False(row.HasBinding);
        Assert.False(row.CanClear);
        Assert.False(row.ClearCommand.CanExecute(null));
        Assert.Null(row.Error);
        Assert.False(vm.HasValidationErrors);
        Assert.Equal(string.Empty, vm.Draft!.Hotkeys.PttVision);
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSave);

        ConfigPatch sent = Assert.Single(configService.Patches);
        HotkeysConfigPatch hotkeys = Assert.IsType<HotkeysConfigPatch>(sent.Hotkeys);
        Assert.Equal(string.Empty, hotkeys.PttVision);
        Assert.Null(hotkeys.PttClipboard);
    }

    [Fact]
    public void Clear_button_while_recording_stops_capture_and_empties_binding()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        KeybindFieldViewModel row = Row(vm, "ptt_vision");
        row.StartCommand.Execute(null);
        Assert.True(row.IsRecording);
        Assert.False(row.CanClear);

        vm.HotkeyRows.Single(r => r.Field == "ptt_vision").ClearCommand.Execute(null);

        Assert.False(row.IsRecording);
        Assert.False(vm.Recorder.IsRecording);
        Assert.Equal(string.Empty, row.Binding);
        Assert.Equal(string.Empty, vm.Draft!.Hotkeys.PttVision);
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSave);
        ConfigPatch sent = Assert.Single(configService.Patches);
        Assert.Equal(string.Empty, Assert.IsType<HotkeysConfigPatch>(sent.Hotkeys).PttVision);
    }

    [Fact]
    public void Starting_capture_on_another_row_stops_previous_recording()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        KeybindFieldViewModel first = Row(vm, "ptt_vision");
        KeybindFieldViewModel second = Row(vm, "ptt_clipboard");

        first.StartCommand.Execute(null);
        Assert.True(first.IsRecording);

        second.StartCommand.Execute(null);
        Assert.False(first.IsRecording);
        Assert.True(second.IsRecording);
        Assert.Equal("ptt_clipboard", vm.Recorder.RecordingField);

        vm.HandleKeyInput("F7", ctrl: false, shift: false, alt: false);
        Assert.False(second.IsRecording);
        Assert.Equal("F7", second.Binding);
        Assert.Equal("F9", first.Binding);
    }
}
