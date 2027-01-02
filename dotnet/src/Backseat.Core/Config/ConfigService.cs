using System.Collections.Generic;
using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;
using Backseat.Core.Llm;
using Backseat.Core.Packs;
using Backseat.Core.Profiles;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Config;

/// <summary>
/// Validates UI patches, writes comment-preserving TOML atomically, then applies
/// the validated values to the shared AppConfig. Failures leave disk and memory
/// unchanged.
/// </summary>
public sealed class ConfigService : IConfigService, IProfileConfigStore
{
    private static readonly string[] RestartCanonicalOrder =
    [
        "audio.min_hold_ms",
        "audio.max_record_s",
        "llm.model",
        "llm.effort",
        "stt.device",
        "tts.device",
        "poe2.client_log_path",
        "poe2.enabled",
    ];

    private static readonly HashSet<string> HotReloadableKeys = new(StringComparer.Ordinal)
    {
        "audio.input_device",
        "audio.output_device",
        "audio.chimes_enabled",
        "audio.chimes_volume",
        "audio.tts_muted",
        "audio.recording_mode",
        "audio.silence_stop_ms",
        "audio.silence_threshold_rms",
        "audio.min_speech_ms",
        "audio.no_speech_timeout_ms",
        "audio.silence_detector",
        "audio.vad_threshold",
        "llm.provider",
        "llm.model",
        "llm.effort",
        "llm.max_turns",
        "llm.idle_reset_seconds",
        "llm.auto_compact",
        "llm.compact_at_turns",
        "llm.compact_idle_seconds",
        "llm.compact_timeout_seconds",
        "llm.compact_barge_wait_ms",
        "llm.compact_prewarm",
        "llm.gemini_search_grounding",
        "llm.api_base_url",
        "memory.enabled",
        "memory.auto_capture",
        "memory.confirm_mass_changes",
        "memory.handoff_max_age_hours",
        "memory.history_limit",
        "poe2.auto_stage_copied_items",
        "poe2.pob2_build_path",
        "poe2.trade_league",
        "poe2.wiki_lookup_enabled",
        "poe2.wiki_cache_icons",
        "poe2.require_poe2_item_on_f10",
        "screen.max_width",
        "screen.format",
        "screen.quality",
        "screen.capture_active_monitor",
        "tts.engine",
        "tts.speed",
        "tts.volume",
        "tts.voice",
        "tts.pocket_voice",
        "tts.supertonic_voice",
        "tts.supertonic_lang",
        "tts.supertonic_steps",
        "tts.zonos_voice",
        "tts.zonos_use_gpu",
        "tts.zonos_idle_unload_minutes",
        "hotkeys.ptt_vision",
        "hotkeys.ptt_clipboard",
        "hotkeys.ptt_voice_only",
        "hotkeys.conversation",
        "hotkeys.stop_speaking",
        "hotkeys.snap_vision",
        "hotkeys.snap_clipboard",
        "hotkeys.switch_profile",
        "hotkeys.reset_memory",
        "hotkeys.save_gear",
        "hotkeys.compact_session",
        "hotkeys.toggle_mic_mute",
        "hotkeys.toggle_hot_mic",
        "controller_hotkeys.enabled",
        "controller_hotkeys.device_mode",
        "controller_hotkeys.device_slot",
        "controller_hotkeys.glyph_style",
        "controller_hotkeys.activation_mode",
        "controller_hotkeys.hold_threshold_ms",
        "controller_hotkeys.voice_trigger_mode",
        "controller_hotkeys.poll_hz",
        "controller_hotkeys.conversation",
        "controller_hotkeys.ptt_vision",
        "controller_hotkeys.ptt_clipboard",
        "controller_hotkeys.ptt_voice_only",
        "controller_hotkeys.stop_speaking",
        "controller_hotkeys.toggle_mute",
        "controller_hotkeys.snap_vision",
        "ui.speak_typed_replies",
        "ui.minimize_to_tray",
        "ui.close_to_tray",
        "ui.theme",
    };

    private readonly string _configPath;
    private readonly IAtomicFileStore _fileStore;
    private readonly ILogger _logger;
    private readonly object _gate = new();

    public ConfigService(string configPath, AppConfig config)
        : this(configPath, config, null, null)
    {
    }

    public ConfigService(string configPath, AppConfig config, IAtomicFileStore? fileStore, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(configPath);
        ArgumentNullException.ThrowIfNull(config);

        _configPath = Path.GetFullPath(configPath);
        Config = config;
        _fileStore = fileStore ?? new AtomicFileStore();
        _logger = logger ?? NullLogger.Instance;
    }

    public ConfigService(string configPath, IConfigLoader loader, IAtomicFileStore? fileStore = null, ILogger? logger = null)
        : this(configPath, (loader ?? throw new ArgumentNullException(nameof(loader))).Load(configPath), fileStore, logger)
    {
    }

    public AppConfig Config { get; }

    public string ConfigPath => _configPath;

    public ConfigView GetView()
    {
        return ToView(Config);
    }

    public static ConfigView ToView(AppConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);

