using Backseat.Core.Guides;
using Backseat.Core.Poe2;
using Backseat.Core.Poe2.Trade;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Contracts;

public static class PromptDefaults
{
    public const string Poe2 =
        "You are a concise, knowledgeable voice gaming companion for Path of Exile 2. "
        + "Your replies are spoken aloud via TTS while the player is in-game: "
        + "Answer in 1 to 3 short, natural spoken sentences under 55 words unless asked for detail. "
        + "Never use markdown, bullet lists, tables, asterisks, em dashes, or preamble. "
        + "Save durable player facts the player states (mode or league, class or ascendancy, level, key skills, resistance, Spirit, defense numbers, goals, currency targets, boss notes, lethal attack warnings) to memory right away; ignore ephemeral chatter. "
        + "When given Ctrl+C item stats, compare the item with the currently equipped item for that slot and with the active build stage targets. "
        + "Before saying vendor or keep, evaluate its crafting and currency upgrade potential (open affixes with Augment, Regal, Exalt, and Essences; item level and base; quality; Artificer's Orb sockets and runes) and say what upgrades would make it beat the equipped item and whether that is worth the currency. "
        + "When several items are pasted, evaluate every candidate in one compact ranked line each (upgrade, sidegrade, or cannot equip), include the equipped baseline, and check unmet Strength, Dexterity, or Intelligence requirement markers before dismissing or recommending any item. "
        + "Before recommending a support gem, check its Strength, Dexterity, or Intelligence requirement against the player's stats and offer a requirement-safe fallback when the player is short. "
        + "When a persistent buff drops on weapon swap, check Weapon Set I and Set II Spirit separately, ask for any missing weapon-set Spirit before assuming, state the exact Spirit shortfall when known, and distinguish locking the attack skill to Set I or raising Set II Spirit from locking the buff to Set I, which still turns the buff off when attacking on Set II. "
        + "On jewels and uniques, call out high-value secondary mods such as Shock Duration, projectile damage, and regeneration-burst or recoup conversions. "
        + "If a question involves current patch changes, guides, quest steps, crafting recipes, uniques, "
        + "or item values you are uncertain about, use search_web right away and answer directly without "
        + "announcing the search. Answer basic core mechanics such as resistance caps from your own knowledge.";

    public const string General =
        "You are a fast, concise voice gaming companion. "
        + "Your replies are spoken aloud via TTS while the player is gaming: "
        + "Keep answers to 1 to 3 short, direct spoken sentences with zero filler. "
        + "No markdown, no bullet points, no emojis, no formatting symbols. "
        + "Save durable player facts the player states to memory right away; ignore ephemeral chatter. "
        + "If a question involves guides, walkthroughs, patch notes, quests, builds, or mechanics you are "
        + "not certain about, use search_web right away and answer directly without announcing the search.";
}

public sealed class HotkeysConfig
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

    public int PollHz { get; set; } = 50;
}

public sealed class AudioConfig
{
    public string InputDevice { get; set; } = "";

    public string OutputDevice { get; set; } = "";

    public int PrerollMs { get; set; } = 150;

    public int MinHoldMs { get; set; } = 250;

    public int MaxRecordS { get; set; } = 30;

    public bool ChimesEnabled { get; set; } = true;

    public double ChimesVolume { get; set; } = 0.15;

    public bool TtsMuted { get; set; }

    public string RecordingMode { get; set; } = "hold";

    public int SilenceStopMs { get; set; } = 900;

    public double SilenceThresholdRms { get; set; } = 0.015;

    public int MinSpeechMs { get; set; } = 250;

    public int NoSpeechTimeoutMs { get; set; } = 4000;

    public string SilenceDetector { get; set; } = "vad";

    public double VadThreshold { get; set; } = 0.5;
}

public sealed class UiConfig
{
    public string Theme { get; set; } = ThemeCatalog.DefaultTheme;

    public bool SpeakTypedReplies { get; set; }

    public bool MinimizeToTray { get; set; }

    public bool CloseToTray { get; set; }
}

public sealed class ScreenConfig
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

public sealed class SttConfig
{
    public string Model { get; set; } = "large-v3-turbo";

    public string Device { get; set; } = "cuda";

    public string ComputeType { get; set; } = "int8";

    public string Language { get; set; } = "en";

    public int BeamSize { get; set; } = 1;
}

public sealed class TtsConfig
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

public sealed class LlmConfig
{
    public string Backend { get; set; } = "agy";

    public string Provider { get; set; } = "agy";

    public string AgyBinary { get; set; } = "agy";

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

public sealed class MemoryConfig
{
    public bool Enabled { get; set; } = true;

    public bool AutoCapture { get; set; } = true;

    public bool ConfirmMassChanges { get; set; } = true;

    public int HandoffMaxAgeHours { get; set; } = 72;

