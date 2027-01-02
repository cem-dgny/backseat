using System.Collections.Generic;
using System.Globalization;
using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;
using Backseat.Core.Llm;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Config;

/// <summary>
/// Loads AppConfig from TOML with Python-parity defaults, coercions, profile
/// path resolution, and legacy compaction migration.
/// </summary>
public sealed class ConfigLoader : IConfigLoader
{
    // The original 20s default was too tight for full-context agy summary turns.
    private const int LegacyCompactTimeoutSeconds = 20;

    private readonly ILogger _logger;

    public ConfigLoader()
        : this(NullLogger.Instance)
    {
    }

    public ConfigLoader(ILogger? logger)
    {
        _logger = logger ?? NullLogger.Instance;
    }

    public AppConfig Load(string configPath, bool createIfMissing = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(configPath);

        string fullPath = Path.GetFullPath(configPath);
        if (!File.Exists(fullPath))
        {
            string? directory = Path.GetDirectoryName(fullPath);
            string examplePath = Path.Combine(directory ?? string.Empty, "config.example.toml");
            if (createIfMissing && File.Exists(examplePath))
            {
                File.Copy(examplePath, fullPath);
            }
            else
            {
                var defaults = new AppConfig();
                ConfigValidator.ValidateConfig(defaults);
                return defaults;
            }
        }

        string text = File.ReadAllText(fullPath);
        return Parse(text, fullPath);
    }

    public AppConfig Parse(string tomlText, string configPath)
    {
        ArgumentNullException.ThrowIfNull(tomlText);
        ArgumentException.ThrowIfNullOrEmpty(configPath);

        string fullPath = Path.GetFullPath(configPath);
        string configDirectory = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();

        TomlConfigDocument doc = TomlConfigCodec.Parse(tomlText);
        TomlTableData raw = doc.Root;

        TomlTableData rawProfiles = new();
        if (raw.TryGetValue("profiles", out object? rawProfilesValue) && rawProfilesValue is not null)
        {
            if (rawProfilesValue is TomlTableData profileTable)
            {
                rawProfiles = profileTable;
            }
            else
            {
                throw new ConfigValidationException("[profiles] must be a table");
            }
        }

        string activeKey = "poe2";
        if (rawProfiles.TryGetValue("active", out object? activeValue))
        {
            activeKey = PythonStr(activeValue);
        }

        var profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> pair in rawProfiles)
        {
            if (string.Equals(pair.Key, "active", StringComparison.Ordinal))
            {
                continue;
            }

            if (pair.Value is not TomlTableData profileTable)
            {
                continue;
            }

            profiles[pair.Key] = BuildProfile(pair.Key, profileTable, configDirectory);
        }

        if (profiles.Count == 0)
        {
            profiles = AppConfig.CreateDefaultProfiles();
            if (!profiles.ContainsKey(activeKey))
            {
                activeKey = profiles.Keys.First();
            }
        }

        raw.TryGetValue("llm", out object? rawLlm);
        LlmConfig llm = MergeLlm(rawLlm);
        if (rawLlm is TomlTableData rawLlmTable)
        {
            var llmDefaults = new LlmConfig();
            if (rawLlmTable.ContainsKey("max_turns")
                && !rawLlmTable.ContainsKey("compact_at_turns")
                && llm.MaxTurns >= 3
                && llm.MaxTurns <= llmDefaults.CompactAtTurns)
            {
                llm.CompactAtTurns = Math.Max(2, llm.MaxTurns - 2);
            }

            if (rawLlmTable.ContainsKey("idle_reset_seconds")
                && !rawLlmTable.ContainsKey("compact_idle_seconds")
                && llm.IdleResetSeconds <= llmDefaults.CompactIdleSeconds)
            {
                llm.CompactIdleSeconds = FloorDiv2(llm.IdleResetSeconds);
            }
        }

        raw.TryGetValue("hotkeys", out object? rawHotkeys);
        raw.TryGetValue("controller_hotkeys", out object? rawControllerHotkeys);
        raw.TryGetValue("audio", out object? rawAudio);
        raw.TryGetValue("screen", out object? rawScreen);
        raw.TryGetValue("stt", out object? rawStt);
        raw.TryGetValue("tts", out object? rawTts);
        raw.TryGetValue("memory", out object? rawMemory);
        raw.TryGetValue("poe2", out object? rawPoe2);
        raw.TryGetValue("ui", out object? rawUi);

