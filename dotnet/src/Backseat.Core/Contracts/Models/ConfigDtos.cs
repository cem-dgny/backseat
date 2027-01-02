using Backseat.Core.Poe2.Trade;

namespace Backseat.Core.Contracts;

public sealed record HotkeysConfigView
{
    public string PttVision { get; set; } = "F9";

    public string PttClipboard { get; set; } = "";

    public string PttVoiceOnly { get; set; } = "";

    public string Conversation { get; set; } = "F8";

    public string StopSpeaking { get; set; } = "CTRL+SHIFT+X";

    public string SnapVision { get; set; } = "CTRL+F9";

    public string SnapClipboard { get; set; } = "CTRL+F10";

    public string SwitchProfile { get; set; } = "CTRL+SHIFT+P";

    public string ResetMemory { get; set; } = "CTRL+SHIFT+R";

    public string SaveGear { get; set; } = "CTRL+SHIFT+G";

    public string CompactSession { get; set; } = "";

    public string ToggleMicMute { get; set; } = "";

    public string ToggleHotMic { get; set; } = "";
}

public sealed record ControllerHotkeysConfigView
{
    public bool Enabled { get; set; }

    public string DeviceMode { get; set; } = "auto";

    public int DeviceSlot { get; set; }

    public string GlyphStyle { get; set; } = "auto";

    public string ActivationMode { get; set; } = "chord";

    public int HoldThresholdMs { get; set; } = 400;

    public string VoiceTriggerMode { get; set; } = "tap";

    public int PollHz { get; set; } = 60;

    public string Conversation { get; set; } = "";

    public string PttVision { get; set; } = "";

    public string PttClipboard { get; set; } = "";

    public string PttVoiceOnly { get; set; } = "";

    public string StopSpeaking { get; set; } = "";

    public string ToggleMute { get; set; } = "";

    public string SnapVision { get; set; } = "";
}

public sealed record AudioConfigView
{
    public string InputDevice { get; set; } = "";

    public string OutputDevice { get; set; } = "";

    public bool ChimesEnabled { get; set; } = true;

    public double ChimesVolume { get; set; } = 0.15;

    public bool TtsMuted { get; set; }

    public int MinHoldMs { get; set; } = 250;

    public int MaxRecordS { get; set; } = 30;

    public string RecordingMode { get; set; } = "hold";

    public int SilenceStopMs { get; set; } = 900;

    public double SilenceThresholdRms { get; set; } = 0.015;

    public int MinSpeechMs { get; set; } = 250;

    public int NoSpeechTimeoutMs { get; set; } = 4000;

    public string SilenceDetector { get; set; } = "vad";

    public double VadThreshold { get; set; } = 0.5;
}

public sealed record UiConfigView
{
    public string Theme { get; set; } = ThemeCatalog.DefaultTheme;

    public bool SpeakTypedReplies { get; set; }

    public bool MinimizeToTray { get; set; }

    public bool CloseToTray { get; set; }
}

public sealed record ScreenConfigView
{
    public int MaxWidth { get; set; } = 1600;

    public string Format { get; set; } = "jpeg";

    public int Quality { get; set; } = 85;

    public bool CaptureActiveMonitor { get; set; } = true;

    public int MaxStagedImages { get; set; } = 4;

    public int MaxStagedClips { get; set; } = 10;

    public int StagingTtlSeconds { get; set; } = 90;

    public bool DedupeLiveCapture { get; set; } = true;
}

public sealed record SttConfigView
{
    public string Model { get; set; } = "large-v3-turbo";

    public string Device { get; set; } = "cuda";

    public string ComputeType { get; set; } = "int8";

    public string Language { get; set; } = "en";
}

public sealed record TtsConfigView
{
    public string Engine { get; set; } = TtsEngineCatalog.Kokoro;

    public string Voice { get; set; } = TtsEngineCatalog.DefaultKokoroVoice;

    public string PocketVoice { get; set; } = TtsEngineCatalog.DefaultPocketVoice;

    public string SupertonicVoice { get; set; } = TtsEngineCatalog.DefaultSupertonicVoice;

    public string SupertonicLanguage { get; set; } = TtsEngineCatalog.DefaultSupertonicLanguage;

    public int SupertonicSteps { get; set; } = TtsEngineCatalog.DefaultSupertonicSteps;

