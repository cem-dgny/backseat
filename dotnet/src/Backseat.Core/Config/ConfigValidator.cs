using System.Collections.Generic;
using System.Globalization;
using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;
using Backseat.Core.Llm;
using Backseat.Core.Poe2.Trade;
using Tomlyn;

namespace Backseat.Core.Config;

/// <summary>
/// Exact parity validation and type coercion for configuration loading and patches.
/// </summary>
public static class ConfigValidator
{
    private const int MaxCompactIdleSeconds = 86400;

    public static void ValidateConfig(AppConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);

        if (cfg.Hotkeys.PollHz < 10 || cfg.Hotkeys.PollHz > 250)
        {
            throw Error($"hotkeys.poll_hz must be between 10 and 250, got {cfg.Hotkeys.PollHz}");
        }

        if (cfg.Audio.PrerollMs < 0 || cfg.Audio.PrerollMs > 2000)
        {
            throw Error($"audio.preroll_ms out of range: {cfg.Audio.PrerollMs}");
        }

        if (cfg.Audio.MinHoldMs < 50)
        {
            throw Error($"audio.min_hold_ms must be >= 50, got {cfg.Audio.MinHoldMs}");
        }

        if (cfg.Audio.MaxRecordS < 1)
        {
            throw Error($"audio.max_record_s must be >= 1, got {cfg.Audio.MaxRecordS}");
        }

        string recordingMode = (cfg.Audio.RecordingMode ?? string.Empty).Trim().ToLowerInvariant();
        if (recordingMode is not ("hold" or "tap_silence" or "open_mic"))
        {
            throw Error($"audio.recording_mode must be 'hold' or 'tap_silence', got '{cfg.Audio.RecordingMode}'");
        }

        cfg.Audio.RecordingMode = recordingMode;

        if (cfg.Audio.SilenceStopMs < 300 || cfg.Audio.SilenceStopMs > 5000)
        {
            throw Error($"audio.silence_stop_ms must be between 300 and 5000, got {cfg.Audio.SilenceStopMs}");
        }

        if (!double.IsFinite(cfg.Audio.SilenceThresholdRms)
            || cfg.Audio.SilenceThresholdRms < 0.001
            || cfg.Audio.SilenceThresholdRms > 0.2)
        {
            throw Error(
                $"audio.silence_threshold_rms must be between 0.001 and 0.2, got {FormatDoubleForMessage(cfg.Audio.SilenceThresholdRms)}");
        }

        if (cfg.Audio.MinSpeechMs < 50 || cfg.Audio.MinSpeechMs > 3000)
        {
            throw Error($"audio.min_speech_ms must be between 50 and 3000, got {cfg.Audio.MinSpeechMs}");
        }

        if (cfg.Audio.NoSpeechTimeoutMs < 1000 || cfg.Audio.NoSpeechTimeoutMs > 30000)
        {
            throw Error($"audio.no_speech_timeout_ms must be between 1000 and 30000, got {cfg.Audio.NoSpeechTimeoutMs}");
        }

        string silenceDetector = (cfg.Audio.SilenceDetector ?? string.Empty).Trim().ToLowerInvariant();
        if (silenceDetector is not ("vad" or "rms"))
        {
            throw Error($"audio.silence_detector must be 'vad' or 'rms', got '{cfg.Audio.SilenceDetector}'");
        }

        cfg.Audio.SilenceDetector = silenceDetector;

        if (!double.IsFinite(cfg.Audio.VadThreshold)
            || cfg.Audio.VadThreshold < 0.1
            || cfg.Audio.VadThreshold > 0.95)
        {
            throw Error(
                $"audio.vad_threshold must be between 0.1 and 0.95, got {FormatDoubleForMessage(cfg.Audio.VadThreshold)}");
        }

        string format = cfg.Screen.Format.ToLowerInvariant();
        if (format is not ("jpeg" or "jpg" or "webp" or "png"))
        {
            throw Error($"Unsupported screen.format: {cfg.Screen.Format}");
        }

        cfg.Screen.Format = format == "jpg" ? "jpeg" : format;

        if (!ScreenResolutionCatalog.IsValidMaxWidth(cfg.Screen.MaxWidth))
        {
            throw Error(
                $"screen.max_width must be 0 (native) or between {ScreenResolutionCatalog.MinCustomMaxWidth} and {ScreenResolutionCatalog.MaxCustomMaxWidth}, got {cfg.Screen.MaxWidth}");
        }