        var cfg = new AppConfig
        {
            Hotkeys = MergeHotkeys(rawHotkeys),
            ControllerHotkeys = MergeControllerHotkeys(rawControllerHotkeys),
            Audio = MergeAudio(rawAudio),
            Screen = MergeScreen(rawScreen),
            Stt = MergeStt(rawStt),
            Tts = MergeTts(rawTts),
            Llm = llm,
            Memory = MergeMemory(rawMemory),
            Poe2 = MergePoe2(rawPoe2),
            Ui = MergeUi(rawUi),
            ActiveProfileKey = activeKey,
            Profiles = profiles,
        };

        ConfigValidator.ValidateConfig(cfg);
        return cfg;
    }

    private GameProfile BuildProfile(string key, TomlTableData table, string configDirectory)
    {
        string section = $"profiles.{key}";

        string promptFileRaw = table.TryGetValue("prompt_file", out object? promptFileValue)
            ? ConfigValidator.CoerceString(section, "prompt_file", promptFileValue)
            : string.Empty;
        string promptFile = ResolveOptionalPath(configDirectory, promptFileRaw.Trim());

        string gearFileRaw = table.TryGetValue("gear_file", out object? gearFileValue)
            ? ConfigValidator.CoerceString(section, "gear_file", gearFileValue)
            : string.Empty;
        string gearFile = ResolveOptionalPath(configDirectory, gearFileRaw.Trim());

        string characterFile;
        if (table.TryGetValue("character_file", out object? characterFileValue))
        {
            string characterRaw = ConfigValidator.CoerceString(section, "character_file", characterFileValue).Trim();
            characterFile = ResolveOptionalPath(configDirectory, characterRaw);
        }
        else
        {
            characterFile = Path.GetFullPath(
                Path.Combine(configDirectory, "profiles", $"{key}_character.json"));
        }

        string handoffFile;
        if (table.TryGetValue("handoff_file", out object? handoffFileValue))
        {
            string handoffRaw = ConfigValidator.CoerceString(section, "handoff_file", handoffFileValue).Trim();
            handoffFile = ResolveOptionalPath(configDirectory, handoffRaw);
        }
        else
        {
            handoffFile = Path.GetFullPath(
                Path.Combine(configDirectory, "profiles", $"{key}_handoff.md"));
        }

        string memorySchema;
        if (table.TryGetValue("memory_schema", out object? memorySchemaValue))
        {
            memorySchema = ConfigValidator.CoerceString(section, "memory_schema", memorySchemaValue).Trim();
        }
        else
        {
            memorySchema = string.Equals(key, "poe2", StringComparison.Ordinal) ? "poe2" : "generic";
        }

        string systemPrompt;
        if (table.TryGetValue("system_prompt", out object? systemPromptValue))
        {
            systemPrompt = ConfigValidator.CoerceString(section, "system_prompt", systemPromptValue).Trim();
        }
        else
        {
            systemPrompt = promptFile.Length > 0 ? string.Empty : PromptDefaults.General;
        }

        string whisperPrompt = table.TryGetValue("whisper_prompt", out object? whisperValue)
            ? PythonStr(whisperValue).Trim()
            : string.Empty;

        string displayName = table.TryGetValue("display_name", out object? displayValue)
            ? PythonStr(displayValue)
            : key;

        string packId = table.TryGetValue("pack_id", out object? packIdValue)
            ? ConfigValidator.CoerceString(section, "pack_id", packIdValue).Trim()
            : string.Empty;

        return new GameProfile
        {
            Key = key,
            DisplayName = displayName,
            SystemPrompt = systemPrompt,
            WhisperPrompt = whisperPrompt,
            PromptFile = promptFile,
            GearFile = gearFile,
            CharacterFile = characterFile,
            HandoffFile = handoffFile,
            MemorySchema = memorySchema,
            PackId = packId,
        };
    }

    private HotkeysConfig MergeHotkeys(object? raw)
    {
        var cfg = new HotkeysConfig();
        if (raw is null)
        {
            return cfg;
        }

        TomlTableData table = RequireTable(raw, "hotkeys");
        bool conversationExplicit = false;
        var explicitBindings = new List<(string Key, string Value)>();
        foreach (KeyValuePair<string, object?> pair in table)
        {
            string key = pair.Key;
            object? value = pair.Value;
            if ((key is "ptt_vision" or "ptt_clipboard" or "ptt_voice_only" or "stop_speaking"
                or "snap_vision" or "snap_clipboard" or "switch_profile" or "reset_memory"
                or "save_gear" or "compact_session" or "conversation" or "toggle_mic_mute"
                or "toggle_hot_mic")
                && value is string rawBinding)
            {
                string trimmedBinding = rawBinding.Trim();
                if (trimmedBinding.Length > 0)
                {
                    explicitBindings.Add((key, trimmedBinding));
                }
            }

            switch (key)
            {
                case "ptt_vision":
                    cfg.PttVision = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    break;
                case "ptt_clipboard":
                    cfg.PttClipboard = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    break;
                case "ptt_voice_only":
                    cfg.PttVoiceOnly = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    break;
                case "conversation":
                    cfg.Conversation = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    conversationExplicit = true;
                    break;
                case "stop_speaking":
                    cfg.StopSpeaking = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    break;
                case "snap_vision":
                    cfg.SnapVision = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    break;
                case "snap_clipboard":
                    cfg.SnapClipboard = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    break;
                case "switch_profile":
                    cfg.SwitchProfile = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    break;
                case "reset_memory":
                    cfg.ResetMemory = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    break;
                case "save_gear":
                    cfg.SaveGear = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    break;
                case "compact_session":
                    cfg.CompactSession = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    break;
                case "toggle_mic_mute":
                    cfg.ToggleMicMute = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    break;
                case "toggle_hot_mic":
                    cfg.ToggleHotMic = NormalizeHotkeyBinding(ConfigValidator.CoerceString("hotkeys", key, value));
                    break;
                case "poll_hz":
                    cfg.PollHz = ConfigValidator.CoerceInt("hotkeys", key, value);
                    break;
                default:
                    LogUnknownKey("hotkeys", key);
                    break;
            }
        }

        if (!conversationExplicit && !string.IsNullOrWhiteSpace(cfg.Conversation))
        {
            string defaultBinding = cfg.Conversation.Trim();
            int[] defaultKeys;
            try
            {
                defaultKeys = HotkeyBindingParser.Parse(defaultBinding);
            }
            catch (ArgumentException)
            {
                defaultKeys = [];
            }

            if (defaultKeys.Length > 0)
            {
                foreach ((string otherKey, string otherValue) in explicitBindings)
                {
                    int[] otherKeys;
                    try
                    {
                        otherKeys = HotkeyBindingParser.Parse(otherValue);
                    }
                    catch (ArgumentException)
                    {
                        continue;
                    }

                    if (SameBinding(defaultKeys, otherKeys))
                    {
                        cfg.Conversation = "";
                        _logger.LogWarning(
                            "hotkeys.conversation defaulted to '' because '{Binding}' is already bound to hotkeys.{Key} in your config.toml; rebind it in Settings -> Core Hotkeys.",
                            defaultBinding,
                            otherKey);
                        break;
                    }
                }
            }
        }

        return cfg;
    }

    private ControllerHotkeysConfig MergeControllerHotkeys(object? raw)
    {
        var cfg = new ControllerHotkeysConfig();
        if (raw is null)
        {
            return cfg;
        }

        TomlTableData table = RequireTable(raw, "controller_hotkeys");
        foreach (KeyValuePair<string, object?> pair in table)
        {
            string key = pair.Key;
            object? value = pair.Value;
            switch (key)
            {
                case "enabled":
                    cfg.Enabled = ConfigValidator.CoerceBool("controller_hotkeys", key, value);
                    break;
                case "device_mode":
                    cfg.DeviceMode = ConfigValidator.CoerceString("controller_hotkeys", key, value);
                    break;
                case "device_slot":
                    cfg.DeviceSlot = ConfigValidator.CoerceInt("controller_hotkeys", key, value);
                    break;
                case "glyph_style":
                    cfg.GlyphStyle = ConfigValidator.CoerceString("controller_hotkeys", key, value);
                    break;
                case "activation_mode":
                    cfg.ActivationMode = ConfigValidator.CoerceString("controller_hotkeys", key, value);
                    break;
                case "hold_threshold_ms":
                    cfg.HoldThresholdMs = ConfigValidator.CoerceInt("controller_hotkeys", key, value);
                    break;
                case "voice_trigger_mode":
                    cfg.VoiceTriggerMode = ConfigValidator.CoerceString("controller_hotkeys", key, value);
                    break;
                case "poll_hz":
                    cfg.PollHz = ConfigValidator.CoerceInt("controller_hotkeys", key, value);
                    break;
                case "conversation":
                    cfg.Conversation = NormalizeHotkeyBinding(
                        ConfigValidator.CoerceString("controller_hotkeys", key, value));
                    break;
                case "ptt_vision":
                    cfg.PttVision = NormalizeHotkeyBinding(
                        ConfigValidator.CoerceString("controller_hotkeys", key, value));
                    break;
                case "ptt_clipboard":
                    cfg.PttClipboard = NormalizeHotkeyBinding(
                        ConfigValidator.CoerceString("controller_hotkeys", key, value));
                    break;
                case "ptt_voice_only":
                    cfg.PttVoiceOnly = NormalizeHotkeyBinding(
                        ConfigValidator.CoerceString("controller_hotkeys", key, value));
                    break;
                case "stop_speaking":
                    cfg.StopSpeaking = NormalizeHotkeyBinding(
                        ConfigValidator.CoerceString("controller_hotkeys", key, value));
                    break;
                case "toggle_mute":
                    cfg.ToggleMute = NormalizeHotkeyBinding(
                        ConfigValidator.CoerceString("controller_hotkeys", key, value));
                    break;
                case "snap_vision":
                    cfg.SnapVision = NormalizeHotkeyBinding(
                        ConfigValidator.CoerceString("controller_hotkeys", key, value));
                    break;
                default:
                    LogUnknownKey("controller_hotkeys", key);
                    break;
            }
        }

        return cfg;
    }

    private static string NormalizeHotkeyBinding(string? value)
    {
        return (value ?? string.Empty).Trim();
    }

    private static bool SameBinding(int[] left, int[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        int[] leftSorted = [.. left];
        int[] rightSorted = [.. right];
        Array.Sort(leftSorted);
        Array.Sort(rightSorted);
        return leftSorted.AsSpan().SequenceEqual(rightSorted);
    }

    private AudioConfig MergeAudio(object? raw)
    {
        var cfg = new AudioConfig();
        if (raw is null)
        {
            return cfg;
        }

        TomlTableData table = RequireTable(raw, "audio");
        foreach (KeyValuePair<string, object?> pair in table)
        {
            string key = pair.Key;
            object? value = pair.Value;
            switch (key)
            {
                case "input_device":
                    cfg.InputDevice = ConfigValidator.CoerceString("audio", key, value);
                    break;
                case "output_device":
                    cfg.OutputDevice = ConfigValidator.CoerceString("audio", key, value);
                    break;
                case "preroll_ms":
                    cfg.PrerollMs = ConfigValidator.CoerceInt("audio", key, value);
                    break;
                case "min_hold_ms":
                    cfg.MinHoldMs = ConfigValidator.CoerceInt("audio", key, value);
                    break;
                case "max_record_s":
                    cfg.MaxRecordS = ConfigValidator.CoerceInt("audio", key, value);
                    break;
                case "chimes_enabled":
                    cfg.ChimesEnabled = ConfigValidator.CoerceBool("audio", key, value);
                    break;
                case "chimes_volume":
                    cfg.ChimesVolume = ConfigValidator.CoerceDouble("audio", key, value);
                    break;
                case "tts_muted":
                    cfg.TtsMuted = ConfigValidator.CoerceBool("audio", key, value);
                    break;
                case "recording_mode":
                    cfg.RecordingMode = ConfigValidator.CoerceString("audio", key, value);
                    break;
                case "silence_stop_ms":
                    cfg.SilenceStopMs = ConfigValidator.CoerceInt("audio", key, value);
                    break;
                case "silence_threshold_rms":
                    cfg.SilenceThresholdRms = ConfigValidator.CoerceDouble("audio", key, value);
                    break;
                case "min_speech_ms":
                    cfg.MinSpeechMs = ConfigValidator.CoerceInt("audio", key, value);
                    break;
                case "no_speech_timeout_ms":
                    cfg.NoSpeechTimeoutMs = ConfigValidator.CoerceInt("audio", key, value);
                    break;
                case "silence_detector":
                    cfg.SilenceDetector = ConfigValidator.CoerceString("audio", key, value);
                    break;
                case "vad_threshold":
                    cfg.VadThreshold = ConfigValidator.CoerceDouble("audio", key, value);
                    break;
                default:
                    LogUnknownKey("audio", key);
                    break;
            }
        }

        return cfg;
    }

    private ScreenConfig MergeScreen(object? raw)
    {
        var cfg = new ScreenConfig();
        if (raw is null)
        {
            return cfg;
        }

        TomlTableData table = RequireTable(raw, "screen");
        foreach (KeyValuePair<string, object?> pair in table)
        {
            string key = pair.Key;
            object? value = pair.Value;
            switch (key)
            {
                case "max_width":
                    cfg.MaxWidth = ConfigValidator.CoerceInt("screen", key, value);
                    break;
                case "format":
                    cfg.Format = ConfigValidator.CoerceString("screen", key, value);
                    break;
                case "quality":
                    cfg.Quality = ConfigValidator.CoerceInt("screen", key, value);
                    break;
                case "capture_active_monitor":
                    cfg.CaptureActiveMonitor = ConfigValidator.CoerceBool("screen", key, value);
                    break;
                case "max_staged_images":
                    cfg.MaxStagedImages = ConfigValidator.CoerceInt("screen", key, value);
                    break;
                case "max_staged_clips":
                    cfg.MaxStagedClips = ConfigValidator.CoerceInt("screen", key, value);
                    break;
                case "staging_ttl_seconds":
                    cfg.StagingTtlSeconds = ConfigValidator.CoerceInt("screen", key, value);
                    break;
                case "dedupe_live_capture":
                    cfg.DedupeLiveCapture = ConfigValidator.CoerceBool("screen", key, value);
                    break;
                default:
                    LogUnknownKey("screen", key);
                    break;
            }
        }

        return cfg;
    }

    private SttConfig MergeStt(object? raw)
    {
        var cfg = new SttConfig();
        if (raw is null)
        {
            return cfg;
        }

        TomlTableData table = RequireTable(raw, "stt");
        foreach (KeyValuePair<string, object?> pair in table)
        {
            string key = pair.Key;
            object? value = pair.Value;
            switch (key)
            {
                case "model":
                    cfg.Model = ConfigValidator.CoerceString("stt", key, value);
                    break;
                case "device":
                    cfg.Device = ConfigValidator.CoerceString("stt", key, value);
                    break;
                case "compute_type":
                    cfg.ComputeType = ConfigValidator.CoerceString("stt", key, value);
                    break;
                case "language":
                    cfg.Language = ConfigValidator.CoerceString("stt", key, value);
                    break;
                case "beam_size":
                    cfg.BeamSize = ConfigValidator.CoerceInt("stt", key, value);
                    break;
                default:
                    LogUnknownKey("stt", key);
                    break;
            }
        }

        return cfg;
    }

    private TtsConfig MergeTts(object? raw)
    {
        var cfg = new TtsConfig();
        if (raw is null)
        {
            return cfg;
        }

        TomlTableData table = RequireTable(raw, "tts");
        foreach (KeyValuePair<string, object?> pair in table)
        {
            string key = pair.Key;
            object? value = pair.Value;
            switch (key)
            {
                case "engine":
                    cfg.Engine = ConfigValidator.CoerceString("tts", key, value);
                    break;
                case "voice":
                    cfg.Voice = ConfigValidator.CoerceString("tts", key, value);
                    break;
                case "pocket_voice":
                    cfg.PocketVoice = ConfigValidator.CoerceString("tts", key, value);
                    break;
                case "supertonic_voice":
                    cfg.SupertonicVoice = ConfigValidator.CoerceString("tts", key, value);
                    break;
                case "supertonic_lang":
                    cfg.SupertonicLanguage = ConfigValidator.CoerceString("tts", key, value);
                    break;
                case "supertonic_steps":
                    cfg.SupertonicSteps = ConfigValidator.CoerceInt("tts", key, value);
                    break;
                case "zonos_voice":
                    cfg.ZonosVoice = ConfigValidator.CoerceString("tts", key, value);
                    break;
                case "zonos_use_gpu":
                    cfg.ZonosUseGpu = ConfigValidator.CoerceBool("tts", key, value);
                    break;
                case "zonos_idle_unload_minutes":
                    cfg.ZonosIdleUnloadMinutes = ConfigValidator.CoerceInt("tts", key, value);
                    break;
                case "speed":
                    cfg.Speed = ConfigValidator.CoerceDouble("tts", key, value);
                    break;
                case "volume":
                    cfg.Volume = ConfigValidator.CoerceDouble("tts", key, value);
                    break;
                case "device":
                    cfg.Device = ConfigValidator.CoerceString("tts", key, value);
                    break;
                default:
                    LogUnknownKey("tts", key);
                    break;
            }
        }

        return cfg;
    }

    private LlmConfig MergeLlm(object? raw)
    {
        var cfg = new LlmConfig();
        if (raw is null)
        {
            return cfg;
        }

        TomlTableData table = RequireTable(raw, "llm");
        foreach (KeyValuePair<string, object?> pair in table)
        {
            string key = pair.Key;
            object? value = pair.Value;
            switch (key)
            {
                case "backend":
                    cfg.Backend = ConfigValidator.CoerceString("llm", key, value);
                    break;
                case "provider":
                    string providerValue = ConfigValidator.CoerceString("llm", key, value);
                    if (string.Equals(
                            providerValue.Trim(),
                            LlmProviderCatalog.LegacyOmp,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogInformation("Migrating legacy llm.provider 'omp' to 'pi'");
                        providerValue = LlmProviderCatalog.Pi;
                    }

                    cfg.Provider = providerValue;
                    break;
                case "agy_binary":
                    cfg.AgyBinary = ConfigValidator.CoerceString("llm", key, value);
                    break;
                case "model":
                    cfg.Model = ConfigValidator.CoerceString("llm", key, value);
                    break;
                case "effort":
                    cfg.Effort = ConfigValidator.CoerceString("llm", key, value);
                    break;
                case "max_turns":
                    cfg.MaxTurns = ConfigValidator.CoerceInt("llm", key, value);
                    break;
                case "idle_reset_seconds":
                    cfg.IdleResetSeconds = ConfigValidator.CoerceInt("llm", key, value);
                    break;
                case "turn_timeout_seconds":
                    cfg.TurnTimeoutSeconds = ConfigValidator.CoerceInt("llm", key, value);
                    break;
                case "auto_compact":
                    cfg.AutoCompact = ConfigValidator.CoerceBool("llm", key, value);
                    break;
                case "compact_at_turns":
                    cfg.CompactAtTurns = ConfigValidator.CoerceInt("llm", key, value);
                    break;
                case "compact_idle_seconds":
                    cfg.CompactIdleSeconds = ConfigValidator.CoerceInt("llm", key, value);
                    break;
                case "compact_timeout_seconds":
                    cfg.CompactTimeoutSeconds = ConfigValidator.CoerceInt("llm", key, value);
                    break;
                case "compact_barge_wait_ms":
                    cfg.CompactBargeWaitMs = ConfigValidator.CoerceInt("llm", key, value);
                    break;
                case "compact_prewarm":
                    cfg.CompactPrewarm = ConfigValidator.CoerceBool("llm", key, value);
                    break;
                case "gemini_search_grounding":
                    cfg.GeminiSearchGrounding = ConfigValidator.CoerceBool("llm", key, value);
                    break;
                case "api_base_url":
                    cfg.ApiBaseUrl = ConfigValidator.CoerceString("llm", key, value);
                    break;
                default:
                    LogUnknownKey("llm", key);
                    break;
            }
        }

        if (cfg.CompactTimeoutSeconds == LegacyCompactTimeoutSeconds)
        {
            int migrated = new LlmConfig().CompactTimeoutSeconds;
            _logger.LogInformation(
                "Migrating legacy llm.compact_timeout_seconds={Legacy} to {Value}",
                cfg.CompactTimeoutSeconds,
                migrated);
            cfg.CompactTimeoutSeconds = migrated;
        }

        return cfg;
    }

    private MemoryConfig MergeMemory(object? raw)
    {
        var cfg = new MemoryConfig();
        if (raw is null)
        {
            return cfg;
        }

        TomlTableData table = RequireTable(raw, "memory");
        foreach (KeyValuePair<string, object?> pair in table)
        {
            string key = pair.Key;
            object? value = pair.Value;
            switch (key)
            {
                case "enabled":
                    cfg.Enabled = ConfigValidator.CoerceBool("memory", key, value);
                    break;
                case "auto_capture":
                    cfg.AutoCapture = ConfigValidator.CoerceBool("memory", key, value);
                    break;
                case "confirm_mass_changes":
                    cfg.ConfirmMassChanges = ConfigValidator.CoerceBool("memory", key, value);
                    break;
                case "handoff_max_age_hours":
                    cfg.HandoffMaxAgeHours = ConfigValidator.CoerceInt("memory", key, value);
                    break;
                case "history_limit":
                    cfg.HistoryLimit = ConfigValidator.CoerceInt("memory", key, value);
                    break;
                default:
                    LogUnknownKey("memory", key);
                    break;
            }
        }

        return cfg;
    }

    private Poe2Config MergePoe2(object? raw)
    {
        var cfg = new Poe2Config();
        if (raw is null)
        {
            return cfg;
        }

        TomlTableData table = RequireTable(raw, "poe2");
        foreach (KeyValuePair<string, object?> pair in table)
        {
            string key = pair.Key;
            object? value = pair.Value;
            switch (key)
            {
                case "enabled":
                    cfg.Enabled = ConfigValidator.CoerceBool("poe2", key, value);
                    break;
                case "client_log_path":
                    cfg.ClientLogPath = ConfigValidator.CoerceString("poe2", key, value);
                    break;
                case "auto_stage_copied_items":
                    cfg.AutoStageCopiedItems = ConfigValidator.CoerceBool("poe2", key, value);
                    break;
                case "pob2_build_path":
                    cfg.Pob2BuildPath = ConfigValidator.CoerceString("poe2", key, value);
                    break;
                case "trade_league":
                    cfg.TradeLeague = ConfigValidator.CoerceString("poe2", key, value);
                    break;
                case "wiki_lookup_enabled":
                    cfg.WikiLookupEnabled = ConfigValidator.CoerceBool("poe2", key, value);
                    break;
                case "wiki_cache_icons":
                    cfg.WikiCacheIcons = ConfigValidator.CoerceBool("poe2", key, value);
                    break;
                case "require_poe2_item_on_f10":
                    cfg.RequirePoe2ItemOnF10 = ConfigValidator.CoerceBool("poe2", key, value);
                    break;
                default:
                    LogUnknownKey("poe2", key);
                    break;
            }
        }

        return cfg;
    }

    private UiConfig MergeUi(object? raw)
    {
        var cfg = new UiConfig();
        if (raw is null)
        {
            return cfg;
        }

        TomlTableData table = RequireTable(raw, "ui");
        foreach (KeyValuePair<string, object?> pair in table)
        {
            string key = pair.Key;
            object? value = pair.Value;
            switch (key)
            {
                case "theme":
                    cfg.Theme = ThemeCatalog.NormalizeTheme(ConfigValidator.CoerceString("ui", key, value));
                    break;
                case "speak_typed_replies":
                    cfg.SpeakTypedReplies = ConfigValidator.CoerceBool("ui", key, value);
                    break;
                case "minimize_to_tray":
                    cfg.MinimizeToTray = ConfigValidator.CoerceBool("ui", key, value);
                    break;
                case "close_to_tray":
                    cfg.CloseToTray = ConfigValidator.CoerceBool("ui", key, value);
                    break;
                default:
                    LogUnknownKey("ui", key);
                    break;
            }
        }

        return cfg;
    }

    private static TomlTableData RequireTable(object raw, string section)
    {
        if (raw is TomlTableData table)
        {
            return table;
        }

        throw new ConfigValidationException($"[{section}] must be a table");
    }

    private void LogUnknownKey(string section, string key)
    {
        _logger.LogWarning("Ignoring unknown config key [{Section}].{Key}", section, key);
    }

    private static string ResolveOptionalPath(string baseDirectory, string value)
    {
        if (value.Length == 0)
        {
            return string.Empty;
        }

        return Path.IsPathFullyQualified(value)
            ? Path.GetFullPath(value)
            : Path.GetFullPath(Path.Combine(baseDirectory, value));
    }

    private static int FloorDiv2(int value)
    {
        return value >= 0 ? value / 2 : (int)Math.Floor(value / 2.0);
    }

    private static string PythonStr(object? value)
    {
        return value switch
        {
            null => "None",
            string text => text,
            bool flag => flag ? "True" : "False",
            int number => number.ToString(CultureInfo.InvariantCulture),
            long number => number.ToString(CultureInfo.InvariantCulture),
            double number => ConfigValidator.FormatDoubleForMessage(number),
            float number => ConfigValidator.FormatDoubleForMessage(number),
            _ => ConfigValidator.PythonRepr(value),
        };
    }
}