    public string ZonosVoice { get; set; } = TtsEngineCatalog.DefaultZonosVoice;

    public bool ZonosUseGpu { get; set; } = TtsEngineCatalog.DefaultZonosUseGpu;

    public int ZonosIdleUnloadMinutes { get; set; } = TtsEngineCatalog.DefaultZonosIdleUnloadMinutes;

    public double Speed { get; set; } = 1.08;

    public double Volume { get; set; } = 1.0;

    public string Device { get; set; } = "cuda";
}

public sealed record LlmConfigView
{
    public string Backend { get; set; } = "agy";

    public string Provider { get; set; } = "agy";

    public string Model { get; set; } = "gemini-4-neon-low";

    public string Effort { get; set; } = "";

    public int MaxTurns { get; set; } = 20;

    public int IdleResetSeconds { get; set; } = 600;

    public int TurnTimeoutSeconds { get; set; } = 45;

    public bool AutoCompact { get; set; } = true;

    public int CompactAtTurns { get; set; } = 16;

    public int CompactIdleSeconds { get; set; } = 300;

    public int CompactTimeoutSeconds { get; set; } = 60;

    public int CompactBargeWaitMs { get; set; } = 2500;

    public bool CompactPrewarm { get; set; } = true;

    public bool GeminiSearchGrounding { get; set; }

    public string ApiBaseUrl { get; set; } = "";
}

public sealed record MemoryConfigView
{
    public bool Enabled { get; set; } = true;

    public bool AutoCapture { get; set; } = true;

    public bool ConfirmMassChanges { get; set; } = true;

    public int HandoffMaxAgeHours { get; set; } = 72;

    public int HistoryLimit { get; set; } = 50;
}

public sealed record Poe2ConfigView
{
    public bool Enabled { get; set; } = true;

    public string ClientLogPath { get; set; } = "";

    public bool AutoStageCopiedItems { get; set; }

    public string Pob2BuildPath { get; set; } = "";

    public string TradeLeague { get; set; } = Poe2TradeLeagues.DefaultSeasonalLeague;

    public bool WikiLookupEnabled { get; set; } = true;

    public bool WikiCacheIcons { get; set; } = true;

    public bool RequirePoe2ItemOnF10 { get; set; } = true;
}

public sealed record ConfigView
{
    public HotkeysConfigView Hotkeys { get; set; } = new();

    public ControllerHotkeysConfigView ControllerHotkeys { get; set; } = new();

    public AudioConfigView Audio { get; set; } = new();

    public ScreenConfigView Screen { get; set; } = new();

    public SttConfigView Stt { get; set; } = new();

    public TtsConfigView Tts { get; set; } = new();

    public LlmConfigView Llm { get; set; } = new();

    public MemoryConfigView Memory { get; set; } = new();

    public Poe2ConfigView Poe2 { get; set; } = new();

    public UiConfigView Ui { get; set; } = new();

    public string ActiveProfile { get; set; } = "poe2";
}

public sealed record HotkeysConfigPatch
{
    public string? PttVision { get; init; }

    public string? PttClipboard { get; init; }

    public string? PttVoiceOnly { get; init; }

    public string? Conversation { get; init; }

    public string? StopSpeaking { get; init; }

    public string? SnapVision { get; init; }

    public string? SnapClipboard { get; init; }

    public string? SwitchProfile { get; init; }

    public string? ResetMemory { get; init; }

    public string? SaveGear { get; init; }

    public string? CompactSession { get; init; }

    public string? ToggleMicMute { get; init; }

    public string? ToggleHotMic { get; init; }
}

public sealed record ControllerHotkeysConfigPatch
{
    public bool? Enabled { get; init; }

    public string? DeviceMode { get; init; }

    public int? DeviceSlot { get; init; }

    public string? GlyphStyle { get; init; }

    public string? ActivationMode { get; init; }

    public int? HoldThresholdMs { get; init; }

    public string? VoiceTriggerMode { get; init; }

    public int? PollHz { get; init; }

    public string? Conversation { get; init; }

    public string? PttVision { get; init; }

    public string? PttClipboard { get; init; }

    public string? PttVoiceOnly { get; init; }

    public string? StopSpeaking { get; init; }

    public string? ToggleMute { get; init; }

