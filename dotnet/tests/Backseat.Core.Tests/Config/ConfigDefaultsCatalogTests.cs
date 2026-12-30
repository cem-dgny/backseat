using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class ConfigDefaultsCatalogTests
{
    public static TheoryData<string> AiAndModelFields()
    {
        var data = new TheoryData<string>();
        data.Add("llm.provider");
        data.Add("llm.model");
        data.Add("llm.effort");
        data.Add("llm.max_turns");
        data.Add("llm.idle_reset_seconds");
        data.Add("llm.auto_compact");
        data.Add("llm.compact_at_turns");
        data.Add("llm.compact_idle_seconds");
        data.Add("llm.compact_timeout_seconds");
        data.Add("llm.compact_barge_wait_ms");
        data.Add("llm.compact_prewarm");
        data.Add("memory.enabled");
        data.Add("memory.auto_capture");
        data.Add("memory.confirm_mass_changes");
        data.Add("memory.handoff_max_age_hours");
        data.Add("memory.history_limit");
        data.Add("screen.max_width");
        return data;
    }

    public static TheoryData<string> VoiceAndAudioFields()
    {
        var data = new TheoryData<string>();
        data.Add("audio.input_device");
        data.Add("audio.output_device");
        data.Add("audio.chimes_enabled");
        data.Add("audio.chimes_volume");
        data.Add("audio.tts_muted");
        data.Add("audio.min_hold_ms");
        data.Add("audio.max_record_s");
        data.Add("audio.recording_mode");
        data.Add("audio.silence_stop_ms");
        data.Add("audio.silence_threshold_rms");
        data.Add("audio.min_speech_ms");
        data.Add("audio.no_speech_timeout_ms");
        data.Add("audio.silence_detector");
        data.Add("audio.vad_threshold");
        data.Add("stt.device");
        data.Add("tts.engine");
        data.Add("tts.voice");
        data.Add("tts.pocket_voice");
        data.Add("tts.speed");
        data.Add("tts.volume");
        data.Add("tts.device");
        data.Add("ui.speak_typed_replies");
        return data;
    }

    public static TheoryData<string> KeyboardHotkeyFields()
    {
        var data = new TheoryData<string>();
        data.Add("hotkeys.ptt_vision");
        data.Add("hotkeys.ptt_clipboard");
        data.Add("hotkeys.ptt_voice_only");
        data.Add("hotkeys.conversation");
        data.Add("hotkeys.stop_speaking");
        data.Add("hotkeys.snap_vision");
        data.Add("hotkeys.snap_clipboard");
        data.Add("hotkeys.switch_profile");
        data.Add("hotkeys.reset_memory");
        data.Add("hotkeys.save_gear");
        data.Add("hotkeys.compact_session");
        return data;
    }

    public static TheoryData<string> ControllerHotkeyFields()
    {
        var data = new TheoryData<string>();
        data.Add("controller_hotkeys.enabled");
        data.Add("controller_hotkeys.device_mode");
        data.Add("controller_hotkeys.device_slot");
        data.Add("controller_hotkeys.glyph_style");
        data.Add("controller_hotkeys.activation_mode");
        data.Add("controller_hotkeys.hold_threshold_ms");
        data.Add("controller_hotkeys.voice_trigger_mode");
        data.Add("controller_hotkeys.poll_hz");
        data.Add("controller_hotkeys.conversation");
        data.Add("controller_hotkeys.ptt_vision");
        data.Add("controller_hotkeys.ptt_clipboard");
        data.Add("controller_hotkeys.ptt_voice_only");
        data.Add("controller_hotkeys.stop_speaking");
        data.Add("controller_hotkeys.toggle_mute");
        data.Add("controller_hotkeys.snap_vision");
        return data;
    }

    public static TheoryData<string> GamesAndProfilesFields()
    {
        var data = new TheoryData<string>();
        data.Add("poe2.enabled");
        data.Add("poe2.client_log_path");
        data.Add("poe2.auto_stage_copied_items");
        data.Add("poe2.pob2_build_path");
        data.Add("poe2.require_poe2_item_on_f10");
        return data;
    }

    public static TheoryData<string> SystemAndHealthFields()
    {
        var data = new TheoryData<string>();
        data.Add("ui.minimize_to_tray");
        data.Add("ui.close_to_tray");
        return data;
    }

    [Fact]
    public void Fresh_config_views_report_all_section_checks_as_default()
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out _);

        ConfigView freshAppConfig = ConfigService.ToView(new AppConfig());
        ConfigView freshCatalogView = ConfigDefaultsCatalog.CreateDefaultView();
        ConfigView freshServiceView = service.GetView();

        AssertAllSectionsDefault(freshAppConfig);
        AssertAllSectionsDefault(freshCatalogView);
        AssertAllSectionsDefault(freshServiceView);

        ConfigView view = freshCatalogView;
        Assert.Equal("F9", view.Hotkeys.PttVision);
        Assert.Equal("", view.Hotkeys.PttClipboard);
        Assert.Equal("F8", view.Hotkeys.Conversation);
        Assert.False(view.ControllerHotkeys.Enabled);
        Assert.Equal(1600, view.Screen.MaxWidth);
        Assert.Equal("kokoro", view.Tts.Engine);
        Assert.Equal("af_heart", view.Tts.Voice);
        Assert.Equal("alba", view.Tts.PocketVoice);
        Assert.Equal("cuda", view.Tts.Device);
    }

    [Theory]
    [MemberData(nameof(AiAndModelFields))]
    public async Task Any_ai_and_model_field_change_is_detected_and_reset_restores_defaults(string field)
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildSingleFieldPatch(field));
        ConfigView modified = service.GetView();

        Assert.False(ConfigDefaultsCatalog.IsAiAndModelDefault(modified), $"{field} should flip AI and model default.");
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsHotkeysDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(modified));

        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildAiAndModelResetPatch());

        Assert.True(ConfigDefaultsCatalog.IsAiAndModelDefault(reset.Config));
        Assert.True(ConfigDefaultsCatalog.IsAiAndModelDefault(service.GetView()));
        AssertAllSectionsDefault(ConfigService.ToView(new ConfigLoader().Load(path)));
    }

    [Theory]
    [MemberData(nameof(VoiceAndAudioFields))]
    public async Task Any_voice_and_audio_field_change_is_detected_and_reset_restores_defaults(string field)
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildSingleFieldPatch(field));
        ConfigView modified = service.GetView();

        Assert.False(
            ConfigDefaultsCatalog.IsVoiceAndAudioDefault(modified),
            $"{field} should flip voice and audio default.");
        Assert.True(ConfigDefaultsCatalog.IsAiAndModelDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsHotkeysDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(modified));

        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildVoiceAndAudioResetPatch());

        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(reset.Config));
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(service.GetView()));
        AssertAllSectionsDefault(ConfigService.ToView(new ConfigLoader().Load(path)));
    }

    [Theory]
    [MemberData(nameof(KeyboardHotkeyFields))]
    public async Task Any_keyboard_hotkey_field_change_is_detected_and_reset_restores_defaults(string field)
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildSingleFieldPatch(field));
        ConfigView modified = service.GetView();

        Assert.False(
            ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(modified),
            $"{field} should flip keyboard hotkeys default.");
        Assert.False(ConfigDefaultsCatalog.IsHotkeysDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsControllerHotkeysDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsAiAndModelDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(modified));

        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildKeyboardHotkeysResetPatch());

        Assert.True(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(reset.Config));
        Assert.True(ConfigDefaultsCatalog.IsHotkeysDefault(reset.Config));
        Assert.True(ConfigDefaultsCatalog.IsHotkeysDefault(service.GetView()));
        AssertAllSectionsDefault(ConfigService.ToView(new ConfigLoader().Load(path)));
    }

    [Theory]
    [MemberData(nameof(ControllerHotkeyFields))]
    public async Task Any_controller_hotkey_field_change_is_detected_and_reset_restores_defaults(string field)
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildSingleFieldPatch(field));
        ConfigView modified = service.GetView();

        Assert.False(
            ConfigDefaultsCatalog.IsControllerHotkeysDefault(modified),
            $"{field} should flip controller hotkeys default.");
        Assert.False(ConfigDefaultsCatalog.IsHotkeysDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsAiAndModelDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(modified));

        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildControllerHotkeysResetPatch());

        Assert.True(ConfigDefaultsCatalog.IsControllerHotkeysDefault(reset.Config));
        Assert.True(ConfigDefaultsCatalog.IsHotkeysDefault(reset.Config));
        Assert.True(ConfigDefaultsCatalog.IsHotkeysDefault(service.GetView()));
        AssertAllSectionsDefault(ConfigService.ToView(new ConfigLoader().Load(path)));
    }

    [Theory]
    [MemberData(nameof(GamesAndProfilesFields))]
    public async Task Any_games_and_profiles_field_change_is_detected_and_reset_restores_defaults(string field)
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildSingleFieldPatch(field));
        ConfigView modified = service.GetView();

        Assert.False(
            ConfigDefaultsCatalog.IsGamesAndProfilesDefault(modified),
            $"{field} should flip games and profiles default.");
        Assert.True(ConfigDefaultsCatalog.IsAiAndModelDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsHotkeysDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(modified));

        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildGamesAndProfilesResetPatch());

        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(reset.Config));
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(service.GetView()));
        AssertAllSectionsDefault(ConfigService.ToView(new ConfigLoader().Load(path)));
    }

    [Theory]
    [MemberData(nameof(SystemAndHealthFields))]
    public async Task Any_system_and_health_field_change_is_detected_and_reset_restores_defaults(string field)
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildSingleFieldPatch(field));
        ConfigView modified = service.GetView();

        Assert.False(
            ConfigDefaultsCatalog.IsSystemAndHealthDefault(modified),
            $"{field} should flip system and health default.");
        Assert.True(ConfigDefaultsCatalog.IsAiAndModelDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsHotkeysDefault(modified));
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(modified));

        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildSystemAndHealthResetPatch());

        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(reset.Config));
        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(service.GetView()));
        AssertAllSectionsDefault(ConfigService.ToView(new ConfigLoader().Load(path)));
    }

    [Fact]
    public void Unlisted_fields_do_not_affect_section_default_checks()
    {
        ConfigView view = ConfigDefaultsCatalog.CreateDefaultView();

        view.Llm.Backend = "claude";
        view.Llm.TurnTimeoutSeconds = 10;
        view.Screen.Format = "png";
        view.Screen.Quality = 50;
        view.Screen.CaptureActiveMonitor = false;
        view.Stt.Model = "tiny";
        view.Stt.ComputeType = "float16";
        view.Stt.Language = "de";
        view.ActiveProfile = "general";

        Assert.True(ConfigDefaultsCatalog.IsAiAndModelDefault(view));
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));
        Assert.True(ConfigDefaultsCatalog.IsHotkeysDefault(view));
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(view));
        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(view));

        view.Ui.MinimizeToTray = true;
        view.Ui.CloseToTray = true;

        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));
        Assert.False(ConfigDefaultsCatalog.IsSystemAndHealthDefault(view));
    }

    [Fact]
    public void Comparisons_use_trimmed_case_insensitive_strings_and_double_tolerance()
    {
        ConfigView view = ConfigDefaultsCatalog.CreateDefaultView();

        view.Llm.Provider = " AGY ";
        view.Llm.Model = " GEMINI-4-NEON-LOW ";
        view.Llm.Effort = "   ";
        Assert.True(ConfigDefaultsCatalog.IsAiAndModelDefault(view));

        view.Audio.RecordingMode = " HOLD ";
        view.Audio.SilenceDetector = " VAD ";
        view.Audio.ChimesVolume = 0.15 + 5e-7;
        view.Audio.SilenceThresholdRms = 0.015 - 5e-7;
        view.Audio.VadThreshold = 0.5 + 5e-7;
        view.Stt.Device = " CUDA ";
        view.Tts.Engine = " KOKORO ";
        view.Tts.Voice = " AF_HEART ";
        view.Tts.PocketVoice = " ALBA ";
        view.Tts.Speed = 1.08 - 5e-7;
        view.Tts.Device = " CUDA ";
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));

        view.Audio.ChimesVolume = 0.15 + 1e-5;
        Assert.False(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));
    }

    [Fact]
    public async Task Ai_and_model_reset_patch_restores_defaults_and_isolates_other_sections()
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildNonDefaultPatch());
        ConfigView initial = service.GetView();
        AssertAiNonDefault(initial);
        AssertVoiceNonDefault(initial);
        AssertHotkeysNonDefault(initial);
        AssertGamesNonDefault(initial);
        AssertSystemNonDefault(initial);

        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildAiAndModelResetPatch());
        ConfigView view = reset.Config;

        AssertAiDefaults(view);
        AssertVoiceNonDefault(view);
        AssertHotkeysNonDefault(view);
        AssertGamesNonDefault(view);
        AssertSystemNonDefault(view);

        ConfigView reloaded = ConfigService.ToView(new ConfigLoader().Load(path));
        AssertAiDefaults(reloaded);
        AssertVoiceNonDefault(reloaded);
        AssertHotkeysNonDefault(reloaded);
        AssertGamesNonDefault(reloaded);
        AssertSystemNonDefault(reloaded);
    }

    [Fact]
    public async Task Voice_and_audio_reset_patch_restores_defaults_and_isolates_other_sections()
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildNonDefaultPatch());
        AssertVoiceNonDefault(service.GetView());

        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildVoiceAndAudioResetPatch());
        ConfigView view = reset.Config;

        AssertVoiceDefaults(view);
        AssertAiNonDefault(view);
        AssertHotkeysNonDefault(view);
        AssertGamesNonDefault(view);
        AssertSystemNonDefault(view);

        ConfigView reloaded = ConfigService.ToView(new ConfigLoader().Load(path));
        AssertVoiceDefaults(reloaded);
        AssertAiNonDefault(reloaded);
        AssertHotkeysNonDefault(reloaded);
        AssertGamesNonDefault(reloaded);
        AssertSystemNonDefault(reloaded);
    }

    [Fact]
    public async Task Hotkeys_reset_patch_restores_keyboard_and_controller_and_isolates_other_sections()
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildNonDefaultPatch());
        AssertHotkeysNonDefault(service.GetView());

        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildHotkeysResetPatch());
        ConfigView view = reset.Config;

        AssertHotkeysDefaults(view);
        AssertAiNonDefault(view);
        AssertVoiceNonDefault(view);
        AssertGamesNonDefault(view);
        AssertSystemNonDefault(view);

        ConfigView reloaded = ConfigService.ToView(new ConfigLoader().Load(path));
        AssertHotkeysDefaults(reloaded);
        AssertAiNonDefault(reloaded);
        AssertVoiceNonDefault(reloaded);
        AssertGamesNonDefault(reloaded);
        AssertSystemNonDefault(reloaded);
    }

    [Fact]
    public async Task Keyboard_hotkeys_reset_patch_leaves_controller_hotkeys_unchanged()
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildNonDefaultPatch());
        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildKeyboardHotkeysResetPatch());
        ConfigView view = reset.Config;

        Assert.True(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(view));
        Assert.False(ConfigDefaultsCatalog.IsControllerHotkeysDefault(view));
        Assert.False(ConfigDefaultsCatalog.IsHotkeysDefault(view));
        AssertControllerNonDefault(view);
        AssertAiNonDefault(view);
        AssertVoiceNonDefault(view);
        AssertGamesNonDefault(view);
        AssertSystemNonDefault(view);

        ConfigView reloaded = ConfigService.ToView(new ConfigLoader().Load(path));
        Assert.True(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(reloaded));
        Assert.False(ConfigDefaultsCatalog.IsHotkeysDefault(reloaded));
        AssertControllerNonDefault(reloaded);
    }

    [Fact]
    public async Task Controller_hotkeys_reset_patch_leaves_keyboard_hotkeys_unchanged()
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildNonDefaultPatch());
        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildControllerHotkeysResetPatch());
        ConfigView view = reset.Config;

        Assert.True(ConfigDefaultsCatalog.IsControllerHotkeysDefault(view));
        Assert.False(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(view));
        Assert.False(ConfigDefaultsCatalog.IsHotkeysDefault(view));
        AssertKeyboardNonDefault(view);
        AssertAiNonDefault(view);
        AssertVoiceNonDefault(view);
        AssertGamesNonDefault(view);
        AssertSystemNonDefault(view);

        ConfigView reloaded = ConfigService.ToView(new ConfigLoader().Load(path));
        Assert.True(ConfigDefaultsCatalog.IsControllerHotkeysDefault(reloaded));
        Assert.False(ConfigDefaultsCatalog.IsHotkeysDefault(reloaded));
        AssertKeyboardNonDefault(reloaded);
    }

    [Fact]
    public async Task Games_and_profiles_reset_patch_restores_defaults_and_isolates_other_sections()
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildNonDefaultPatch());
        AssertGamesNonDefault(service.GetView());

        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildGamesAndProfilesResetPatch());
        ConfigView view = reset.Config;

        AssertGamesDefaults(view);
        AssertAiNonDefault(view);
        AssertVoiceNonDefault(view);
        AssertHotkeysNonDefault(view);
        AssertSystemNonDefault(view);

        ConfigView reloaded = ConfigService.ToView(new ConfigLoader().Load(path));
        AssertGamesDefaults(reloaded);
        AssertAiNonDefault(reloaded);
        AssertVoiceNonDefault(reloaded);
        AssertHotkeysNonDefault(reloaded);
        AssertSystemNonDefault(reloaded);
    }

    [Fact]
    public async Task System_and_health_reset_patch_restores_defaults_and_isolates_other_sections()
    {
        using var temp = new TempDirectory();
        ConfigService service = CreateService(temp, out string path);

        await service.PatchAsync(BuildNonDefaultPatch());
        AssertSystemNonDefault(service.GetView());

        ConfigPatchResult reset = await service.PatchAsync(ConfigDefaultsCatalog.BuildSystemAndHealthResetPatch());
        ConfigView view = reset.Config;

        AssertSystemDefaults(view);
        Assert.True(view.Ui.SpeakTypedReplies);
        AssertAiNonDefault(view);
        AssertVoiceNonDefault(view);
        AssertHotkeysNonDefault(view);
        AssertGamesNonDefault(view);

        ConfigView reloaded = ConfigService.ToView(new ConfigLoader().Load(path));
        AssertSystemDefaults(reloaded);
        Assert.True(reloaded.Ui.SpeakTypedReplies);
        AssertAiNonDefault(reloaded);
        AssertVoiceNonDefault(reloaded);
        AssertHotkeysNonDefault(reloaded);
        AssertGamesNonDefault(reloaded);
    }

    private static ConfigService CreateService(TempDirectory temp, out string path)
    {
        path = temp.WriteFile("config.toml", "");
        return new ConfigService(path, new ConfigLoader().Load(path));
    }

    private static ConfigPatch BuildSingleFieldPatch(string field)
    {
        return field switch
        {
            "llm.provider" => new ConfigPatch { Llm = new LlmConfigPatch { Provider = "omp" } },
            "llm.model" => new ConfigPatch { Llm = new LlmConfigPatch { Model = "alt-model" } },
            "llm.effort" => new ConfigPatch { Llm = new LlmConfigPatch { Model = "gemini-4-neon", Effort = "high" } },
            "llm.max_turns" => new ConfigPatch { Llm = new LlmConfigPatch { MaxTurns = 12 } },
            "llm.idle_reset_seconds" => new ConfigPatch { Llm = new LlmConfigPatch { IdleResetSeconds = 300 } },
            "llm.auto_compact" => new ConfigPatch { Llm = new LlmConfigPatch { AutoCompact = false } },
            "llm.compact_at_turns" => new ConfigPatch { Llm = new LlmConfigPatch { CompactAtTurns = 8 } },
            "llm.compact_idle_seconds" => new ConfigPatch { Llm = new LlmConfigPatch { CompactIdleSeconds = 150 } },
            "llm.compact_timeout_seconds" => new ConfigPatch { Llm = new LlmConfigPatch { CompactTimeoutSeconds = 30 } },
            "llm.compact_barge_wait_ms" => new ConfigPatch { Llm = new LlmConfigPatch { CompactBargeWaitMs = 1000 } },
            "llm.compact_prewarm" => new ConfigPatch { Llm = new LlmConfigPatch { CompactPrewarm = false } },
            "memory.enabled" => new ConfigPatch { Memory = new MemoryConfigPatch { Enabled = false } },
            "memory.auto_capture" => new ConfigPatch { Memory = new MemoryConfigPatch { AutoCapture = false } },
            "memory.confirm_mass_changes" => new ConfigPatch { Memory = new MemoryConfigPatch { ConfirmMassChanges = false } },
            "memory.handoff_max_age_hours" => new ConfigPatch { Memory = new MemoryConfigPatch { HandoffMaxAgeHours = 48 } },
            "memory.history_limit" => new ConfigPatch { Memory = new MemoryConfigPatch { HistoryLimit = 30 } },
            "screen.max_width" => new ConfigPatch { Screen = new ScreenConfigPatch { MaxWidth = 0 } },
            "audio.input_device" => new ConfigPatch { Audio = new AudioConfigPatch { InputDevice = "Test Mic" } },
            "audio.output_device" => new ConfigPatch { Audio = new AudioConfigPatch { OutputDevice = "Test Speakers" } },
            "audio.chimes_enabled" => new ConfigPatch { Audio = new AudioConfigPatch { ChimesEnabled = false } },
            "audio.chimes_volume" => new ConfigPatch { Audio = new AudioConfigPatch { ChimesVolume = 0.4 } },
            "audio.tts_muted" => new ConfigPatch { Audio = new AudioConfigPatch { TtsMuted = true } },
            "audio.min_hold_ms" => new ConfigPatch { Audio = new AudioConfigPatch { MinHoldMs = 300 } },
            "audio.max_record_s" => new ConfigPatch { Audio = new AudioConfigPatch { MaxRecordS = 20 } },
            "audio.recording_mode" => new ConfigPatch { Audio = new AudioConfigPatch { RecordingMode = "tap_silence" } },
            "audio.silence_stop_ms" => new ConfigPatch { Audio = new AudioConfigPatch { SilenceStopMs = 700 } },
            "audio.silence_threshold_rms" => new ConfigPatch { Audio = new AudioConfigPatch { SilenceThresholdRms = 0.03 } },
            "audio.min_speech_ms" => new ConfigPatch { Audio = new AudioConfigPatch { MinSpeechMs = 200 } },
            "audio.no_speech_timeout_ms" => new ConfigPatch { Audio = new AudioConfigPatch { NoSpeechTimeoutMs = 3000 } },
            "audio.silence_detector" => new ConfigPatch { Audio = new AudioConfigPatch { SilenceDetector = "rms" } },
            "audio.vad_threshold" => new ConfigPatch { Audio = new AudioConfigPatch { VadThreshold = 0.65 } },
            "stt.device" => new ConfigPatch { Stt = new SttConfigPatch { Device = "cpu" } },
            "tts.engine" => new ConfigPatch { Tts = new TtsConfigPatch { Engine = "pocket_tts" } },
            "tts.voice" => new ConfigPatch { Tts = new TtsConfigPatch { Voice = "af_bella" } },
            "tts.pocket_voice" => new ConfigPatch { Tts = new TtsConfigPatch { PocketVoice = "marius" } },
            "tts.speed" => new ConfigPatch { Tts = new TtsConfigPatch { Speed = 1.2 } },
            "tts.volume" => new ConfigPatch { Tts = new TtsConfigPatch { Volume = 1.6 } },
            "tts.device" => new ConfigPatch { Tts = new TtsConfigPatch { Device = "cpu" } },
            "ui.speak_typed_replies" => new ConfigPatch { Ui = new UiConfigPatch { SpeakTypedReplies = true } },
            "hotkeys.ptt_vision" => new ConfigPatch { Hotkeys = new HotkeysConfigPatch { PttVision = "F10" } },
            "hotkeys.ptt_clipboard" => new ConfigPatch { Hotkeys = new HotkeysConfigPatch { PttClipboard = "CTRL+F8" } },
            "hotkeys.ptt_voice_only" => new ConfigPatch { Hotkeys = new HotkeysConfigPatch { PttVoiceOnly = "CTRL+F7" } },
            "hotkeys.conversation" => new ConfigPatch { Hotkeys = new HotkeysConfigPatch { Conversation = "F6" } },
            "hotkeys.stop_speaking" => new ConfigPatch { Hotkeys = new HotkeysConfigPatch { StopSpeaking = "CTRL+SHIFT+Z" } },
            "hotkeys.snap_vision" => new ConfigPatch { Hotkeys = new HotkeysConfigPatch { SnapVision = "CTRL+F11" } },
            "hotkeys.snap_clipboard" => new ConfigPatch { Hotkeys = new HotkeysConfigPatch { SnapClipboard = "CTRL+F12" } },
            "hotkeys.switch_profile" => new ConfigPatch { Hotkeys = new HotkeysConfigPatch { SwitchProfile = "CTRL+SHIFT+O" } },
            "hotkeys.reset_memory" => new ConfigPatch { Hotkeys = new HotkeysConfigPatch { ResetMemory = "CTRL+SHIFT+T" } },
            "hotkeys.save_gear" => new ConfigPatch { Hotkeys = new HotkeysConfigPatch { SaveGear = "CTRL+SHIFT+H" } },
            "hotkeys.compact_session" => new ConfigPatch { Hotkeys = new HotkeysConfigPatch { CompactSession = "CTRL+ALT+C" } },
            "controller_hotkeys.enabled" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { Enabled = true } },
            "controller_hotkeys.device_mode" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { DeviceMode = "slot" } },
            "controller_hotkeys.device_slot" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { DeviceSlot = 1 } },
            "controller_hotkeys.glyph_style" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { GlyphStyle = "playstation" } },
            "controller_hotkeys.activation_mode" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { ActivationMode = "long_press" } },
            "controller_hotkeys.hold_threshold_ms" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { HoldThresholdMs = 500 } },
            "controller_hotkeys.voice_trigger_mode" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { VoiceTriggerMode = "hold" } },
            "controller_hotkeys.poll_hz" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { PollHz = 30 } },
            "controller_hotkeys.conversation" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { Conversation = "VIEW+DPAD_UP" } },
            "controller_hotkeys.ptt_vision" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { PttVision = "VIEW+DPAD_RIGHT" } },
            "controller_hotkeys.ptt_clipboard" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { PttClipboard = "VIEW+DPAD_DOWN" } },
            "controller_hotkeys.ptt_voice_only" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { PttVoiceOnly = "LB+RB" } },
            "controller_hotkeys.stop_speaking" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { StopSpeaking = "VIEW+DPAD_LEFT" } },
            "controller_hotkeys.toggle_mute" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { ToggleMute = "VIEW+TOUCHPAD" } },
            "controller_hotkeys.snap_vision" => new ConfigPatch { ControllerHotkeys = new ControllerHotkeysConfigPatch { SnapVision = "L3+R3" } },
            "poe2.enabled" => new ConfigPatch { Poe2 = new Poe2ConfigPatch { Enabled = false } },
            "poe2.client_log_path" => new ConfigPatch { Poe2 = new Poe2ConfigPatch { ClientLogPath = "C:/logs/Client.txt" } },
            "poe2.auto_stage_copied_items" => new ConfigPatch { Poe2 = new Poe2ConfigPatch { AutoStageCopiedItems = true } },
            "poe2.pob2_build_path" => new ConfigPatch { Poe2 = new Poe2ConfigPatch { Pob2BuildPath = "C:/builds/test.xml" } },
            "poe2.require_poe2_item_on_f10" => new ConfigPatch { Poe2 = new Poe2ConfigPatch { RequirePoe2ItemOnF10 = false } },
            "ui.minimize_to_tray" => new ConfigPatch { Ui = new UiConfigPatch { MinimizeToTray = true } },
            "ui.close_to_tray" => new ConfigPatch { Ui = new UiConfigPatch { CloseToTray = true } },
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Unknown test field."),
        };
    }

    private static ConfigPatch BuildNonDefaultPatch()
    {
        return new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch
            {
                PttVision = "F10",
                PttClipboard = "CTRL+F8",
                PttVoiceOnly = "CTRL+F7",
                Conversation = "F6",
                StopSpeaking = "CTRL+SHIFT+Z",
                SnapVision = "CTRL+F11",
                SnapClipboard = "CTRL+F12",
                SwitchProfile = "CTRL+SHIFT+O",
                ResetMemory = "CTRL+SHIFT+T",
                SaveGear = "CTRL+SHIFT+H",
                CompactSession = "CTRL+ALT+C",
            },
            ControllerHotkeys = new ControllerHotkeysConfigPatch
            {
                Enabled = true,
                DeviceMode = "slot",
                DeviceSlot = 1,
                GlyphStyle = "playstation",
                ActivationMode = "long_press",
                HoldThresholdMs = 500,
                VoiceTriggerMode = "hold",
                PollHz = 30,
                Conversation = "VIEW+DPAD_UP",
                PttVision = "VIEW+DPAD_RIGHT",
                PttClipboard = "VIEW+DPAD_DOWN",
                PttVoiceOnly = "LB+RB",
                StopSpeaking = "VIEW+DPAD_LEFT",
                ToggleMute = "VIEW+TOUCHPAD",
                SnapVision = "L3+R3",
            },
            Audio = new AudioConfigPatch
            {
                InputDevice = "Test Mic",
                OutputDevice = "Test Speakers",
                ChimesEnabled = false,
                ChimesVolume = 0.4,
                TtsMuted = true,
                MinHoldMs = 300,
                MaxRecordS = 20,
                RecordingMode = "tap_silence",
                SilenceStopMs = 700,
                SilenceThresholdRms = 0.03,
                MinSpeechMs = 200,
                NoSpeechTimeoutMs = 3000,
                SilenceDetector = "rms",
                VadThreshold = 0.65,
            },
            Stt = new SttConfigPatch { Device = "cpu" },
            Tts = new TtsConfigPatch
            {
                Engine = "pocket_tts",
                Voice = "af_bella",
                PocketVoice = "marius",
                Speed = 1.2,
                Volume = 1.6,
                Device = "cpu",
            },
            Llm = new LlmConfigPatch
            {
                Provider = "omp",
                Model = "alt-model",
                Effort = "low",
                MaxTurns = 12,
                IdleResetSeconds = 300,
                AutoCompact = false,
                CompactAtTurns = 8,
                CompactIdleSeconds = 150,
                CompactTimeoutSeconds = 30,
                CompactBargeWaitMs = 1000,
                CompactPrewarm = false,
            },
            Memory = new MemoryConfigPatch
            {
                Enabled = false,
                AutoCapture = false,
                ConfirmMassChanges = false,
                HandoffMaxAgeHours = 48,
                HistoryLimit = 30,
            },
            Screen = new ScreenConfigPatch { MaxWidth = 0 },
            Poe2 = new Poe2ConfigPatch
            {
                Enabled = false,
                ClientLogPath = "C:/logs/Client.txt",
                AutoStageCopiedItems = true,
                Pob2BuildPath = "C:/builds/test.xml",
                RequirePoe2ItemOnF10 = false,
            },
            Ui = new UiConfigPatch
            {
                SpeakTypedReplies = true,
                MinimizeToTray = true,
                CloseToTray = true,
            },
        };
    }

    private static void AssertAllSectionsDefault(ConfigView view)
    {
        Assert.True(ConfigDefaultsCatalog.IsAiAndModelDefault(view));
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));
        Assert.True(ConfigDefaultsCatalog.IsHotkeysDefault(view));
        Assert.True(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(view));
        Assert.True(ConfigDefaultsCatalog.IsControllerHotkeysDefault(view));
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(view));
        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(view));
    }

    private static void AssertAiDefaults(ConfigView view)
    {
        Assert.True(ConfigDefaultsCatalog.IsAiAndModelDefault(view));
        Assert.Equal("agy", view.Llm.Provider);
        Assert.Equal("gemini-4-neon-low", view.Llm.Model);
        Assert.Equal("", view.Llm.Effort);
        Assert.Equal(20, view.Llm.MaxTurns);
        Assert.Equal(600, view.Llm.IdleResetSeconds);
        Assert.True(view.Llm.AutoCompact);
        Assert.Equal(16, view.Llm.CompactAtTurns);
        Assert.Equal(300, view.Llm.CompactIdleSeconds);
        Assert.Equal(60, view.Llm.CompactTimeoutSeconds);
        Assert.Equal(2500, view.Llm.CompactBargeWaitMs);
        Assert.True(view.Llm.CompactPrewarm);
        Assert.True(view.Memory.Enabled);
        Assert.True(view.Memory.AutoCapture);
        Assert.True(view.Memory.ConfirmMassChanges);
        Assert.Equal(72, view.Memory.HandoffMaxAgeHours);
        Assert.Equal(50, view.Memory.HistoryLimit);
        Assert.Equal(1600, view.Screen.MaxWidth);
    }

    private static void AssertAiNonDefault(ConfigView view)
    {
        Assert.False(ConfigDefaultsCatalog.IsAiAndModelDefault(view));
        Assert.Equal("omp", view.Llm.Provider);
        Assert.Equal("alt-model", view.Llm.Model);
        Assert.Equal("low", view.Llm.Effort);
        Assert.Equal(12, view.Llm.MaxTurns);
        Assert.Equal(300, view.Llm.IdleResetSeconds);
        Assert.False(view.Llm.AutoCompact);
        Assert.Equal(8, view.Llm.CompactAtTurns);
        Assert.Equal(150, view.Llm.CompactIdleSeconds);
        Assert.Equal(30, view.Llm.CompactTimeoutSeconds);
        Assert.Equal(1000, view.Llm.CompactBargeWaitMs);
        Assert.False(view.Llm.CompactPrewarm);
        Assert.False(view.Memory.Enabled);
        Assert.False(view.Memory.AutoCapture);
        Assert.False(view.Memory.ConfirmMassChanges);
        Assert.Equal(48, view.Memory.HandoffMaxAgeHours);
        Assert.Equal(30, view.Memory.HistoryLimit);
        Assert.Equal(0, view.Screen.MaxWidth);
    }

    private static void AssertVoiceDefaults(ConfigView view)
    {
        Assert.True(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));
        Assert.Equal("", view.Audio.InputDevice);
        Assert.Equal("", view.Audio.OutputDevice);
        Assert.True(view.Audio.ChimesEnabled);
        Assert.Equal(0.15, view.Audio.ChimesVolume);
        Assert.False(view.Audio.TtsMuted);
        Assert.Equal(250, view.Audio.MinHoldMs);
        Assert.Equal(30, view.Audio.MaxRecordS);
        Assert.Equal("hold", view.Audio.RecordingMode);
        Assert.Equal(900, view.Audio.SilenceStopMs);
        Assert.Equal(0.015, view.Audio.SilenceThresholdRms);
        Assert.Equal(250, view.Audio.MinSpeechMs);
        Assert.Equal(4000, view.Audio.NoSpeechTimeoutMs);
        Assert.Equal("vad", view.Audio.SilenceDetector);
        Assert.Equal(0.5, view.Audio.VadThreshold);
        Assert.Equal("cuda", view.Stt.Device);
        Assert.Equal("kokoro", view.Tts.Engine);
        Assert.Equal("af_heart", view.Tts.Voice);
        Assert.Equal("alba", view.Tts.PocketVoice);
        Assert.Equal(1.08, view.Tts.Speed);
        Assert.Equal(1.0, view.Tts.Volume);
        Assert.Equal("cuda", view.Tts.Device);
        Assert.False(view.Ui.SpeakTypedReplies);
    }

    private static void AssertVoiceNonDefault(ConfigView view)
    {
        Assert.False(ConfigDefaultsCatalog.IsVoiceAndAudioDefault(view));
        Assert.Equal("Test Mic", view.Audio.InputDevice);
        Assert.Equal("Test Speakers", view.Audio.OutputDevice);
        Assert.False(view.Audio.ChimesEnabled);
        Assert.Equal(0.4, view.Audio.ChimesVolume);
        Assert.True(view.Audio.TtsMuted);
        Assert.Equal(300, view.Audio.MinHoldMs);
        Assert.Equal(20, view.Audio.MaxRecordS);
        Assert.Equal("tap_silence", view.Audio.RecordingMode);
        Assert.Equal(700, view.Audio.SilenceStopMs);
        Assert.Equal(0.03, view.Audio.SilenceThresholdRms);
        Assert.Equal(200, view.Audio.MinSpeechMs);
        Assert.Equal(3000, view.Audio.NoSpeechTimeoutMs);
        Assert.Equal("rms", view.Audio.SilenceDetector);
        Assert.Equal(0.65, view.Audio.VadThreshold);
        Assert.Equal("cpu", view.Stt.Device);
        Assert.Equal("pocket_tts", view.Tts.Engine);
        Assert.Equal("af_bella", view.Tts.Voice);
        Assert.Equal("marius", view.Tts.PocketVoice);
        Assert.Equal(1.2, view.Tts.Speed);
        Assert.Equal(1.6, view.Tts.Volume);
        Assert.Equal("cpu", view.Tts.Device);
        Assert.True(view.Ui.SpeakTypedReplies);
    }

    private static void AssertHotkeysDefaults(ConfigView view)
    {
        Assert.True(ConfigDefaultsCatalog.IsHotkeysDefault(view));
        Assert.True(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(view));
        Assert.True(ConfigDefaultsCatalog.IsControllerHotkeysDefault(view));
        Assert.Equal("F9", view.Hotkeys.PttVision);
        Assert.Equal("", view.Hotkeys.PttClipboard);
        Assert.Equal("", view.Hotkeys.PttVoiceOnly);
        Assert.Equal("F8", view.Hotkeys.Conversation);
        Assert.Equal("CTRL+SHIFT+X", view.Hotkeys.StopSpeaking);
        Assert.Equal("CTRL+F9", view.Hotkeys.SnapVision);
        Assert.Equal("CTRL+F10", view.Hotkeys.SnapClipboard);
        Assert.Equal("CTRL+SHIFT+P", view.Hotkeys.SwitchProfile);
        Assert.Equal("CTRL+SHIFT+R", view.Hotkeys.ResetMemory);
        Assert.Equal("CTRL+SHIFT+G", view.Hotkeys.SaveGear);
        Assert.Equal("", view.Hotkeys.CompactSession);
        Assert.False(view.ControllerHotkeys.Enabled);
        Assert.Equal("auto", view.ControllerHotkeys.DeviceMode);
        Assert.Equal(0, view.ControllerHotkeys.DeviceSlot);
        Assert.Equal("auto", view.ControllerHotkeys.GlyphStyle);
        Assert.Equal("chord", view.ControllerHotkeys.ActivationMode);
        Assert.Equal(400, view.ControllerHotkeys.HoldThresholdMs);
        Assert.Equal("tap", view.ControllerHotkeys.VoiceTriggerMode);
        Assert.Equal(60, view.ControllerHotkeys.PollHz);
        Assert.Equal("", view.ControllerHotkeys.Conversation);
        Assert.Equal("", view.ControllerHotkeys.PttVision);
        Assert.Equal("", view.ControllerHotkeys.PttClipboard);
        Assert.Equal("", view.ControllerHotkeys.PttVoiceOnly);
        Assert.Equal("", view.ControllerHotkeys.StopSpeaking);
        Assert.Equal("", view.ControllerHotkeys.ToggleMute);
        Assert.Equal("", view.ControllerHotkeys.SnapVision);
    }

    private static void AssertHotkeysNonDefault(ConfigView view)
    {
        Assert.False(ConfigDefaultsCatalog.IsHotkeysDefault(view));
        AssertKeyboardNonDefault(view);
        AssertControllerNonDefault(view);
    }

    private static void AssertKeyboardNonDefault(ConfigView view)
    {
        Assert.False(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(view));
        Assert.Equal("F10", view.Hotkeys.PttVision);
        Assert.Equal("CTRL+F8", view.Hotkeys.PttClipboard);
        Assert.Equal("CTRL+F7", view.Hotkeys.PttVoiceOnly);
        Assert.Equal("F6", view.Hotkeys.Conversation);
        Assert.Equal("CTRL+SHIFT+Z", view.Hotkeys.StopSpeaking);
        Assert.Equal("CTRL+F11", view.Hotkeys.SnapVision);
        Assert.Equal("CTRL+F12", view.Hotkeys.SnapClipboard);
        Assert.Equal("CTRL+SHIFT+O", view.Hotkeys.SwitchProfile);
        Assert.Equal("CTRL+SHIFT+T", view.Hotkeys.ResetMemory);
        Assert.Equal("CTRL+SHIFT+H", view.Hotkeys.SaveGear);
        Assert.Equal("CTRL+ALT+C", view.Hotkeys.CompactSession);
    }

    private static void AssertControllerNonDefault(ConfigView view)
    {
        Assert.False(ConfigDefaultsCatalog.IsControllerHotkeysDefault(view));
        Assert.True(view.ControllerHotkeys.Enabled);
        Assert.Equal("slot", view.ControllerHotkeys.DeviceMode);
        Assert.Equal(1, view.ControllerHotkeys.DeviceSlot);
        Assert.Equal("playstation", view.ControllerHotkeys.GlyphStyle);
        Assert.Equal("long_press", view.ControllerHotkeys.ActivationMode);
        Assert.Equal(500, view.ControllerHotkeys.HoldThresholdMs);
        Assert.Equal("hold", view.ControllerHotkeys.VoiceTriggerMode);
        Assert.Equal(30, view.ControllerHotkeys.PollHz);
        Assert.Equal("VIEW+DPAD_UP", view.ControllerHotkeys.Conversation);
        Assert.Equal("VIEW+DPAD_RIGHT", view.ControllerHotkeys.PttVision);
        Assert.Equal("VIEW+DPAD_DOWN", view.ControllerHotkeys.PttClipboard);
        Assert.Equal("LB+RB", view.ControllerHotkeys.PttVoiceOnly);
        Assert.Equal("VIEW+DPAD_LEFT", view.ControllerHotkeys.StopSpeaking);
        Assert.Equal("VIEW+TOUCHPAD", view.ControllerHotkeys.ToggleMute);
        Assert.Equal("L3+R3", view.ControllerHotkeys.SnapVision);
    }

    private static void AssertGamesDefaults(ConfigView view)
    {
        Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(view));
        Assert.True(view.Poe2.Enabled);
        Assert.Equal("", view.Poe2.ClientLogPath);
        Assert.False(view.Poe2.AutoStageCopiedItems);
        Assert.Equal("", view.Poe2.Pob2BuildPath);
        Assert.True(view.Poe2.RequirePoe2ItemOnF10);
    }

    private static void AssertGamesNonDefault(ConfigView view)
    {
        Assert.False(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(view));
        Assert.False(view.Poe2.Enabled);
        Assert.Equal("C:/logs/Client.txt", view.Poe2.ClientLogPath);
        Assert.True(view.Poe2.AutoStageCopiedItems);
        Assert.Equal("C:/builds/test.xml", view.Poe2.Pob2BuildPath);
        Assert.False(view.Poe2.RequirePoe2ItemOnF10);
    }

    private static void AssertSystemDefaults(ConfigView view)
    {
        Assert.True(ConfigDefaultsCatalog.IsSystemAndHealthDefault(view));
        Assert.False(view.Ui.MinimizeToTray);
        Assert.False(view.Ui.CloseToTray);
    }

    private static void AssertSystemNonDefault(ConfigView view)
    {
        Assert.False(ConfigDefaultsCatalog.IsSystemAndHealthDefault(view));
        Assert.True(view.Ui.MinimizeToTray);
        Assert.True(view.Ui.CloseToTray);
    }
}