        if (cfg.Screen.Quality < 10 || cfg.Screen.Quality > 100)
        {
            throw Error($"screen.quality must be 10..100, got {cfg.Screen.Quality}");
        }

        if (cfg.Stt.Device is not ("cuda" or "cpu"))
        {
            throw Error($"stt.device must be 'cuda' or 'cpu', got {cfg.Stt.Device}");
        }

        if (cfg.Tts.Device is not ("cuda" or "cpu"))
        {
            throw Error($"tts.device must be 'cuda' or 'cpu', got {cfg.Tts.Device}");
        }

        cfg.Tts.Engine = ValidateTtsEngineValue(cfg.Tts.Engine);
        cfg.Tts.PocketVoice = ValidateTtsPocketVoiceValue(cfg.Tts.PocketVoice);
        cfg.Tts.SupertonicVoice = ValidateTtsSupertonicVoiceValue(cfg.Tts.SupertonicVoice);
        cfg.Tts.SupertonicLanguage = ValidateTtsSupertonicLanguageValue(cfg.Tts.SupertonicLanguage);
        cfg.Tts.SupertonicSteps = ValidateTtsSupertonicStepsValue(cfg.Tts.SupertonicSteps);
        cfg.Tts.ZonosVoice = ValidateTtsZonosVoiceValue(cfg.Tts.ZonosVoice);
        cfg.Tts.ZonosIdleUnloadMinutes = ValidateTtsZonosIdleUnloadMinutesValue(cfg.Tts.ZonosIdleUnloadMinutes);

        if (!(cfg.Tts.Speed >= 0.5 && cfg.Tts.Speed <= 2.0))
        {
            throw Error($"tts.speed must be between 0.5 and 2.0, got {FormatDoubleForMessage(cfg.Tts.Speed)}");
        }

        if (!double.IsFinite(cfg.Tts.Volume) || cfg.Tts.Volume < 0.0 || cfg.Tts.Volume > 2.0)
        {
            throw Error($"tts.volume must be between 0.0 and 2.0, got {FormatDoubleForMessage(cfg.Tts.Volume)}");
        }

        if (cfg.Stt.BeamSize < 1)
        {
            throw Error($"stt.beam_size must be >= 1, got {cfg.Stt.BeamSize}");
        }

        ValidateLlmConfig(cfg.Llm);

        if (cfg.Memory.HandoffMaxAgeHours < 1)
        {
            throw Error($"memory.handoff_max_age_hours must be >= 1, got {cfg.Memory.HandoffMaxAgeHours}");
        }

        if (cfg.Memory.HistoryLimit < 5 || cfg.Memory.HistoryLimit > 500)
        {
            throw Error($"memory.history_limit must be between 5 and 500, got {cfg.Memory.HistoryLimit}");
        }

        ValidateHotkeysConfig(cfg.Hotkeys);
        ValidateControllerHotkeysConfig(cfg.ControllerHotkeys);
        ValidateUiTheme(cfg.Ui);
        cfg.Poe2.TradeLeague = ValidatePoe2TradeLeagueValue(cfg.Poe2.TradeLeague);

        if (cfg.Profiles.Count == 0)
        {
            throw Error("At least one profile must be configured");
        }

        if (!cfg.Profiles.ContainsKey(cfg.ActiveProfileKey))
        {
            var keys = new List<object?>();
            foreach (string key in cfg.Profiles.Keys)
            {
                keys.Add(key);
            }

            throw Error($"profiles.active '{cfg.ActiveProfileKey}' not found in profiles: {PythonRepr(keys)}");
        }