    public string? SnapVision { get; init; }
}

public sealed record AudioConfigPatch
{
    public string? InputDevice { get; init; }

    public string? OutputDevice { get; init; }

    public bool? ChimesEnabled { get; init; }

    public double? ChimesVolume { get; init; }

    public bool? TtsMuted { get; init; }

    public int? MinHoldMs { get; init; }

    public int? MaxRecordS { get; init; }

    public string? RecordingMode { get; init; }

    public int? SilenceStopMs { get; init; }

    public double? SilenceThresholdRms { get; init; }

    public int? MinSpeechMs { get; init; }

    public int? NoSpeechTimeoutMs { get; init; }

    public string? SilenceDetector { get; init; }

    public double? VadThreshold { get; init; }
}

public sealed record UiConfigPatch
{
    public string? Theme { get; init; }

    public bool? SpeakTypedReplies { get; init; }

    public bool? MinimizeToTray { get; init; }

    public bool? CloseToTray { get; init; }
}

public sealed record ScreenConfigPatch
{
    public int? MaxWidth { get; init; }

    public string? Format { get; init; }

    public int? Quality { get; init; }

    public bool? CaptureActiveMonitor { get; init; }
}

public sealed record LlmConfigPatch
{
    public string? Provider { get; init; }

    public string? Model { get; init; }

    public string? Effort { get; init; }

    public int? MaxTurns { get; init; }

    public int? IdleResetSeconds { get; init; }

    public bool? AutoCompact { get; init; }

    public int? CompactAtTurns { get; init; }

    public int? CompactIdleSeconds { get; init; }

    public int? CompactTimeoutSeconds { get; init; }

    public int? CompactBargeWaitMs { get; init; }

    public bool? CompactPrewarm { get; init; }

    public bool? GeminiSearchGrounding { get; init; }

    public string? ApiBaseUrl { get; init; }
}

public sealed record MemoryConfigPatch
{
    public bool? Enabled { get; init; }

    public bool? AutoCapture { get; init; }

    public bool? ConfirmMassChanges { get; init; }

    public int? HandoffMaxAgeHours { get; init; }

    public int? HistoryLimit { get; init; }
}

public sealed record Poe2ConfigPatch
{
    public bool? Enabled { get; init; }

    public string? ClientLogPath { get; init; }

    public bool? AutoStageCopiedItems { get; init; }

    public string? Pob2BuildPath { get; init; }

    public string? TradeLeague { get; init; }

    public bool? WikiLookupEnabled { get; init; }

    public bool? WikiCacheIcons { get; init; }

    public bool? RequirePoe2ItemOnF10 { get; init; }
}

public sealed record SttConfigPatch
{
    public string? Device { get; init; }
}

public sealed record TtsConfigPatch
{
    public string? Engine { get; init; }

    public string? Voice { get; init; }

    public string? PocketVoice { get; init; }

    public string? SupertonicVoice { get; init; }

    public string? SupertonicLanguage { get; init; }

    public int? SupertonicSteps { get; init; }

    public string? ZonosVoice { get; init; }

    public bool? ZonosUseGpu { get; init; }

    public int? ZonosIdleUnloadMinutes { get; init; }

    public double? Speed { get; init; }

    public double? Volume { get; init; }

    public string? Device { get; init; }
}

public sealed record ConfigPatch
{
    public HotkeysConfigPatch? Hotkeys { get; init; }

    public ControllerHotkeysConfigPatch? ControllerHotkeys { get; init; }

    public AudioConfigPatch? Audio { get; init; }

    public ScreenConfigPatch? Screen { get; init; }

    public LlmConfigPatch? Llm { get; init; }

    public MemoryConfigPatch? Memory { get; init; }

    public Poe2ConfigPatch? Poe2 { get; init; }

    public SttConfigPatch? Stt { get; init; }

    public TtsConfigPatch? Tts { get; init; }

    public UiConfigPatch? Ui { get; init; }
}

public sealed record ConfigPatchResult
{
    public ConfigView Config { get; init; } = new();

    public IReadOnlyList<string> RestartRequired { get; init; } = [];
}

public sealed record ProfileDocument
{
    public string Key { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string PromptFile { get; init; } = "";

    public string GearFile { get; init; } = "";

    public string Content { get; init; } = "";
}