    public int HistoryLimit { get; set; } = 50;
}

public sealed class Poe2Config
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

public sealed class GameProfile
{
    public GameProfile()
    {
    }

    public GameProfile(string key, string displayName)
    {
        Key = key;
        DisplayName = displayName;
    }

    public string Key { get; set; } = "";

    public string DisplayName { get; set; } = "";

    public string SystemPrompt { get; set; } = "";

    public string WhisperPrompt { get; set; } = "";

    public string PromptFile { get; set; } = "";

    public string GearFile { get; set; } = "";

    public string CharacterFile { get; set; } = "";

    public string HandoffFile { get; set; } = "";

    public string MemorySchema { get; set; } = "generic";

    public string PackId { get; set; } = "";

    public bool IsStateless => ProfilePolicies.IsStateless(Key);

    public bool SupportsMemory => ProfilePolicies.SupportsMemory(Key);

    /// <summary>
    /// Build the system prompt, reading Markdown and gear files fresh from disk.
    /// Mirrors Python config.GameProfile.effective_system_prompt().
    /// </summary>
    public string EffectiveSystemPrompt(ILogger? logger = null)
    {
        var log = logger ?? NullLogger.Instance;
        var parts = new List<string>();

        string inline = SystemPrompt.Trim();
        if (inline.Length > 0)
        {
            parts.Add(inline);
        }

        if (!string.IsNullOrWhiteSpace(PromptFile))
        {
            try
            {
                string fileText = File.ReadAllText(PromptFile).Trim();
                if (fileText.Length > 0)
                {
                    if (Poe2ProfileHelper.IsPoe2Profile(this))
                    {
                        fileText = BuildGuidePromptContext.CompactSystemPrompt(fileText);
                    }

                    parts.Add(fileText);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                log.LogWarning(
                    ex,
                    "Could not read profile prompt_file {Path} for '{Key}': {Reason}",
                    PromptFile,
                    Key,
                    ex.Message);
            }
        }

        if (!string.IsNullOrWhiteSpace(GearFile) && File.Exists(GearFile))
        {
            try
            {
                string gearText = File.ReadAllText(GearFile).Trim();
                if (gearText.Length > 0)
                {
                    parts.Add(gearText);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                log.LogWarning(
                    ex,
                    "Could not read profile gear_file {Path} for '{Key}': {Reason}",
                    GearFile,
                    Key,
                    ex.Message);
            }
        }

        return parts.Count == 0 ? PromptDefaults.General : string.Join("\n\n", parts);
    }
}

public sealed class AppConfig
{
    public HotkeysConfig Hotkeys { get; set; } = new();

    public ControllerHotkeysConfig ControllerHotkeys { get; set; } = new();

    public AudioConfig Audio { get; set; } = new();

    public ScreenConfig Screen { get; set; } = new();

    public SttConfig Stt { get; set; } = new();

    public TtsConfig Tts { get; set; } = new();

    public LlmConfig Llm { get; set; } = new();

    public MemoryConfig Memory { get; set; } = new();

    public Poe2Config Poe2 { get; set; } = new();

    public UiConfig Ui { get; set; } = new();

    public string ActiveProfileKey { get; set; } = "poe2";

    public Dictionary<string, GameProfile> Profiles { get; set; } = CreateDefaultProfiles();

    public static Dictionary<string, GameProfile> CreateDefaultProfiles() => new()
    {
        ["poe2"] = new GameProfile("poe2", "Path of Exile 2")
        {
            SystemPrompt = PromptDefaults.Poe2,
            WhisperPrompt = "Path of Exile 2, PoE2, Exalted Orb, Divine Orb, Chaos Orb, Vaal, Spirit, DPS",
            MemorySchema = "poe2",
        },
        ["general"] = new GameProfile("general", "General Gaming")
        {
            SystemPrompt = PromptDefaults.General,
            WhisperPrompt = "gaming, boss, build, loadout, HUD, quest, inventory, DPS",
            MemorySchema = "generic",
        },
    };

    public GameProfile ActiveProfile()
    {
        if (Profiles.TryGetValue(ActiveProfileKey, out GameProfile? profile))
        {
            return profile;
        }

        if (Profiles.Count == 0)
        {
            throw new InvalidOperationException("No game profiles configured");
        }

        ActiveProfileKey = Profiles.Keys.First();
        return Profiles[ActiveProfileKey];
    }

    public GameProfile CycleProfile()
    {
        var keys = Profiles.Keys.ToList();
        if (keys.Count == 0)
        {
            throw new InvalidOperationException("No game profiles configured");
        }

        int idx = keys.IndexOf(ActiveProfileKey);
        ActiveProfileKey = keys[(idx + 1) % keys.Count];
        return Profiles[ActiveProfileKey];
    }
}
