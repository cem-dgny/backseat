using Backseat.Core.Contracts;

namespace Backseat.Core.Config;

/// <summary>
/// Section-scoped factory defaults for Settings reset buttons. Every value is
/// derived from a fresh <see cref="AppConfig"/> so defaults stay in sync with
/// the single source of truth in <see cref="AppConfig"/>.
/// </summary>
public static class ConfigDefaultsCatalog
{
    private const double DoubleTolerance = 1e-6;

    private static readonly ConfigView DefaultView = ConfigService.ToView(new AppConfig());

    /// <summary>Returns a fresh view of the factory-default configuration.</summary>
    public static ConfigView CreateDefaultView()
    {
        return ConfigService.ToView(new AppConfig());
    }

    /// <summary>Resets the AI and model section: LLM, memory, and screenshot width.</summary>
    public static ConfigPatch BuildAiAndModelResetPatch()
    {
        AppConfig defaults = new();
        return new ConfigPatch
        {
            Llm = new LlmConfigPatch
            {
                Provider = defaults.Llm.Provider,
                Model = defaults.Llm.Model,
                Effort = defaults.Llm.Effort,
                MaxTurns = defaults.Llm.MaxTurns,
                IdleResetSeconds = defaults.Llm.IdleResetSeconds,
                AutoCompact = defaults.Llm.AutoCompact,
                CompactAtTurns = defaults.Llm.CompactAtTurns,
                CompactIdleSeconds = defaults.Llm.CompactIdleSeconds,
                CompactTimeoutSeconds = defaults.Llm.CompactTimeoutSeconds,
                CompactBargeWaitMs = defaults.Llm.CompactBargeWaitMs,
                CompactPrewarm = defaults.Llm.CompactPrewarm,
                GeminiSearchGrounding = defaults.Llm.GeminiSearchGrounding,
                ApiBaseUrl = defaults.Llm.ApiBaseUrl,
            },
            Memory = new MemoryConfigPatch
            {
                Enabled = defaults.Memory.Enabled,
                AutoCapture = defaults.Memory.AutoCapture,
                ConfirmMassChanges = defaults.Memory.ConfirmMassChanges,
                HandoffMaxAgeHours = defaults.Memory.HandoffMaxAgeHours,
                HistoryLimit = defaults.Memory.HistoryLimit,
            },
            Screen = new ScreenConfigPatch
            {
                MaxWidth = defaults.Screen.MaxWidth,
            },
        };
    }

    public static bool IsAiAndModelDefault(ConfigView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        ConfigView defaults = DefaultView;
        return SameText(view.Llm.Provider, defaults.Llm.Provider)
            && SameText(view.Llm.Model, defaults.Llm.Model)
            && SameText(view.Llm.Effort, defaults.Llm.Effort)
            && view.Llm.MaxTurns == defaults.Llm.MaxTurns
            && view.Llm.IdleResetSeconds == defaults.Llm.IdleResetSeconds
            && view.Llm.AutoCompact == defaults.Llm.AutoCompact
            && view.Llm.CompactAtTurns == defaults.Llm.CompactAtTurns
            && view.Llm.CompactIdleSeconds == defaults.Llm.CompactIdleSeconds
            && view.Llm.CompactTimeoutSeconds == defaults.Llm.CompactTimeoutSeconds
            && view.Llm.CompactBargeWaitMs == defaults.Llm.CompactBargeWaitMs
            && view.Llm.CompactPrewarm == defaults.Llm.CompactPrewarm
            && view.Llm.GeminiSearchGrounding == defaults.Llm.GeminiSearchGrounding
            && SameText(view.Llm.ApiBaseUrl, defaults.Llm.ApiBaseUrl)
            && view.Memory.Enabled == defaults.Memory.Enabled
            && view.Memory.AutoCapture == defaults.Memory.AutoCapture
            && view.Memory.ConfirmMassChanges == defaults.Memory.ConfirmMassChanges
            && view.Memory.HandoffMaxAgeHours == defaults.Memory.HandoffMaxAgeHours
            && view.Memory.HistoryLimit == defaults.Memory.HistoryLimit
            && view.Screen.MaxWidth == defaults.Screen.MaxWidth;
    }