        foreach (KeyValuePair<string, GameProfile> pair in cfg.Profiles)
        {
            string schema = pair.Value.MemorySchema;
            if (schema is not ("poe2" or "generic"))
            {
                throw Error($"profiles.{pair.Key}.memory_schema must be 'poe2' or 'generic', got {PythonRepr(schema)}");
            }
        }
    }

    public static void ValidateLlmConfig(LlmConfig llm)
    {
        ArgumentNullException.ThrowIfNull(llm);

        if (llm.MaxTurns < 0)
        {
            throw Error($"llm.max_turns must be >= 0, got {llm.MaxTurns}");
        }

        if (llm.IdleResetSeconds < 0)
        {
            throw Error($"llm.idle_reset_seconds must be >= 0, got {llm.IdleResetSeconds}");
        }

        if (llm.TurnTimeoutSeconds <= 0)
        {
            throw Error($"llm.turn_timeout_seconds must be > 0, got {llm.TurnTimeoutSeconds}");
        }

        if (llm.CompactAtTurns < 2)
        {
            throw Error($"llm.compact_at_turns must be >= 2, got {llm.CompactAtTurns}");
        }

        if (llm.MaxTurns > 2 && llm.CompactAtTurns >= llm.MaxTurns)
        {
            throw Error($"llm.compact_at_turns must be < llm.max_turns, got {llm.CompactAtTurns} >= {llm.MaxTurns}");
        }

        if (llm.CompactIdleSeconds < 0)
        {
            throw Error($"llm.compact_idle_seconds must be >= 0, got {llm.CompactIdleSeconds}");
        }

        if (llm.CompactIdleSeconds > MaxCompactIdleSeconds)
        {
            throw Error(
                $"llm.compact_idle_seconds must be between 0 and {MaxCompactIdleSeconds}, got {llm.CompactIdleSeconds}");
        }

        if (llm.IdleResetSeconds > 0
            && llm.CompactIdleSeconds > 0
            && llm.CompactIdleSeconds >= llm.IdleResetSeconds)
        {
            throw Error(
                $"llm.compact_idle_seconds must be < llm.idle_reset_seconds, got {llm.CompactIdleSeconds} >= {llm.IdleResetSeconds}");
        }

        if (llm.CompactTimeoutSeconds < 5 || llm.CompactTimeoutSeconds > 120)
        {
            throw Error(
                $"llm.compact_timeout_seconds must be between 5 and 120, got {llm.CompactTimeoutSeconds}");
        }

        if (llm.CompactBargeWaitMs < 0 || llm.CompactBargeWaitMs > 10000)
        {
            throw Error(
                $"llm.compact_barge_wait_ms must be between 0 and 10000, got {llm.CompactBargeWaitMs}");
        }

        string model = (llm.Model ?? string.Empty).Trim();
        llm.Model = model;

        string rawProvider = llm.Provider ?? string.Empty;
        string provider = LlmProviderCatalog.NormalizeKey(rawProvider);
        if (!LlmProviderCatalog.IsKnown(provider))
        {
            throw Error(
                $"llm.provider must be one of {LlmProviderCatalog.ProviderListText}, got '{rawProvider.Trim()}'");
        }

        llm.Provider = provider;

        llm.ApiBaseUrl = provider == LlmProviderCatalog.Local
            ? ValidateLocalApiBaseUrlValue(llm.ApiBaseUrl)
            : ValidateApiBaseUrlValue(llm.ApiBaseUrl);

        string rawEffort = llm.Effort ?? string.Empty;
        string effort = rawEffort.Trim().ToLowerInvariant();
        if (effort.Length > 0
            && effort is not ("none" or "low" or "medium" or "high" or "xhigh" or "max"))
        {
            throw Error(
                $"llm.effort must be empty or one of none, low, medium, high, xhigh, max, got '{rawEffort.Trim()}'");
        }

        if (effort.Length > 0 && provider == LlmProviderCatalog.Agy && AgyCommand.HasEffortSuffix(model))
        {
            throw Error(
                $"llm.effort cannot be set when llm.model '{model}' already specifies an effort suffix; set llm.effort to empty (Model default) or choose a base model ID");
        }

        llm.Effort = effort;
    }

    /// <summary>
    /// Validates the optional OpenAI-compatible gateway override. Empty is
    /// allowed; otherwise only https URLs or loopback http URLs are accepted.
    /// </summary>
    public static string ValidateApiBaseUrlValue(string? raw)
    {
        string original = (raw ?? string.Empty).Trim();
        if (original.Length == 0)
        {
            return string.Empty;
        }

        string trimmed = original.TrimEnd('/');
        if (trimmed.Length == 0
            || !Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)
            || uri.Host.Length == 0)
        {
            throw Error(
                $"llm.api_base_url must be empty, an https:// URL, or a loopback http:// URL (127.0.0.1 or localhost), got '{original}'");
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)))
        {
            return trimmed;
        }

        throw Error(
            $"llm.api_base_url must be empty, an https:// URL, or a loopback http:// URL (127.0.0.1 or localhost), got '{original}'");
    }

    /// <summary>
    /// Validates the optional Local LLM loopback endpoint. Empty means the
    /// default Ollama endpoint. Only http/https URLs whose authority host is
    /// literally <c>localhost</c>, <c>127.0.0.1</c>, or bracketed loopback IPv6
    /// <c>[::1]</c> are accepted; user info, queries, fragments, IPv4-mapped or
    /// non-loopback IPv6, and numeric/hex IPv4 aliases are rejected.
    /// </summary>
    public static string ValidateLocalApiBaseUrlValue(string? raw)
    {
        string original = (raw ?? string.Empty).Trim();
        if (original.Length == 0)
        {
            return string.Empty;
        }

        string trimmed = original.TrimEnd('/');
        if (trimmed.Length == 0)
        {
            throw LocalApiBaseUrlError(original);
        }

        if (original.Contains('?', StringComparison.Ordinal)
            || original.Contains('#', StringComparison.Ordinal)
            || original.Contains('\\', StringComparison.Ordinal))
        {
            throw LocalApiBaseUrlError(original);
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)
            || uri.Host.Length == 0
            || uri.UserInfo.Length > 0
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0)
        {
            throw LocalApiBaseUrlError(original);
        }

        bool schemeAllowed = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        if (!schemeAllowed)
        {
            throw LocalApiBaseUrlError(original);
        }

        bool hostAllowed = string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal)
            || string.Equals(uri.Host, "[::1]", StringComparison.Ordinal);
        if (!hostAllowed)
        {
            throw LocalApiBaseUrlError(original);
        }

        int schemeSeparator = trimmed.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparator <= 0)
        {
            throw LocalApiBaseUrlError(original);
        }

        string remainder = trimmed[(schemeSeparator + 3)..];
        int pathIndex = remainder.IndexOf('/', StringComparison.Ordinal);
        string authority = pathIndex >= 0 ? remainder[..pathIndex] : remainder;
        if (!IsAllowedLocalAuthority(authority))
        {
            throw LocalApiBaseUrlError(original);
        }

        return trimmed;
    }

    private static bool IsAllowedLocalAuthority(string authority)
    {
        if (authority.Length == 0 || authority.Contains('@', StringComparison.Ordinal))
        {
            return false;
        }

        if (authority[0] == '[')
        {
            const string LoopbackIpv6 = "[::1]";
            if (!authority.StartsWith(LoopbackIpv6, StringComparison.Ordinal))
            {
                return false;
            }

            string remainder = authority[LoopbackIpv6.Length..];
            if (remainder.Length == 0)
            {
                return true;
            }

            return remainder[0] == ':' && IsValidLocalPort(remainder[1..]);
        }

        string host = authority;
        int colon = authority.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            if (authority.IndexOf(':', colon + 1) >= 0)
            {
                return false;
            }

            host = authority[..colon];
            string portText = authority[(colon + 1)..];
            if (!IsValidLocalPort(portText))
            {
                return false;
            }
        }

        return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "127.0.0.1", StringComparison.Ordinal);
    }

    private static bool IsValidLocalPort(string portText)
        => portText.Length > 0
            && int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            && port is >= 1 and <= 65535;

    private static ConfigValidationException LocalApiBaseUrlError(string original)
        => Error(
            $"llm.api_base_url for Local LLM must be empty or a loopback URL (http://localhost, http://127.0.0.1, or http://[::1]), got '{original}'");

    public static void ValidateHotkeysConfig(HotkeysConfig hotkeys)
    {
        ArgumentNullException.ThrowIfNull(hotkeys);
        try
        {
            HotkeyValidation.ValidateHotkeyConfig(hotkeys);
        }
        catch (ArgumentException ex)
        {
            throw new ConfigValidationException(ex.Message, ex);
        }
    }

    private static void ValidateUiTheme(UiConfig ui)
    {
        string raw = ui.Theme ?? string.Empty;
        string normalized = raw.Trim().ToLowerInvariant();
        if (normalized.Length == 0)
        {
            ui.Theme = ThemeCatalog.DefaultTheme;
            return;
        }

        if (!ThemeCatalog.IsKnownTheme(normalized))
        {
            throw Error(
                $"ui.theme must be '{ThemeCatalog.CarbonCobalt}' or '{ThemeCatalog.ObsidianAzure}', got '{raw.Trim()}'");
        }

        ui.Theme = normalized;
    }

    public static void ValidateControllerHotkeysConfig(ControllerHotkeysConfig controllerHotkeys)
    {
        ArgumentNullException.ThrowIfNull(controllerHotkeys);
        NormalizeControllerHotkeysConfig(controllerHotkeys);
        IReadOnlyList<string> errors = ControllerHotkeyValidation.Validate(controllerHotkeys);
        if (errors.Count > 0)
        {
            throw Error(string.Join("; ", errors));
        }
    }

    internal static void NormalizeControllerHotkeysConfig(ControllerHotkeysConfig controllerHotkeys)
    {
        ArgumentNullException.ThrowIfNull(controllerHotkeys);
        controllerHotkeys.DeviceMode = NormalizeEnum(controllerHotkeys.DeviceMode);
        controllerHotkeys.GlyphStyle = NormalizeEnum(controllerHotkeys.GlyphStyle);
        controllerHotkeys.ActivationMode = NormalizeEnum(controllerHotkeys.ActivationMode);
        controllerHotkeys.VoiceTriggerMode = NormalizeEnum(controllerHotkeys.VoiceTriggerMode);
        controllerHotkeys.Conversation = NormalizeControllerChord(controllerHotkeys.Conversation);
        controllerHotkeys.PttVision = NormalizeControllerChord(controllerHotkeys.PttVision);
        controllerHotkeys.PttClipboard = NormalizeControllerChord(controllerHotkeys.PttClipboard);
        controllerHotkeys.PttVoiceOnly = NormalizeControllerChord(controllerHotkeys.PttVoiceOnly);
        controllerHotkeys.StopSpeaking = NormalizeControllerChord(controllerHotkeys.StopSpeaking);
        controllerHotkeys.ToggleMute = NormalizeControllerChord(controllerHotkeys.ToggleMute);
        controllerHotkeys.SnapVision = NormalizeControllerChord(controllerHotkeys.SnapVision);
    }

    private static string NormalizeEnum(string? value)
    {
        return (value ?? string.Empty).Trim().ToLowerInvariant();
    }

    private static string NormalizeControllerChord(string? value)
    {
        string text = (value ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        return ControllerChordParser.TryParse(text, out ControllerButtons buttons, out _)
            ? ControllerChordParser.FormatCanonical(buttons)
            : text;
    }

    internal static string CoerceString(string section, string key, object? value)
    {
        if (value is string text)
        {
            return text;
        }

        throw LoadTypeError(section, key, "str", value);
    }

    internal static bool CoerceBool(string section, string key, object? value)
    {
        if (value is bool flag)
        {
            return flag;
        }

        throw LoadTypeError(section, key, "bool", value);
    }

    internal static int CoerceInt(string section, string key, object? value)
    {
        if (value is int number)
        {
            return number;
        }

        if (value is long longNumber)
        {
            if (longNumber < int.MinValue || longNumber > int.MaxValue)
            {
                throw LoadTypeError(section, key, "int", value);
            }

            return (int)longNumber;
        }

        throw LoadTypeError(section, key, "int", value);
    }

    internal static double CoerceDouble(string section, string key, object? value)
    {
        if (value is bool)
        {
            throw LoadTypeError(section, key, "float", value);
        }

        if (value is int number)
        {
            return number;
        }

        if (value is long longNumber)
        {
            return longNumber;
        }

        if (value is double doubleNumber)
        {
            return doubleNumber;
        }

        if (value is float floatNumber)
        {
            return floatNumber;
        }

        throw LoadTypeError(section, key, "float", value);
    }

    internal static string ValidateDevicePatch(string section, string key, object? value)
    {
        string raw = RequirePatchString(section, key, value);
        string normalized = raw.Trim().ToLowerInvariant();
        if (normalized is not ("cuda" or "cpu"))
        {
            throw Error($"{section}.{key} must be 'cuda' or 'cpu', got '{raw}'");
        }

        return normalized;
    }

    internal static string ValidateTtsEngineValue(string? raw)
    {
        string original = raw ?? string.Empty;
        string normalized = original.Trim().ToLowerInvariant();
        if (normalized is not (TtsEngineCatalog.Kokoro or TtsEngineCatalog.PocketTts or TtsEngineCatalog.Supertonic or TtsEngineCatalog.Zonos))
        {
            throw Error($"tts.engine must be 'kokoro', 'pocket_tts', 'supertonic', or 'zonos', got '{original.Trim()}'");
        }

        return normalized;
    }

    internal static string ValidateTtsSupertonicVoiceValue(string? raw)
    {
        string original = raw ?? string.Empty;
        string normalized = original.Trim().ToUpperInvariant();
        if (!TtsEngineCatalog.IsKnownSupertonicVoice(normalized))
        {
            throw Error(
                $"tts.supertonic_voice must be one of M1..M5, F1..F5, got '{original.Trim()}'");
        }

        return normalized;
    }

    internal static string ValidateTtsSupertonicLanguageValue(string? raw)
    {
        string original = raw ?? string.Empty;
        string normalized = original.Trim().ToLowerInvariant();
        if (!TtsEngineCatalog.IsKnownSupertonicLanguage(normalized))
        {
            throw Error(
                $"tts.supertonic_lang must be one of the 31 supported language codes or 'na', got '{original.Trim()}'");
        }

        return normalized;
    }

    internal static int ValidateTtsSupertonicStepsValue(int value)
    {
        if (value < TtsEngineCatalog.MinSupertonicSteps || value > TtsEngineCatalog.MaxSupertonicSteps)
        {
            throw Error(
                $"tts.supertonic_steps must be between {TtsEngineCatalog.MinSupertonicSteps} and {TtsEngineCatalog.MaxSupertonicSteps}, got {value}");
        }

        return value;
    }

    internal static string ValidateTtsZonosVoiceValue(string? raw)
    {
        string original = raw ?? string.Empty;
        string normalized = original.Trim().ToLowerInvariant();
        if (!IsPocketVoiceSlug(normalized))
        {
            throw Error(
                $"tts.zonos_voice must be 1 to 64 characters of [a-z0-9_-], got '{original.Trim()}'");
        }

        // Unknown but well-formed voice slugs fall back cleanly to the default
        // preset voice so removed or future IDs never break startup.
        return TtsEngineCatalog.IsKnownZonosVoice(normalized)
            ? normalized
            : TtsEngineCatalog.DefaultZonosVoice;
    }

    internal static int ValidateTtsZonosIdleUnloadMinutesValue(int value)
    {
        if (value < TtsEngineCatalog.MinZonosIdleUnloadMinutes || value > TtsEngineCatalog.MaxZonosIdleUnloadMinutes)
        {
            throw Error(
                $"tts.zonos_idle_unload_minutes must be between {TtsEngineCatalog.MinZonosIdleUnloadMinutes} and {TtsEngineCatalog.MaxZonosIdleUnloadMinutes}, got {value}");
        }

        return value;
    }

    internal static string ValidateTtsPocketVoiceValue(string? raw)
    {
        string original = raw ?? string.Empty;
        string normalized = original.Trim().ToLowerInvariant();
        if (!IsPocketVoiceSlug(normalized))
        {
            throw Error(
                $"tts.pocket_voice must be 1 to 64 characters of [a-z0-9_-], got '{original.Trim()}'");
        }

        // Unknown but well-formed voice IDs fall back cleanly to the default
        // curated voice so removed or future IDs never break startup.
        return TtsEngineCatalog.IsKnownPocketVoice(normalized)
            ? normalized
            : TtsEngineCatalog.DefaultPocketVoice;
    }

    public static string ValidatePoe2TradeLeagueValue(string? raw)
    {
        if (!Poe2TradeLeagues.TryNormalizeLeague(raw, out string normalized))
        {
            string display = (raw ?? string.Empty).Trim();
            throw Error(
                $"poe2.trade_league must be 1 to {Poe2TradeLeagues.MaxLeagueLength} characters using letters, digits, spaces, apostrophes, or hyphens, got '{display}'");
        }

        return normalized;
    }

    private static bool IsPocketVoiceSlug(string value)
    {
        if (value.Length == 0 || value.Length > 64)
        {
            return false;
        }

        foreach (char c in value)
        {
            bool valid = (c >= 'a' && c <= 'z')
                || (c >= '0' && c <= '9')
                || c == '_'
                || c == '-';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    internal static string RequirePatchString(string section, string key, object? value)
    {
        if (value is string text)
        {
            return text;
        }

        throw PatchTypeError(section, key, "str", value);
    }

    internal static bool RequirePatchBool(string section, string key, object? value)
    {
        if (value is bool flag)
        {
            return flag;
        }

        throw PatchTypeError(section, key, "bool", value);
    }

    internal static int RequirePatchInt(string section, string key, object? value)
    {
        if (value is int number)
        {
            return number;
        }

        if (value is long longNumber)
        {
            if (longNumber < int.MinValue || longNumber > int.MaxValue)
            {
                throw PatchTypeError(section, key, "int", value);
            }

            return (int)longNumber;
        }

        throw PatchTypeError(section, key, "int", value);
    }

    internal static double RequirePatchFloat(string section, string key, object? value)
    {
        if (value is bool)
        {
            throw PatchTypeError(section, key, "float", value);
        }

        if (value is int or long or double or float)
        {
            double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (!double.IsFinite(number))
            {
                throw new ConfigValidationException($"{section}.{key} must be a finite number");
            }

            return number;
        }

        throw PatchTypeError(section, key, "float", value);
    }

    internal static string FormatDoubleForMessage(double value)
    {
        if (double.IsNaN(value))
        {
            return "nan";
        }

        if (double.IsPositiveInfinity(value))
        {
            return "inf";
        }

        if (double.IsNegativeInfinity(value))
        {
            return "-inf";
        }

        string text = value.ToString("R", CultureInfo.InvariantCulture);
        if (text.Contains('E', StringComparison.Ordinal))
        {
            text = text.Replace("E", "e", StringComparison.Ordinal);
        }

        if (!text.Contains('.', StringComparison.Ordinal) && !text.Contains('e', StringComparison.Ordinal))
        {
            text += ".0";
        }

        return text;
    }

    internal static string PythonTypeName(object? value)
    {
        return value switch
        {
            null => "NoneType",
            bool => "bool",
            int or long => "int",
            double or float => "float",
            string => "str",
            List<object?> => "list",
            TomlTableData => "dict",
            TomlDateTime => "datetime",
            _ => value.GetType().Name,
        };
    }

    internal static string PythonRepr(object? value)
    {
        switch (value)
        {
            case null:
                return "None";
            case bool flag:
                return flag ? "True" : "False";
            case string text:
                return ReprString(text);
            case int number:
                return number.ToString(CultureInfo.InvariantCulture);
            case long number:
                return number.ToString(CultureInfo.InvariantCulture);
            case double number:
                return ReprDouble(number);
            case float number:
                return ReprDouble(number);
            case List<object?> list:
            {
                return "[" + string.Join(", ", list.Select(PythonRepr)) + "]";
            }

            case TomlTableData table:
            {
                var entries = new List<string>();
                foreach (KeyValuePair<string, object?> pair in table)
                {
                    entries.Add($"'{pair.Key}': {PythonRepr(pair.Value)}");
                }

                return "{" + string.Join(", ", entries) + "}";
            }

            default:
                return value.ToString() ?? string.Empty;
        }
    }

    private static string ReprDouble(double value)
    {
        if (double.IsNaN(value))
        {
            return "nan";
        }

        if (double.IsPositiveInfinity(value))
        {
            return "inf";
        }

        if (double.IsNegativeInfinity(value))
        {
            return "-inf";
        }

        string text = value.ToString("R", CultureInfo.InvariantCulture);
        if (text.Contains('E', StringComparison.Ordinal))
        {
            text = text.Replace("E", "e", StringComparison.Ordinal);
        }

        if (!text.Contains('.', StringComparison.Ordinal) && !text.Contains('e', StringComparison.Ordinal))
        {
            text += ".0";
        }

        return text;
    }

    private static string ReprString(string text)
    {
        bool useDoubleQuotes = text.Contains('\'', StringComparison.Ordinal)
            && !text.Contains('"', StringComparison.Ordinal);
        char quote = useDoubleQuotes ? '"' : '\'';
        var builder = new System.Text.StringBuilder();
        builder.Append(quote);
        foreach (char c in text)
        {
            switch (c)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (c == quote)
                    {
                        builder.Append('\\');
                    }

                    builder.Append(c);
                    break;
            }
        }

        builder.Append(quote);
        return builder.ToString();
    }

    private static ConfigValidationException LoadTypeError(string section, string key, string expected, object? value)
    {
        return Error(
            $"[{section}].{key} must be {expected}, got {PythonTypeName(value)} {PythonRepr(value)}");
    }

    private static ConfigValidationException PatchTypeError(string section, string key, string expected, object? value)
    {
        return Error($"{section}.{key} must be {expected}, got {PythonTypeName(value)}");
    }

    private static ConfigValidationException Error(string message)
    {
        return new ConfigValidationException(message);
    }

    private static ConfigValidationException Error(FormattableString message)
    {
        return new ConfigValidationException(FormattableString.Invariant(message));
    }

}