        return new ConfigView
        {
            Hotkeys = new HotkeysConfigView
            {
                PttVision = cfg.Hotkeys.PttVision,
                PttClipboard = cfg.Hotkeys.PttClipboard,
                PttVoiceOnly = cfg.Hotkeys.PttVoiceOnly,
                Conversation = cfg.Hotkeys.Conversation,
                StopSpeaking = cfg.Hotkeys.StopSpeaking,
                SnapVision = cfg.Hotkeys.SnapVision,
                SnapClipboard = cfg.Hotkeys.SnapClipboard,
                SwitchProfile = cfg.Hotkeys.SwitchProfile,
                ResetMemory = cfg.Hotkeys.ResetMemory,
                SaveGear = cfg.Hotkeys.SaveGear,
                CompactSession = cfg.Hotkeys.CompactSession,
                ToggleMicMute = cfg.Hotkeys.ToggleMicMute,
                ToggleHotMic = cfg.Hotkeys.ToggleHotMic,
            },
            ControllerHotkeys = new ControllerHotkeysConfigView
            {
                Enabled = cfg.ControllerHotkeys.Enabled,
                DeviceMode = cfg.ControllerHotkeys.DeviceMode,
                DeviceSlot = cfg.ControllerHotkeys.DeviceSlot,
                GlyphStyle = cfg.ControllerHotkeys.GlyphStyle,
                ActivationMode = cfg.ControllerHotkeys.ActivationMode,
                HoldThresholdMs = cfg.ControllerHotkeys.HoldThresholdMs,
                VoiceTriggerMode = cfg.ControllerHotkeys.VoiceTriggerMode,
                PollHz = cfg.ControllerHotkeys.PollHz,
                Conversation = cfg.ControllerHotkeys.Conversation,
                PttVision = cfg.ControllerHotkeys.PttVision,
                PttClipboard = cfg.ControllerHotkeys.PttClipboard,
                PttVoiceOnly = cfg.ControllerHotkeys.PttVoiceOnly,
                StopSpeaking = cfg.ControllerHotkeys.StopSpeaking,
                ToggleMute = cfg.ControllerHotkeys.ToggleMute,
                SnapVision = cfg.ControllerHotkeys.SnapVision,
            },
            Audio = new AudioConfigView
            {
                InputDevice = cfg.Audio.InputDevice,
                OutputDevice = cfg.Audio.OutputDevice,
                ChimesEnabled = cfg.Audio.ChimesEnabled,
                ChimesVolume = cfg.Audio.ChimesVolume,
                TtsMuted = cfg.Audio.TtsMuted,
                MinHoldMs = cfg.Audio.MinHoldMs,
                MaxRecordS = cfg.Audio.MaxRecordS,
                RecordingMode = cfg.Audio.RecordingMode,
                SilenceStopMs = cfg.Audio.SilenceStopMs,
                SilenceThresholdRms = cfg.Audio.SilenceThresholdRms,
                MinSpeechMs = cfg.Audio.MinSpeechMs,
                NoSpeechTimeoutMs = cfg.Audio.NoSpeechTimeoutMs,
                SilenceDetector = cfg.Audio.SilenceDetector,
                VadThreshold = cfg.Audio.VadThreshold,
            },
            Screen = new ScreenConfigView
            {
                MaxWidth = cfg.Screen.MaxWidth,
                Format = cfg.Screen.Format,
                Quality = cfg.Screen.Quality,
                CaptureActiveMonitor = cfg.Screen.CaptureActiveMonitor,
                MaxStagedImages = cfg.Screen.MaxStagedImages,
                MaxStagedClips = cfg.Screen.MaxStagedClips,
                StagingTtlSeconds = cfg.Screen.StagingTtlSeconds,
                DedupeLiveCapture = cfg.Screen.DedupeLiveCapture,
            },
            Stt = new SttConfigView
            {
                Model = cfg.Stt.Model,
                Device = cfg.Stt.Device,
                ComputeType = cfg.Stt.ComputeType,
                Language = cfg.Stt.Language,
            },
            Tts = new TtsConfigView
            {
                Engine = cfg.Tts.Engine,
                Voice = cfg.Tts.Voice,
                PocketVoice = cfg.Tts.PocketVoice,
                SupertonicVoice = cfg.Tts.SupertonicVoice,
                SupertonicLanguage = cfg.Tts.SupertonicLanguage,
                SupertonicSteps = cfg.Tts.SupertonicSteps,
                ZonosVoice = cfg.Tts.ZonosVoice,
                ZonosUseGpu = cfg.Tts.ZonosUseGpu,
                ZonosIdleUnloadMinutes = cfg.Tts.ZonosIdleUnloadMinutes,
                Speed = cfg.Tts.Speed,
                Volume = cfg.Tts.Volume,
                Device = cfg.Tts.Device,
            },
            Llm = new LlmConfigView
            {
                Backend = cfg.Llm.Backend,
                Provider = cfg.Llm.Provider,
                Model = cfg.Llm.Model,
                Effort = cfg.Llm.Effort,
                MaxTurns = cfg.Llm.MaxTurns,
                IdleResetSeconds = cfg.Llm.IdleResetSeconds,
                TurnTimeoutSeconds = cfg.Llm.TurnTimeoutSeconds,
                AutoCompact = cfg.Llm.AutoCompact,
                CompactAtTurns = cfg.Llm.CompactAtTurns,
                CompactIdleSeconds = cfg.Llm.CompactIdleSeconds,
                CompactTimeoutSeconds = cfg.Llm.CompactTimeoutSeconds,
                CompactBargeWaitMs = cfg.Llm.CompactBargeWaitMs,
                CompactPrewarm = cfg.Llm.CompactPrewarm,
                GeminiSearchGrounding = cfg.Llm.GeminiSearchGrounding,
                ApiBaseUrl = cfg.Llm.ApiBaseUrl,
            },
            Memory = new MemoryConfigView
            {
                Enabled = cfg.Memory.Enabled,
                AutoCapture = cfg.Memory.AutoCapture,
                ConfirmMassChanges = cfg.Memory.ConfirmMassChanges,
                HandoffMaxAgeHours = cfg.Memory.HandoffMaxAgeHours,
                HistoryLimit = cfg.Memory.HistoryLimit,
            },
            Poe2 = new Poe2ConfigView
            {
                Enabled = cfg.Poe2.Enabled,
                ClientLogPath = cfg.Poe2.ClientLogPath,
                AutoStageCopiedItems = cfg.Poe2.AutoStageCopiedItems,
                Pob2BuildPath = cfg.Poe2.Pob2BuildPath,
                TradeLeague = cfg.Poe2.TradeLeague,
                WikiLookupEnabled = cfg.Poe2.WikiLookupEnabled,
                WikiCacheIcons = cfg.Poe2.WikiCacheIcons,
                RequirePoe2ItemOnF10 = cfg.Poe2.RequirePoe2ItemOnF10,
            },
            Ui = new UiConfigView
            {
                Theme = cfg.Ui.Theme,
                SpeakTypedReplies = cfg.Ui.SpeakTypedReplies,
                MinimizeToTray = cfg.Ui.MinimizeToTray,
                CloseToTray = cfg.Ui.CloseToTray,
            },
            ActiveProfile = cfg.ActiveProfileKey,
        };
    }

    public Task<ConfigPatchResult> PatchAsync(ConfigPatch patch)
    {
        if (patch is null)
        {
            throw new ConfigValidationException("Config patch must be an object");
        }

        lock (_gate)
        {
            return Task.FromResult(PatchCore(patch));
        }
    }

    public Task AddProfileAsync(GameProfile profile, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(profile);
        lock (_gate)
        {
            string key = ProfileRules.NormalizeKey(profile.Key);
            string? keyError = ProfileRules.ValidateKeyShape(key);
            if (keyError is not null)
            {
                throw new ProfileValidationException(keyError);
            }

            foreach (string existingKey in Config.Profiles.Keys)
            {
                if (string.Equals(existingKey, key, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ProfileValidationException($"A profile with key '{key}' already exists.");
                }
            }

            string displayName = ProfileRules.ValidateDisplayName(profile.DisplayName);
            string schema = ProfileRules.ValidateMemorySchema(profile.MemorySchema);
            string promptFile = (profile.PromptFile ?? "").Trim();
            string systemPrompt = (profile.SystemPrompt ?? "").Trim();
            if (promptFile.Length == 0 && systemPrompt.Length == 0)
            {
                throw new ProfileValidationException("Profile prompt is required.");
            }

            string gearFile = (profile.GearFile ?? "").Trim();
            string characterFile = (profile.CharacterFile ?? "").Trim();
            string handoffFile = (profile.HandoffFile ?? "").Trim();
            string whisperPrompt = (profile.WhisperPrompt ?? "").Trim();
            string packId = (profile.PackId ?? "").Trim();
            if (packId.Length > 0 && !GamePackLimits.IsValidPackId(packId))
            {
                throw new ProfileValidationException("Game pack id is invalid.");
            }

            TomlConfigDocument doc = LoadProfileDocument();
            bool hasActive = doc.Root.TryGetValue("profiles", out object? profilesValue)
                && profilesValue is TomlTableData profilesTable
                && profilesTable.ContainsKey("active");
            if (!hasActive)
            {
                doc.SetValue("profiles", "active", Config.ActiveProfileKey);
            }

            string section = $"profiles.{key}";
            doc.SetValue(section, "display_name", displayName);
            if (promptFile.Length > 0)
            {
                doc.SetValue(section, "prompt_file", ToConfigRelativePath(promptFile));
            }

            if (gearFile.Length > 0)
            {
                doc.SetValue(section, "gear_file", ToConfigRelativePath(gearFile));
            }

            if (characterFile.Length > 0)
            {
                doc.SetValue(section, "character_file", ToConfigRelativePath(characterFile));
            }

            if (handoffFile.Length > 0)
            {
                doc.SetValue(section, "handoff_file", ToConfigRelativePath(handoffFile));
            }

            doc.SetValue(section, "memory_schema", schema);
            if (whisperPrompt.Length > 0)
            {
                doc.SetValue(section, "whisper_prompt", whisperPrompt);
            }

            if (systemPrompt.Length > 0)
            {
                doc.SetValue(section, "system_prompt", systemPrompt);
            }

            if (packId.Length > 0)
            {
                doc.SetValue(section, "pack_id", packId);
            }

            _fileStore.WriteText(_configPath, doc.ToToml());

            profile.Key = key;
            profile.DisplayName = displayName;
            profile.MemorySchema = schema;
            profile.SystemPrompt = systemPrompt;
            profile.WhisperPrompt = whisperPrompt;
            profile.PackId = packId;
            Config.Profiles[key] = profile;
        }

        return Task.CompletedTask;
    }

    public Task UpdateProfileDisplayNameAsync(
        string key,
        string displayName,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (string.IsNullOrEmpty(key) || !Config.Profiles.TryGetValue(key, out GameProfile? profile))
            {
                throw new ProfileValidationException($"Unknown profile: '{key}'");
            }

            string trimmed = ProfileRules.ValidateDisplayName(displayName);
            TomlConfigDocument doc = LoadProfileDocument();
            doc.SetValue($"profiles.{key}", "display_name", trimmed);
            _fileStore.WriteText(_configPath, doc.ToToml());
            profile.DisplayName = trimmed;
        }

        return Task.CompletedTask;
    }

    public Task RemoveProfileAsync(string key, string nextActiveKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (string.IsNullOrEmpty(key) || !Config.Profiles.ContainsKey(key))
            {
                throw new ProfileValidationException($"Unknown profile: '{key}'");
            }

            if (Config.Profiles.Count <= 1)
            {
                throw new ProfileValidationException("At least one profile must remain.");
            }

            string next = (nextActiveKey ?? "").Trim();
            if (next.Length == 0
                || string.Equals(next, key, StringComparison.Ordinal)
                || !Config.Profiles.ContainsKey(next))
            {
                throw new ProfileValidationException("Next active profile must be an existing profile.");
            }

            TomlConfigDocument doc = LoadProfileDocument();
            doc.RemoveTable($"profiles.{key}");
            doc.SetValue("profiles", "active", next);
            _fileStore.WriteText(_configPath, doc.ToToml());
            Config.Profiles.Remove(key);
            Config.ActiveProfileKey = next;
        }

        return Task.CompletedTask;
    }

    private TomlConfigDocument LoadProfileDocument()
    {
        return File.Exists(_configPath)
            ? TomlConfigCodec.Parse(File.ReadAllText(_configPath))
            : TomlConfigCodec.CreateEmpty();
    }

    private string ToConfigRelativePath(string path)
    {
        string baseDirectory = Path.GetDirectoryName(_configPath) ?? Path.GetFullPath(".");
        string fullPath = Path.IsPathFullyQualified(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(baseDirectory, path));
        return Path.GetRelativePath(baseDirectory, fullPath).Replace('\\', '/');
    }

    private ConfigPatchResult PatchCore(ConfigPatch patch)
    {
        List<PatchSection> validated = ValidatePatch(patch);
        SuppressUnchangedSpeechDevices(validated);
        if (validated.Count == 0)
        {
            return new ConfigPatchResult
            {
                Config = GetView(),
                RestartRequired = [],
            };
        }

        PatchSection? hotkeysSection = FindSection(validated, "hotkeys");
        if (hotkeysSection is not null)
        {
            HotkeysConfig candidateHotkeys = CloneHotkeys(Config.Hotkeys);
            foreach (KeyValuePair<string, object?> pair in hotkeysSection.Values)
            {
                ApplyHotkey(candidateHotkeys, pair.Key, pair.Value);
            }

            try
            {
                HotkeyValidation.ValidateHotkeyConfig(candidateHotkeys);
            }
            catch (ArgumentException ex)
            {
                throw new ConfigValidationException(ex.Message, ex);
            }
        }

        PatchSection? controllerSection = FindSection(validated, "controller_hotkeys");
        if (controllerSection is not null)
        {
            ControllerHotkeysConfig candidateController = Config.ControllerHotkeys.Clone();
            foreach (KeyValuePair<string, object?> pair in controllerSection.Values)
            {
                ApplyControllerHotkey(candidateController, pair.Key, pair.Value);
            }

            ConfigValidator.NormalizeControllerHotkeysConfig(candidateController);
            IReadOnlyList<string> errors = ControllerHotkeyValidation.Validate(candidateController);
            if (errors.Count > 0)
            {
                throw new ConfigValidationException(string.Join("; ", errors));
            }

            for (int i = 0; i < controllerSection.Values.Count; i++)
            {
                string key = controllerSection.Values[i].Key;
                controllerSection.Values[i] = new KeyValuePair<string, object?>(
                    key,
                    GetControllerHotkeyValue(candidateController, key));
            }
        }

        TomlConfigDocument doc = File.Exists(_configPath)
            ? TomlConfigCodec.Parse(File.ReadAllText(_configPath))
            : TomlConfigCodec.CreateEmpty();

        IReadOnlyList<string> explicitLlmKeys = doc.Keys("llm");
        var llmDerived = new List<KeyValuePair<string, object?>>();

        PatchSection? llmSection = FindSection(validated, "llm");
        if (llmSection is not null)
        {
            LlmConfig candidateLlm = CloneLlm(Config.Llm);
            foreach (KeyValuePair<string, object?> pair in llmSection.Values)
            {
                ApplyLlm(candidateLlm, pair.Key, pair.Value);
            }

            if (llmSection.ContainsKey("max_turns")
                && !llmSection.ContainsKey("compact_at_turns")
                && !explicitLlmKeys.Contains("compact_at_turns")
                && candidateLlm.MaxTurns > 2
                && candidateLlm.CompactAtTurns >= candidateLlm.MaxTurns)
            {
                int scaled = Math.Max(2, candidateLlm.MaxTurns - 2);
                llmDerived.Add(new KeyValuePair<string, object?>("compact_at_turns", scaled));
                candidateLlm.CompactAtTurns = scaled;
            }

            if (llmSection.ContainsKey("idle_reset_seconds")
                && !llmSection.ContainsKey("compact_idle_seconds")
                && !explicitLlmKeys.Contains("compact_idle_seconds")
                && candidateLlm.IdleResetSeconds > 0
                && candidateLlm.CompactIdleSeconds > 0
                && candidateLlm.CompactIdleSeconds >= candidateLlm.IdleResetSeconds)
            {
                int scaled = candidateLlm.IdleResetSeconds / 2;
                llmDerived.Add(new KeyValuePair<string, object?>("compact_idle_seconds", scaled));
                candidateLlm.CompactIdleSeconds = scaled;
            }

            ConfigValidator.ValidateLlmConfig(candidateLlm);
        }

        foreach (PatchSection section in validated)
        {
            foreach (KeyValuePair<string, object?> pair in section.Values)
            {
                doc.SetValue(section.Section, pair.Key, pair.Value);
            }
        }

        foreach (KeyValuePair<string, object?> derived in llmDerived)
        {
            doc.SetValue("llm", derived.Key, derived.Value);
        }

        string newText = doc.ToToml();
        _fileStore.WriteText(_configPath, newText);

        foreach (PatchSection section in validated)
        {
            foreach (KeyValuePair<string, object?> pair in section.Values)
            {
                ApplyToConfig(Config, section.Section, pair.Key, pair.Value);
            }
        }

        foreach (KeyValuePair<string, object?> derived in llmDerived)
        {
            ApplyToConfig(Config, "llm", derived.Key, derived.Value);
        }

        string effectiveTtsEngine = TtsEngineCatalog.NormalizeKey(Config.Tts.Engine);
        PatchSection? validatedTtsSection = FindSection(validated, "tts");
        if (validatedTtsSection is not null)
        {
            foreach (KeyValuePair<string, object?> pair in validatedTtsSection.Values)
            {
                if (string.Equals(pair.Key, "engine", StringComparison.Ordinal))
                {
                    effectiveTtsEngine = (string)pair.Value!;
                }
            }
        }

        return new ConfigPatchResult
        {
            Config = GetView(),
            RestartRequired = ComputeRestartRequired(validated, effectiveTtsEngine),
        };
    }

    private static List<PatchSection> ValidatePatch(ConfigPatch patch)
    {
        var sections = new List<PatchSection>();

        if (patch.Hotkeys is not null)
        {
            var section = new PatchSection("hotkeys");
            HotkeysConfigPatch p = patch.Hotkeys;
            AddIfNotNull(section, "ptt_vision", p.PttVision, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddIfNotNull(section, "ptt_clipboard", p.PttClipboard, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddIfNotNull(section, "ptt_voice_only", p.PttVoiceOnly, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddIfNotNull(section, "conversation", p.Conversation, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddIfNotNull(section, "stop_speaking", p.StopSpeaking, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddIfNotNull(section, "snap_vision", p.SnapVision, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddIfNotNull(section, "snap_clipboard", p.SnapClipboard, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddIfNotNull(section, "switch_profile", p.SwitchProfile, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddIfNotNull(section, "reset_memory", p.ResetMemory, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddIfNotNull(section, "save_gear", p.SaveGear, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddIfNotNull(section, "compact_session", p.CompactSession, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddIfNotNull(section, "toggle_mic_mute", p.ToggleMicMute, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddIfNotNull(section, "toggle_hot_mic", p.ToggleHotMic, static (key, value) => ValidateHotkeyPatchValue(key, value));
            AddSectionIfNotEmpty(sections, section);
        }

        if (patch.ControllerHotkeys is not null)
        {
            var section = new PatchSection("controller_hotkeys");
            ControllerHotkeysConfigPatch p = patch.ControllerHotkeys;
            AddIfNotNull(section, "enabled", p.Enabled, static (key, value) => ConfigValidator.RequirePatchBool("controller_hotkeys", key, value));
            AddIfNotNull(section, "device_mode", p.DeviceMode, static (key, value) => ConfigValidator.RequirePatchString("controller_hotkeys", key, value));
            AddIfNotNull(section, "device_slot", p.DeviceSlot, static (key, value) => ConfigValidator.RequirePatchInt("controller_hotkeys", key, value));
            AddIfNotNull(section, "glyph_style", p.GlyphStyle, static (key, value) => ConfigValidator.RequirePatchString("controller_hotkeys", key, value));
            AddIfNotNull(section, "activation_mode", p.ActivationMode, static (key, value) => ConfigValidator.RequirePatchString("controller_hotkeys", key, value));
            AddIfNotNull(section, "hold_threshold_ms", p.HoldThresholdMs, static (key, value) => ConfigValidator.RequirePatchInt("controller_hotkeys", key, value));
            AddIfNotNull(section, "voice_trigger_mode", p.VoiceTriggerMode, static (key, value) => ConfigValidator.RequirePatchString("controller_hotkeys", key, value));
            AddIfNotNull(section, "poll_hz", p.PollHz, static (key, value) => ConfigValidator.RequirePatchInt("controller_hotkeys", key, value));
            AddIfNotNull(section, "conversation", p.Conversation, static (key, value) => ConfigValidator.RequirePatchString("controller_hotkeys", key, value));
            AddIfNotNull(section, "ptt_vision", p.PttVision, static (key, value) => ConfigValidator.RequirePatchString("controller_hotkeys", key, value));
            AddIfNotNull(section, "ptt_clipboard", p.PttClipboard, static (key, value) => ConfigValidator.RequirePatchString("controller_hotkeys", key, value));
            AddIfNotNull(section, "ptt_voice_only", p.PttVoiceOnly, static (key, value) => ConfigValidator.RequirePatchString("controller_hotkeys", key, value));
            AddIfNotNull(section, "stop_speaking", p.StopSpeaking, static (key, value) => ConfigValidator.RequirePatchString("controller_hotkeys", key, value));
            AddIfNotNull(section, "toggle_mute", p.ToggleMute, static (key, value) => ConfigValidator.RequirePatchString("controller_hotkeys", key, value));
            AddIfNotNull(section, "snap_vision", p.SnapVision, static (key, value) => ConfigValidator.RequirePatchString("controller_hotkeys", key, value));
            AddSectionIfNotEmpty(sections, section);
        }

        if (patch.Audio is not null)
        {
            var section = new PatchSection("audio");
            AudioConfigPatch p = patch.Audio;
            AddIfNotNull(section, "input_device", p.InputDevice, static (key, value) => ConfigValidator.RequirePatchString("audio", key, value));
            AddIfNotNull(section, "output_device", p.OutputDevice, static (key, value) => ConfigValidator.RequirePatchString("audio", key, value));
            AddIfNotNull(section, "chimes_enabled", p.ChimesEnabled, static (key, value) => ConfigValidator.RequirePatchBool("audio", key, value));
            AddIfNotNull(section, "tts_muted", p.TtsMuted, static (key, value) => ConfigValidator.RequirePatchBool("audio", key, value));
            AddIfNotNull(section, "chimes_volume", p.ChimesVolume, static (key, value) =>
            {
                double number = ConfigValidator.RequirePatchFloat("audio", key, value);
                if (!(number >= 0.0 && number <= 1.0))
                {
                    throw new ConfigValidationException(
                        $"audio.chimes_volume must be between 0.0 and 1.0, got {ConfigValidator.FormatDoubleForMessage(number)}");
                }

                return number;
            });
            AddIfNotNull(section, "min_hold_ms", p.MinHoldMs, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("audio", key, value);
                if (number < 50)
                {
                    throw new ConfigValidationException($"audio.min_hold_ms must be >= 50, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "max_record_s", p.MaxRecordS, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("audio", key, value);
                if (number < 1)
                {
                    throw new ConfigValidationException($"audio.max_record_s must be >= 1, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "recording_mode", p.RecordingMode, static (key, value) =>
            {
                string raw = ConfigValidator.RequirePatchString("audio", key, value);
                string normalized = raw.Trim().ToLowerInvariant();
                if (normalized is not ("hold" or "tap_silence" or "open_mic"))
                {
                    throw new ConfigValidationException(
                        $"audio.recording_mode must be 'hold' or 'tap_silence', got '{raw}'");
                }

                return normalized;
            });
            AddIfNotNull(section, "silence_stop_ms", p.SilenceStopMs, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("audio", key, value);
                if (number < 300 || number > 5000)
                {
                    throw new ConfigValidationException(
                        $"audio.silence_stop_ms must be between 300 and 5000, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "silence_threshold_rms", p.SilenceThresholdRms, static (key, value) =>
            {
                double number = ConfigValidator.RequirePatchFloat("audio", key, value);
                if (number < 0.001 || number > 0.2)
                {
                    throw new ConfigValidationException(
                        $"audio.silence_threshold_rms must be between 0.001 and 0.2, got {ConfigValidator.FormatDoubleForMessage(number)}");
                }

                return number;
            });
            AddIfNotNull(section, "min_speech_ms", p.MinSpeechMs, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("audio", key, value);
                if (number < 50 || number > 3000)
                {
                    throw new ConfigValidationException(
                        $"audio.min_speech_ms must be between 50 and 3000, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "no_speech_timeout_ms", p.NoSpeechTimeoutMs, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("audio", key, value);
                if (number < 1000 || number > 30000)
                {
                    throw new ConfigValidationException(
                        $"audio.no_speech_timeout_ms must be between 1000 and 30000, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "silence_detector", p.SilenceDetector, static (key, value) =>
            {
                string raw = ConfigValidator.RequirePatchString("audio", key, value);
                string normalized = raw.Trim().ToLowerInvariant();
                if (normalized is not ("vad" or "rms"))
                {
                    throw new ConfigValidationException(
                        $"audio.silence_detector must be 'vad' or 'rms', got '{raw}'");
                }

                return normalized;
            });
            AddIfNotNull(section, "vad_threshold", p.VadThreshold, static (key, value) =>
            {
                if (value is double raw && !double.IsFinite(raw))
                {
                    throw new ConfigValidationException(
                        $"audio.vad_threshold must be between 0.1 and 0.95, got {ConfigValidator.FormatDoubleForMessage(raw)}");
                }

                double number = ConfigValidator.RequirePatchFloat("audio", key, value);
                if (number < 0.1 || number > 0.95)
                {
                    throw new ConfigValidationException(
                        $"audio.vad_threshold must be between 0.1 and 0.95, got {ConfigValidator.FormatDoubleForMessage(number)}");
                }

                return number;
            });
            AddSectionIfNotEmpty(sections, section);
        }

        if (patch.Llm is not null)
        {
            var section = new PatchSection("llm");
            LlmConfigPatch p = patch.Llm;
            AddIfNotNull(section, "provider", p.Provider, static (key, value) => ValidateProviderPatch(value));
            AddIfNotNull(section, "model", p.Model, static (key, value) => ConfigValidator.RequirePatchString("llm", key, value).Trim());
            AddIfNotNull(section, "effort", p.Effort, static (key, value) => ValidateEffortPatch(value));
            AddIfNotNull(section, "max_turns", p.MaxTurns, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("llm", key, value);
                if (number < 0)
                {
                    throw new ConfigValidationException($"llm.max_turns must be >= 0, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "idle_reset_seconds", p.IdleResetSeconds, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("llm", key, value);
                if (number < 0)
                {
                    throw new ConfigValidationException($"llm.idle_reset_seconds must be >= 0, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "auto_compact", p.AutoCompact, static (key, value) => ConfigValidator.RequirePatchBool("llm", key, value));
            AddIfNotNull(section, "compact_at_turns", p.CompactAtTurns, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("llm", key, value);
                if (number < 2)
                {
                    throw new ConfigValidationException($"llm.compact_at_turns must be >= 2, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "compact_idle_seconds", p.CompactIdleSeconds, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("llm", key, value);
                if (number < 0)
                {
                    throw new ConfigValidationException($"llm.compact_idle_seconds must be >= 0, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "compact_timeout_seconds", p.CompactTimeoutSeconds, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("llm", key, value);
                if (number < 5 || number > 120)
                {
                    throw new ConfigValidationException(
                        $"llm.compact_timeout_seconds must be between 5 and 120, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "compact_barge_wait_ms", p.CompactBargeWaitMs, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("llm", key, value);
                if (number < 0 || number > 10000)
                {
                    throw new ConfigValidationException(
                        $"llm.compact_barge_wait_ms must be between 0 and 10000, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "compact_prewarm", p.CompactPrewarm, static (key, value) => ConfigValidator.RequirePatchBool("llm", key, value));
            AddIfNotNull(section, "gemini_search_grounding", p.GeminiSearchGrounding, static (key, value) => ConfigValidator.RequirePatchBool("llm", key, value));
            AddIfNotNull(section, "api_base_url", p.ApiBaseUrl, static (key, value) =>
                ConfigValidator.ValidateApiBaseUrlValue(ConfigValidator.RequirePatchString("llm", key, value)));
            AddSectionIfNotEmpty(sections, section);
        }

        if (patch.Memory is not null)
        {
            var section = new PatchSection("memory");
            MemoryConfigPatch p = patch.Memory;
            AddIfNotNull(section, "enabled", p.Enabled, static (key, value) => ConfigValidator.RequirePatchBool("memory", key, value));
            AddIfNotNull(section, "auto_capture", p.AutoCapture, static (key, value) => ConfigValidator.RequirePatchBool("memory", key, value));
            AddIfNotNull(section, "confirm_mass_changes", p.ConfirmMassChanges, static (key, value) => ConfigValidator.RequirePatchBool("memory", key, value));
            AddIfNotNull(section, "handoff_max_age_hours", p.HandoffMaxAgeHours, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("memory", key, value);
                if (number < 1)
                {
                    throw new ConfigValidationException($"memory.handoff_max_age_hours must be >= 1, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "history_limit", p.HistoryLimit, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("memory", key, value);
                if (number < 5 || number > 500)
                {
                    throw new ConfigValidationException(
                        $"memory.history_limit must be between 5 and 500, got {number}");
                }

                return number;
            });
            AddSectionIfNotEmpty(sections, section);
        }

        if (patch.Stt is not null)
        {
            var section = new PatchSection("stt");
            SttConfigPatch p = patch.Stt;
            AddIfNotNull(section, "device", p.Device, static (key, value) => ConfigValidator.ValidateDevicePatch("stt", key, value));
            AddSectionIfNotEmpty(sections, section);
        }

        if (patch.Poe2 is not null)
        {
            var section = new PatchSection("poe2");
            Poe2ConfigPatch p = patch.Poe2;
            AddIfNotNull(section, "enabled", p.Enabled, static (key, value) => ConfigValidator.RequirePatchBool("poe2", key, value));
            AddIfNotNull(section, "client_log_path", p.ClientLogPath, static (key, value) => ConfigValidator.RequirePatchString("poe2", key, value));
            AddIfNotNull(section, "auto_stage_copied_items", p.AutoStageCopiedItems, static (key, value) => ConfigValidator.RequirePatchBool("poe2", key, value));
            AddIfNotNull(section, "pob2_build_path", p.Pob2BuildPath, static (key, value) => ConfigValidator.RequirePatchString("poe2", key, value));
            AddIfNotNull(section, "trade_league", p.TradeLeague, static (key, value) =>
                ConfigValidator.ValidatePoe2TradeLeagueValue(ConfigValidator.RequirePatchString("poe2", key, value)));
            AddIfNotNull(section, "wiki_lookup_enabled", p.WikiLookupEnabled, static (key, value) => ConfigValidator.RequirePatchBool("poe2", key, value));
            AddIfNotNull(section, "wiki_cache_icons", p.WikiCacheIcons, static (key, value) => ConfigValidator.RequirePatchBool("poe2", key, value));
            AddIfNotNull(section, "require_poe2_item_on_f10", p.RequirePoe2ItemOnF10, static (key, value) => ConfigValidator.RequirePatchBool("poe2", key, value));
            AddSectionIfNotEmpty(sections, section);
        }

        if (patch.Ui is not null)
        {
            var section = new PatchSection("ui");
            UiConfigPatch p = patch.Ui;
            AddIfNotNull(section, "theme", p.Theme, static (key, value) =>
            {
                string raw = ConfigValidator.RequirePatchString("ui", key, value);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return ThemeCatalog.DefaultTheme;
                }

                string normalized = raw.Trim().ToLowerInvariant();
                if (!ThemeCatalog.IsKnownTheme(normalized))
                {
                    throw new ConfigValidationException(
                        $"ui.theme must be '{ThemeCatalog.CarbonCobalt}' or '{ThemeCatalog.ObsidianAzure}', got '{raw.Trim()}'");
                }

                return normalized;
            });
            AddIfNotNull(section, "speak_typed_replies", p.SpeakTypedReplies, static (key, value) => ConfigValidator.RequirePatchBool("ui", key, value));
            AddIfNotNull(section, "minimize_to_tray", p.MinimizeToTray, static (key, value) => ConfigValidator.RequirePatchBool("ui", key, value));
            AddIfNotNull(section, "close_to_tray", p.CloseToTray, static (key, value) => ConfigValidator.RequirePatchBool("ui", key, value));
            AddSectionIfNotEmpty(sections, section);
        }

        if (patch.Screen is not null)
        {
            var section = new PatchSection("screen");
            ScreenConfigPatch p = patch.Screen;
            AddIfNotNull(section, "max_width", p.MaxWidth, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("screen", key, value);
                if (!ScreenResolutionCatalog.IsValidMaxWidth(number))
                {
                    throw new ConfigValidationException(
                        $"screen.max_width must be 0 (native) or between {ScreenResolutionCatalog.MinCustomMaxWidth} and {ScreenResolutionCatalog.MaxCustomMaxWidth}, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "format", p.Format, static (key, value) =>
            {
                string raw = ConfigValidator.RequirePatchString("screen", key, value);
                string normalized = raw.Trim().ToLowerInvariant();
                if (normalized is not ("jpeg" or "jpg" or "png" or "webp"))
                {
                    throw new ConfigValidationException(
                        $"screen.format must be 'jpeg', 'png', or 'webp', got '{raw}'");
                }

                return normalized == "jpg" ? "jpeg" : normalized;
            });
            AddIfNotNull(section, "quality", p.Quality, static (key, value) =>
            {
                int number = ConfigValidator.RequirePatchInt("screen", key, value);
                if (number < 10 || number > 100)
                {
                    throw new ConfigValidationException(
                        $"screen.quality must be between 10 and 100, got {number}");
                }

                return number;
            });
            AddIfNotNull(section, "capture_active_monitor", p.CaptureActiveMonitor, static (key, value) => ConfigValidator.RequirePatchBool("screen", key, value));
            AddSectionIfNotEmpty(sections, section);
        }

        if (patch.Tts is not null)
        {
            var section = new PatchSection("tts");
            TtsConfigPatch p = patch.Tts;
            AddIfNotNull(section, "engine", p.Engine, static (key, value) =>
                ConfigValidator.ValidateTtsEngineValue(ConfigValidator.RequirePatchString("tts", key, value)));
            AddIfNotNull(section, "voice", p.Voice, static (key, value) => ConfigValidator.RequirePatchString("tts", key, value));
            AddIfNotNull(section, "pocket_voice", p.PocketVoice, static (key, value) =>
                ConfigValidator.ValidateTtsPocketVoiceValue(ConfigValidator.RequirePatchString("tts", key, value)));
            AddIfNotNull(section, "supertonic_voice", p.SupertonicVoice, static (key, value) =>
                ConfigValidator.ValidateTtsSupertonicVoiceValue(ConfigValidator.RequirePatchString("tts", key, value)));
            AddIfNotNull(section, "supertonic_lang", p.SupertonicLanguage, static (key, value) =>
                ConfigValidator.ValidateTtsSupertonicLanguageValue(ConfigValidator.RequirePatchString("tts", key, value)));
            AddIfNotNull(section, "supertonic_steps", p.SupertonicSteps, static (key, value) =>
                ConfigValidator.ValidateTtsSupertonicStepsValue(ConfigValidator.RequirePatchInt("tts", key, value)));
            AddIfNotNull(section, "zonos_voice", p.ZonosVoice, static (key, value) =>
                ConfigValidator.ValidateTtsZonosVoiceValue(ConfigValidator.RequirePatchString("tts", key, value)));
            AddIfNotNull(section, "zonos_use_gpu", p.ZonosUseGpu, static (key, value) =>
                ConfigValidator.RequirePatchBool("tts", key, value));
            AddIfNotNull(section, "zonos_idle_unload_minutes", p.ZonosIdleUnloadMinutes, static (key, value) =>
                ConfigValidator.ValidateTtsZonosIdleUnloadMinutesValue(ConfigValidator.RequirePatchInt("tts", key, value)));
            AddIfNotNull(section, "device", p.Device, static (key, value) => ConfigValidator.ValidateDevicePatch("tts", key, value));
            AddIfNotNull(section, "speed", p.Speed, static (key, value) =>
            {
                double number = ConfigValidator.RequirePatchFloat("tts", key, value);
                if (!(number >= 0.5 && number <= 2.0))
                {
                    throw new ConfigValidationException(
                        $"tts.speed must be between 0.5 and 2.0, got {ConfigValidator.FormatDoubleForMessage(number)}");
                }

                return number;
            });
            AddIfNotNull(section, "volume", p.Volume, static (key, value) =>
            {
                double number = ConfigValidator.RequirePatchFloat("tts", key, value);
                if (number < 0.0 || number > 2.0)
                {
                    throw new ConfigValidationException(
                        $"tts.volume must be between 0.0 and 2.0, got {ConfigValidator.FormatDoubleForMessage(number)}");
                }

                return number;
            });
            AddSectionIfNotEmpty(sections, section);
        }

        return sections;
    }

    private void SuppressUnchangedSpeechDevices(List<PatchSection> sections)
    {
        for (int i = sections.Count - 1; i >= 0; i--)
        {
            PatchSection section = sections[i];
            if (string.Equals(section.Section, "stt", StringComparison.Ordinal))
            {
                section.Values.RemoveAll(pair =>
                    string.Equals(pair.Key, "device", StringComparison.Ordinal)
                    && string.Equals((string)pair.Value!, Config.Stt.Device, StringComparison.OrdinalIgnoreCase));
            }
            else if (string.Equals(section.Section, "tts", StringComparison.Ordinal))
            {
                section.Values.RemoveAll(pair =>
                    string.Equals(pair.Key, "device", StringComparison.Ordinal)
                    && string.Equals((string)pair.Value!, Config.Tts.Device, StringComparison.OrdinalIgnoreCase));
            }

            if (section.Values.Count == 0)
            {
                sections.RemoveAt(i);
            }
        }
    }

    private static void AddIfNotNull(
        PatchSection section,
        string key,
        object? value,
        Func<string, object?, object?> validate)
    {
        if (value is null)
        {
            return;
        }

        section.Values.Add(new KeyValuePair<string, object?>(key, validate(key, value)));
    }

    private static void AddSectionIfNotEmpty(List<PatchSection> sections, PatchSection section)
    {
        if (section.Values.Count > 0)
        {
            sections.Add(section);
        }
    }

    private static string ValidateProviderPatch(object? value)
    {
        string raw = ConfigValidator.RequirePatchString("llm", "provider", value).Trim();
        if (raw.Length == 0)
        {
            return LlmProviderCatalog.DefaultProviderKey;
        }

        string normalized = LlmProviderCatalog.NormalizeKey(raw);
        if (!LlmProviderCatalog.IsKnown(normalized))
        {
            throw new ConfigValidationException(
                $"llm.provider must be one of {LlmProviderCatalog.ProviderListText}, got '{raw}'");
        }

        return normalized;
    }

    private static string ValidateEffortPatch(object? value)
    {
        string raw = ConfigValidator.RequirePatchString("llm", "effort", value).Trim();
        string normalized = raw.ToLowerInvariant();
        if (normalized.Length > 0
            && normalized is not ("none" or "low" or "medium" or "high" or "xhigh" or "max"))
        {
            throw new ConfigValidationException(
                $"llm.effort must be empty or one of none, low, medium, high, xhigh, max, got '{raw}'");
        }

        return normalized;
    }

    private static string ValidateHotkeyPatchValue(string key, object? value)
    {
        string text = ConfigValidator.RequirePatchString("hotkeys", key, value).Trim();
        if (text.Length > 0)
        {
            try
            {
                HotkeyBindingParser.Parse(text);
            }
            catch (ArgumentException ex)
            {
                throw new ConfigValidationException($"hotkeys.{key}: {ex.Message}", ex);
            }
        }

        return text;
    }

    private static PatchSection? FindSection(List<PatchSection> sections, string name)
    {
        foreach (PatchSection section in sections)
        {
            if (string.Equals(section.Section, name, StringComparison.Ordinal))
            {
                return section;
            }
        }

        return null;
    }

    private static IReadOnlyList<string> ComputeRestartRequired(
        List<PatchSection> sections,
        string effectiveTtsEngine)
    {
        bool ignoreKokoroTtsDevice = TtsEngineCatalog.IsCpuOnly(effectiveTtsEngine)
            || TtsEngineCatalog.IsZonos(effectiveTtsEngine);
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        foreach (PatchSection section in sections)
        {
            foreach (KeyValuePair<string, object?> pair in section.Values)
            {
                replaced.Add($"{section.Section}.{pair.Key}");
            }
        }

        var restart = new List<string>();
        var canonical = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in RestartCanonicalOrder)
        {
            canonical.Add(key);
            bool skipInactiveTtsDevice = ignoreKokoroTtsDevice
                && string.Equals(key, "tts.device", StringComparison.Ordinal);
            if (replaced.Contains(key) && !HotReloadableKeys.Contains(key) && !skipInactiveTtsDevice)
            {
                restart.Add(key);
            }
        }

        var extras = new List<string>();
        foreach (string key in replaced)
        {
            if (!HotReloadableKeys.Contains(key) && !canonical.Contains(key))
            {
                extras.Add(key);
            }
        }

        extras.Sort(StringComparer.Ordinal);
        restart.AddRange(extras);
        return restart;
    }

    private static HotkeysConfig CloneHotkeys(HotkeysConfig hk)
    {
        return new HotkeysConfig
        {
            PttVision = hk.PttVision,
            PttClipboard = hk.PttClipboard,
            PttVoiceOnly = hk.PttVoiceOnly,
            Conversation = hk.Conversation,
            StopSpeaking = hk.StopSpeaking,
            SnapVision = hk.SnapVision,
            SnapClipboard = hk.SnapClipboard,
            SwitchProfile = hk.SwitchProfile,
            ResetMemory = hk.ResetMemory,
            SaveGear = hk.SaveGear,
            CompactSession = hk.CompactSession,
            ToggleMicMute = hk.ToggleMicMute,
            ToggleHotMic = hk.ToggleHotMic,
            PollHz = hk.PollHz,
        };
    }

    private static LlmConfig CloneLlm(LlmConfig llm)
    {
        return new LlmConfig
        {
            Backend = llm.Backend,
            Provider = llm.Provider,
            AgyBinary = llm.AgyBinary,
            Model = llm.Model,
            Effort = llm.Effort,
            MaxTurns = llm.MaxTurns,
            IdleResetSeconds = llm.IdleResetSeconds,
            TurnTimeoutSeconds = llm.TurnTimeoutSeconds,
            AutoCompact = llm.AutoCompact,
            CompactAtTurns = llm.CompactAtTurns,
            CompactIdleSeconds = llm.CompactIdleSeconds,
            CompactTimeoutSeconds = llm.CompactTimeoutSeconds,
            CompactBargeWaitMs = llm.CompactBargeWaitMs,
            CompactPrewarm = llm.CompactPrewarm,
            GeminiSearchGrounding = llm.GeminiSearchGrounding,
            ApiBaseUrl = llm.ApiBaseUrl,
        };
    }

    private static void ApplyHotkey(HotkeysConfig hk, string key, object? value)
    {
        string text = (string)value!;
        switch (key)
        {
            case "ptt_vision":
                hk.PttVision = text;
                break;
            case "ptt_clipboard":
                hk.PttClipboard = text;
                break;
            case "ptt_voice_only":
                hk.PttVoiceOnly = text;
                break;
            case "conversation":
                hk.Conversation = text;
                break;
            case "stop_speaking":
                hk.StopSpeaking = text;
                break;
            case "snap_vision":
                hk.SnapVision = text;
                break;
            case "snap_clipboard":
                hk.SnapClipboard = text;
                break;
            case "switch_profile":
                hk.SwitchProfile = text;
                break;
            case "reset_memory":
                hk.ResetMemory = text;
                break;
            case "save_gear":
                hk.SaveGear = text;
                break;
            case "compact_session":
                hk.CompactSession = text;
                break;
            case "toggle_mic_mute":
                hk.ToggleMicMute = text;
                break;
            case "toggle_hot_mic":
                hk.ToggleHotMic = text;
                break;
            default:
                throw new ConfigValidationException($"Unsupported config key: hotkeys.{key}");
        }
    }

    private static void ApplyControllerHotkey(ControllerHotkeysConfig controller, string key, object? value)
    {
        switch (key)
        {
            case "enabled":
                controller.Enabled = (bool)value!;
                break;
            case "device_mode":
                controller.DeviceMode = (string)value!;
                break;
            case "device_slot":
                controller.DeviceSlot = (int)value!;
                break;
            case "glyph_style":
                controller.GlyphStyle = (string)value!;
                break;
            case "activation_mode":
                controller.ActivationMode = (string)value!;
                break;
            case "hold_threshold_ms":
                controller.HoldThresholdMs = (int)value!;
                break;
            case "voice_trigger_mode":
                controller.VoiceTriggerMode = (string)value!;
                break;
            case "poll_hz":
                controller.PollHz = (int)value!;
                break;
            case "conversation":
                controller.Conversation = (string)value!;
                break;
            case "ptt_vision":
                controller.PttVision = (string)value!;
                break;
            case "ptt_clipboard":
                controller.PttClipboard = (string)value!;
                break;
            case "ptt_voice_only":
                controller.PttVoiceOnly = (string)value!;
                break;
            case "stop_speaking":
                controller.StopSpeaking = (string)value!;
                break;
            case "toggle_mute":
                controller.ToggleMute = (string)value!;
                break;
            case "snap_vision":
                controller.SnapVision = (string)value!;
                break;
            default:
                throw new ConfigValidationException($"Unsupported config key: controller_hotkeys.{key}");
        }
    }

    private static object GetControllerHotkeyValue(ControllerHotkeysConfig controller, string key)
    {
        return key switch
        {
            "enabled" => controller.Enabled,
            "device_mode" => controller.DeviceMode,
            "device_slot" => controller.DeviceSlot,
            "glyph_style" => controller.GlyphStyle,
            "activation_mode" => controller.ActivationMode,
            "hold_threshold_ms" => controller.HoldThresholdMs,
            "voice_trigger_mode" => controller.VoiceTriggerMode,
            "poll_hz" => controller.PollHz,
            "conversation" => controller.Conversation,
            "ptt_vision" => controller.PttVision,
            "ptt_clipboard" => controller.PttClipboard,
            "ptt_voice_only" => controller.PttVoiceOnly,
            "stop_speaking" => controller.StopSpeaking,
            "toggle_mute" => controller.ToggleMute,
            "snap_vision" => controller.SnapVision,
            _ => throw new ConfigValidationException($"Unsupported config key: controller_hotkeys.{key}"),
        };
    }

    private static void ApplyLlm(LlmConfig llm, string key, object? value)
    {
        switch (key)
        {
            case "provider":
                llm.Provider = (string)value!;
                break;
            case "model":
                llm.Model = (string)value!;
                break;
            case "effort":
                llm.Effort = (string)value!;
                break;
            case "max_turns":
                llm.MaxTurns = (int)value!;
                break;
            case "idle_reset_seconds":
                llm.IdleResetSeconds = (int)value!;
                break;
            case "auto_compact":
                llm.AutoCompact = (bool)value!;
                break;
            case "compact_at_turns":
                llm.CompactAtTurns = (int)value!;
                break;
            case "compact_idle_seconds":
                llm.CompactIdleSeconds = (int)value!;
                break;
            case "compact_timeout_seconds":
                llm.CompactTimeoutSeconds = (int)value!;
                break;
            case "compact_barge_wait_ms":
                llm.CompactBargeWaitMs = (int)value!;
                break;
            case "compact_prewarm":
                llm.CompactPrewarm = (bool)value!;
                break;
            case "gemini_search_grounding":
                llm.GeminiSearchGrounding = (bool)value!;
                break;
            case "api_base_url":
                llm.ApiBaseUrl = (string)value!;
                break;
            default:
                throw new ConfigValidationException($"Unsupported config key: llm.{key}");
        }
    }

    private static void ApplyToConfig(AppConfig cfg, string section, string key, object? value)
    {
        switch (section)
        {
            case "hotkeys":
                ApplyHotkey(cfg.Hotkeys, key, value);
                break;
            case "controller_hotkeys":
                ApplyControllerHotkey(cfg.ControllerHotkeys, key, value);
                break;
            case "audio":
                switch (key)
                {
                    case "input_device":
                        cfg.Audio.InputDevice = (string)value!;
                        break;
                    case "output_device":
                        cfg.Audio.OutputDevice = (string)value!;
                        break;
                    case "chimes_enabled":
                        cfg.Audio.ChimesEnabled = (bool)value!;
                        break;
                    case "chimes_volume":
                        cfg.Audio.ChimesVolume = (double)value!;
                        break;
                    case "tts_muted":
                        cfg.Audio.TtsMuted = (bool)value!;
                        break;
                    case "min_hold_ms":
                        cfg.Audio.MinHoldMs = (int)value!;
                        break;
                    case "max_record_s":
                        cfg.Audio.MaxRecordS = (int)value!;
                        break;
                    case "recording_mode":
                        cfg.Audio.RecordingMode = (string)value!;
                        break;
                    case "silence_stop_ms":
                        cfg.Audio.SilenceStopMs = (int)value!;
                        break;
                    case "silence_threshold_rms":
                        cfg.Audio.SilenceThresholdRms = (double)value!;
                        break;
                    case "min_speech_ms":
                        cfg.Audio.MinSpeechMs = (int)value!;
                        break;
                    case "no_speech_timeout_ms":
                        cfg.Audio.NoSpeechTimeoutMs = (int)value!;
                        break;
                    case "silence_detector":
                        cfg.Audio.SilenceDetector = (string)value!;
                        break;
                    case "vad_threshold":
                        cfg.Audio.VadThreshold = (double)value!;
                        break;
                    default:
                        throw new ConfigValidationException($"Unsupported config key: audio.{key}");
                }

                break;
            case "ui":
                switch (key)
                {
                    case "theme":
                        cfg.Ui.Theme = (string)value!;
                        break;
                    case "speak_typed_replies":
                        cfg.Ui.SpeakTypedReplies = (bool)value!;
                        break;
                    case "minimize_to_tray":
                        cfg.Ui.MinimizeToTray = (bool)value!;
                        break;
                    case "close_to_tray":
                        cfg.Ui.CloseToTray = (bool)value!;
                        break;
                    default:
                        throw new ConfigValidationException($"Unsupported config key: ui.{key}");
                }

                break;
            case "llm":
                ApplyLlm(cfg.Llm, key, value);
                break;
            case "memory":
                switch (key)
                {
                    case "enabled":
                        cfg.Memory.Enabled = (bool)value!;
                        break;
                    case "auto_capture":
                        cfg.Memory.AutoCapture = (bool)value!;
                        break;
                    case "confirm_mass_changes":
                        cfg.Memory.ConfirmMassChanges = (bool)value!;
                        break;
                    case "handoff_max_age_hours":
                        cfg.Memory.HandoffMaxAgeHours = (int)value!;
                        break;
                    case "history_limit":
                        cfg.Memory.HistoryLimit = (int)value!;
                        break;
                    default:
                        throw new ConfigValidationException($"Unsupported config key: memory.{key}");
                }

                break;
            case "poe2":
                switch (key)
                {
                    case "enabled":
                        cfg.Poe2.Enabled = (bool)value!;
                        break;
                    case "client_log_path":
                        cfg.Poe2.ClientLogPath = (string)value!;
                        break;
                    case "auto_stage_copied_items":
                        cfg.Poe2.AutoStageCopiedItems = (bool)value!;
                        break;
                    case "pob2_build_path":
                        cfg.Poe2.Pob2BuildPath = (string)value!;
                        break;
                    case "trade_league":
                        cfg.Poe2.TradeLeague = (string)value!;
                        break;
                    case "wiki_lookup_enabled":
                        cfg.Poe2.WikiLookupEnabled = (bool)value!;
                        break;
                    case "wiki_cache_icons":
                        cfg.Poe2.WikiCacheIcons = (bool)value!;
                        break;
                    case "require_poe2_item_on_f10":
                        cfg.Poe2.RequirePoe2ItemOnF10 = (bool)value!;
                        break;
                    default:
                        throw new ConfigValidationException($"Unsupported config key: poe2.{key}");
                }

                break;
            case "stt":
                switch (key)
                {
                    case "device":
                        cfg.Stt.Device = (string)value!;
                        break;
                    default:
                        throw new ConfigValidationException($"Unsupported config key: stt.{key}");
                }

                break;
            case "screen":
                switch (key)
                {
                    case "max_width":
                        cfg.Screen.MaxWidth = (int)value!;
                        break;
                    case "format":
                        cfg.Screen.Format = (string)value!;
                        break;
                    case "quality":
                        cfg.Screen.Quality = (int)value!;
                        break;
                    case "capture_active_monitor":
                        cfg.Screen.CaptureActiveMonitor = (bool)value!;
                        break;
                    default:
                        throw new ConfigValidationException($"Unsupported config key: screen.{key}");
                }

                break;
            case "tts":
                switch (key)
                {
                    case "engine":
                        cfg.Tts.Engine = (string)value!;
                        break;
                    case "voice":
                        cfg.Tts.Voice = (string)value!;
                        break;
                    case "pocket_voice":
                        cfg.Tts.PocketVoice = (string)value!;
                        break;
                    case "supertonic_voice":
                        cfg.Tts.SupertonicVoice = (string)value!;
                        break;
                    case "supertonic_lang":
                        cfg.Tts.SupertonicLanguage = (string)value!;
                        break;
                    case "supertonic_steps":
                        cfg.Tts.SupertonicSteps = (int)value!;
                        break;
                    case "zonos_voice":
                        cfg.Tts.ZonosVoice = (string)value!;
                        break;
                    case "zonos_use_gpu":
                        cfg.Tts.ZonosUseGpu = (bool)value!;
                        break;
                    case "zonos_idle_unload_minutes":
                        cfg.Tts.ZonosIdleUnloadMinutes = (int)value!;
                        break;
                    case "device":
                        cfg.Tts.Device = (string)value!;
                        break;
                    case "speed":
                        cfg.Tts.Speed = (double)value!;
                        break;
                    case "volume":
                        cfg.Tts.Volume = (double)value!;
                        break;
                    default:
                        throw new ConfigValidationException($"Unsupported config key: tts.{key}");
                }

                break;
            default:
                throw new ConfigValidationException($"Unsupported config section: {section}");
        }
    }

    private sealed class PatchSection
    {
        public PatchSection(string section)
        {
            Section = section;
        }

        public string Section { get; }

        public List<KeyValuePair<string, object?>> Values { get; } = [];

        public bool ContainsKey(string key)
        {
            foreach (KeyValuePair<string, object?> pair in Values)
            {
                if (string.Equals(pair.Key, key, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