    /// <summary>Resets the voice and audio section: audio capture, STT device, TTS, and typed reply speech.</summary>
    public static ConfigPatch BuildVoiceAndAudioResetPatch()
    {
        AppConfig defaults = new();
        return new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                InputDevice = defaults.Audio.InputDevice,
                OutputDevice = defaults.Audio.OutputDevice,
                ChimesEnabled = defaults.Audio.ChimesEnabled,
                ChimesVolume = defaults.Audio.ChimesVolume,
                TtsMuted = defaults.Audio.TtsMuted,
                MinHoldMs = defaults.Audio.MinHoldMs,
                MaxRecordS = defaults.Audio.MaxRecordS,
                RecordingMode = defaults.Audio.RecordingMode,
                SilenceStopMs = defaults.Audio.SilenceStopMs,
                SilenceThresholdRms = defaults.Audio.SilenceThresholdRms,
                MinSpeechMs = defaults.Audio.MinSpeechMs,
                NoSpeechTimeoutMs = defaults.Audio.NoSpeechTimeoutMs,
                SilenceDetector = defaults.Audio.SilenceDetector,
                VadThreshold = defaults.Audio.VadThreshold,
            },
            Stt = new SttConfigPatch
            {
                Device = defaults.Stt.Device,
            },
            Tts = new TtsConfigPatch
            {
                Engine = defaults.Tts.Engine,
                Voice = defaults.Tts.Voice,
                PocketVoice = defaults.Tts.PocketVoice,
                SupertonicVoice = defaults.Tts.SupertonicVoice,
                SupertonicLanguage = defaults.Tts.SupertonicLanguage,
                SupertonicSteps = defaults.Tts.SupertonicSteps,
                ZonosVoice = defaults.Tts.ZonosVoice,
                ZonosUseGpu = defaults.Tts.ZonosUseGpu,
                ZonosIdleUnloadMinutes = defaults.Tts.ZonosIdleUnloadMinutes,
                Speed = defaults.Tts.Speed,
                Volume = defaults.Tts.Volume,
                Device = defaults.Tts.Device,
            },
            Ui = new UiConfigPatch
            {
                SpeakTypedReplies = defaults.Ui.SpeakTypedReplies,
            },
        };
    }

    public static bool IsVoiceAndAudioDefault(ConfigView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        ConfigView defaults = DefaultView;
        return SameText(view.Audio.InputDevice, defaults.Audio.InputDevice)
            && SameText(view.Audio.OutputDevice, defaults.Audio.OutputDevice)
            && view.Audio.ChimesEnabled == defaults.Audio.ChimesEnabled
            && SameDouble(view.Audio.ChimesVolume, defaults.Audio.ChimesVolume)
            && view.Audio.TtsMuted == defaults.Audio.TtsMuted
            && view.Audio.MinHoldMs == defaults.Audio.MinHoldMs
            && view.Audio.MaxRecordS == defaults.Audio.MaxRecordS
            && SameText(view.Audio.RecordingMode, defaults.Audio.RecordingMode)
            && view.Audio.SilenceStopMs == defaults.Audio.SilenceStopMs
            && SameDouble(view.Audio.SilenceThresholdRms, defaults.Audio.SilenceThresholdRms)
            && view.Audio.MinSpeechMs == defaults.Audio.MinSpeechMs
            && view.Audio.NoSpeechTimeoutMs == defaults.Audio.NoSpeechTimeoutMs
            && SameText(view.Audio.SilenceDetector, defaults.Audio.SilenceDetector)
            && SameDouble(view.Audio.VadThreshold, defaults.Audio.VadThreshold)
            && SameText(view.Stt.Device, defaults.Stt.Device)
            && SameText(view.Tts.Engine, defaults.Tts.Engine)
            && SameText(view.Tts.Voice, defaults.Tts.Voice)
            && SameText(view.Tts.PocketVoice, defaults.Tts.PocketVoice)
            && SameText(view.Tts.SupertonicVoice, defaults.Tts.SupertonicVoice)
            && SameText(view.Tts.SupertonicLanguage, defaults.Tts.SupertonicLanguage)
            && view.Tts.SupertonicSteps == defaults.Tts.SupertonicSteps
            && SameText(view.Tts.ZonosVoice, defaults.Tts.ZonosVoice)
            && view.Tts.ZonosUseGpu == defaults.Tts.ZonosUseGpu
            && view.Tts.ZonosIdleUnloadMinutes == defaults.Tts.ZonosIdleUnloadMinutes
            && SameDouble(view.Tts.Speed, defaults.Tts.Speed)
            && SameDouble(view.Tts.Volume, defaults.Tts.Volume)
            && SameText(view.Tts.Device, defaults.Tts.Device)
            && view.Ui.SpeakTypedReplies == defaults.Ui.SpeakTypedReplies;
    }

    /// <summary>Resets all keyboard and controller hotkeys.</summary>
    public static ConfigPatch BuildHotkeysResetPatch()
    {
        ConfigPatch keyboard = BuildKeyboardHotkeysResetPatch();
        ConfigPatch controller = BuildControllerHotkeysResetPatch();
        return new ConfigPatch
        {
            Hotkeys = keyboard.Hotkeys,
            ControllerHotkeys = controller.ControllerHotkeys,
        };
    }

    /// <summary>Resets the 13 keyboard hotkeys only.</summary>
    public static ConfigPatch BuildKeyboardHotkeysResetPatch()
    {
        HotkeysConfig defaults = new();
        return new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch
            {
                PttVision = defaults.PttVision,
                PttClipboard = defaults.PttClipboard,
                PttVoiceOnly = defaults.PttVoiceOnly,
                Conversation = defaults.Conversation,
                StopSpeaking = defaults.StopSpeaking,
                SnapVision = defaults.SnapVision,
                SnapClipboard = defaults.SnapClipboard,
                SwitchProfile = defaults.SwitchProfile,
                ResetMemory = defaults.ResetMemory,
                SaveGear = defaults.SaveGear,
                CompactSession = defaults.CompactSession,
                ToggleMicMute = defaults.ToggleMicMute,
                ToggleHotMic = defaults.ToggleHotMic,
            },
        };
    }

    /// <summary>Resets all 15 controller hotkey settings only.</summary>
    public static ConfigPatch BuildControllerHotkeysResetPatch()
    {
        ControllerHotkeysConfig defaults = new();
        return new ConfigPatch
        {
            ControllerHotkeys = new ControllerHotkeysConfigPatch
            {
                Enabled = defaults.Enabled,
                DeviceMode = defaults.DeviceMode,
                DeviceSlot = defaults.DeviceSlot,
                GlyphStyle = defaults.GlyphStyle,
                ActivationMode = defaults.ActivationMode,
                HoldThresholdMs = defaults.HoldThresholdMs,
                VoiceTriggerMode = defaults.VoiceTriggerMode,
                PollHz = defaults.PollHz,
                Conversation = defaults.Conversation,
                PttVision = defaults.PttVision,
                PttClipboard = defaults.PttClipboard,
                PttVoiceOnly = defaults.PttVoiceOnly,
                StopSpeaking = defaults.StopSpeaking,
                ToggleMute = defaults.ToggleMute,
                SnapVision = defaults.SnapVision,
            },
        };
    }

    public static bool IsHotkeysDefault(ConfigView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return IsKeyboardHotkeysDefault(view) && IsControllerHotkeysDefault(view);
    }

    public static bool IsKeyboardHotkeysDefault(ConfigView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        ConfigView defaults = DefaultView;
        return SameText(view.Hotkeys.PttVision, defaults.Hotkeys.PttVision)
            && SameText(view.Hotkeys.PttClipboard, defaults.Hotkeys.PttClipboard)
            && SameText(view.Hotkeys.PttVoiceOnly, defaults.Hotkeys.PttVoiceOnly)
            && SameText(view.Hotkeys.Conversation, defaults.Hotkeys.Conversation)
            && SameText(view.Hotkeys.StopSpeaking, defaults.Hotkeys.StopSpeaking)
            && SameText(view.Hotkeys.SnapVision, defaults.Hotkeys.SnapVision)
            && SameText(view.Hotkeys.SnapClipboard, defaults.Hotkeys.SnapClipboard)
            && SameText(view.Hotkeys.SwitchProfile, defaults.Hotkeys.SwitchProfile)
            && SameText(view.Hotkeys.ResetMemory, defaults.Hotkeys.ResetMemory)
            && SameText(view.Hotkeys.SaveGear, defaults.Hotkeys.SaveGear)
            && SameText(view.Hotkeys.CompactSession, defaults.Hotkeys.CompactSession)
            && SameText(view.Hotkeys.ToggleMicMute, defaults.Hotkeys.ToggleMicMute)
            && SameText(view.Hotkeys.ToggleHotMic, defaults.Hotkeys.ToggleHotMic);
    }

    public static bool IsControllerHotkeysDefault(ConfigView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        ConfigView defaults = DefaultView;
        return view.ControllerHotkeys.Enabled == defaults.ControllerHotkeys.Enabled
            && SameText(view.ControllerHotkeys.DeviceMode, defaults.ControllerHotkeys.DeviceMode)
            && view.ControllerHotkeys.DeviceSlot == defaults.ControllerHotkeys.DeviceSlot
            && SameText(view.ControllerHotkeys.GlyphStyle, defaults.ControllerHotkeys.GlyphStyle)
            && SameText(view.ControllerHotkeys.ActivationMode, defaults.ControllerHotkeys.ActivationMode)
            && view.ControllerHotkeys.HoldThresholdMs == defaults.ControllerHotkeys.HoldThresholdMs
            && SameText(view.ControllerHotkeys.VoiceTriggerMode, defaults.ControllerHotkeys.VoiceTriggerMode)
            && view.ControllerHotkeys.PollHz == defaults.ControllerHotkeys.PollHz
            && SameText(view.ControllerHotkeys.Conversation, defaults.ControllerHotkeys.Conversation)
            && SameText(view.ControllerHotkeys.PttVision, defaults.ControllerHotkeys.PttVision)
            && SameText(view.ControllerHotkeys.PttClipboard, defaults.ControllerHotkeys.PttClipboard)
            && SameText(view.ControllerHotkeys.PttVoiceOnly, defaults.ControllerHotkeys.PttVoiceOnly)
            && SameText(view.ControllerHotkeys.StopSpeaking, defaults.ControllerHotkeys.StopSpeaking)
            && SameText(view.ControllerHotkeys.ToggleMute, defaults.ControllerHotkeys.ToggleMute)
            && SameText(view.ControllerHotkeys.SnapVision, defaults.ControllerHotkeys.SnapVision);
    }

    /// <summary>Resets the PoE2 integration defaults shown in Games and Profiles.</summary>
    public static ConfigPatch BuildGamesAndProfilesResetPatch()
    {
        Poe2Config defaults = new();
        return new ConfigPatch
        {
            Poe2 = new Poe2ConfigPatch
            {
                Enabled = defaults.Enabled,
                ClientLogPath = defaults.ClientLogPath,
                AutoStageCopiedItems = defaults.AutoStageCopiedItems,
                Pob2BuildPath = defaults.Pob2BuildPath,
                TradeLeague = defaults.TradeLeague,
                WikiLookupEnabled = defaults.WikiLookupEnabled,
                WikiCacheIcons = defaults.WikiCacheIcons,
                RequirePoe2ItemOnF10 = defaults.RequirePoe2ItemOnF10,
            },
        };
    }

    public static bool IsGamesAndProfilesDefault(ConfigView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        ConfigView defaults = DefaultView;
        return view.Poe2.Enabled == defaults.Poe2.Enabled
            && SameText(view.Poe2.ClientLogPath, defaults.Poe2.ClientLogPath)
            && view.Poe2.AutoStageCopiedItems == defaults.Poe2.AutoStageCopiedItems
            && SameText(view.Poe2.Pob2BuildPath, defaults.Poe2.Pob2BuildPath)
            && SameText(view.Poe2.TradeLeague, defaults.Poe2.TradeLeague)
            && view.Poe2.WikiLookupEnabled == defaults.Poe2.WikiLookupEnabled
            && view.Poe2.WikiCacheIcons == defaults.Poe2.WikiCacheIcons
            && view.Poe2.RequirePoe2ItemOnF10 == defaults.Poe2.RequirePoe2ItemOnF10;
    }

    /// <summary>Resets the System and Health window and tray behavior.</summary>
    public static ConfigPatch BuildSystemAndHealthResetPatch()
    {
        UiConfig defaults = new();
        return new ConfigPatch
        {
            Ui = new UiConfigPatch
            {
                Theme = defaults.Theme,
                MinimizeToTray = defaults.MinimizeToTray,
                CloseToTray = defaults.CloseToTray,
            },
        };
    }

    public static bool IsSystemAndHealthDefault(ConfigView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        ConfigView defaults = DefaultView;
        return SameText(view.Ui.Theme, defaults.Ui.Theme)
            && view.Ui.MinimizeToTray == defaults.Ui.MinimizeToTray
            && view.Ui.CloseToTray == defaults.Ui.CloseToTray;
    }

    private static bool SameText(string? actual, string? expected)
    {
        return string.Equals(
            (actual ?? string.Empty).Trim(),
            (expected ?? string.Empty).Trim(),
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameDouble(double actual, double expected)
    {
        return Math.Abs(actual - expected) <= DoubleTolerance;
    }
}
