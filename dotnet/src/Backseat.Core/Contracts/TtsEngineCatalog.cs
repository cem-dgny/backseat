namespace Backseat.Core.Contracts;

/// <summary>
/// Describes one built-in voice exposed by a TTS engine. Voice IDs are the
/// stable keys persisted in config.toml; labels are user-facing strings.
/// </summary>
public sealed record TtsVoiceDescriptor(
    string Id,
    string Label,
    string Description,
    string Gender,
    string Accent,
    string Tone,
    string License,
    long ApproxDownloadBytes,
    bool IsDefault = false);

/// <summary>
/// Structured system footprint metadata for a TTS engine so Settings can show
/// compute, VRAM/RAM, and disk requirements before the user downloads a model.
/// </summary>
public sealed record TtsEngineSystemUsage(
    string Compute,
    string Vram,
    string Ram,
    string Summary,
    bool CpuOnly,
    bool SupportsCuda);

/// <summary>
/// Descriptor for one selectable TTS engine, including its short UI copy,
/// download size text, system usage summary, and built-in voice descriptors.
/// </summary>
public sealed record TtsEngineDescriptor(
    string Key,
    string DisplayName,
    string OptionLabel,
    string ShortTagline,
    string DownloadSizeText,
    string DefaultVoiceId,
    bool IsDefault,
    TtsEngineSystemUsage SystemUsage,
    IReadOnlyList<TtsVoiceDescriptor> Voices,
    bool SupportsSpeed = true,
    bool RequiresDownload = false);

/// <summary>
/// Single source of truth for selectable TTS engine keys, defaults, display
/// names, system footprint metadata, and the curated Pocket TTS and Supertonic 3
/// voice lists. Kokoro remains the default engine; Pocket TTS and Supertonic 3
/// are opt-in CPU-only engines.
/// </summary>
public static class TtsEngineCatalog
{
    public const string Kokoro = "kokoro";
    public const string PocketTts = "pocket_tts";
    public const string Supertonic = "supertonic";
    public const string DefaultEngine = Kokoro;
    public const string DefaultKokoroVoice = "af_heart";
    public const string DefaultPocketVoice = "alba";
    public const string DefaultSupertonicVoice = "F1";
    public const string DefaultSupertonicLanguage = "en";
    public const string DefaultSupertonicLang = DefaultSupertonicLanguage;
    public const int DefaultSupertonicSteps = 5;
    public const int MinSupertonicSteps = 3;
    public const int MaxSupertonicSteps = 20;

    public const string KokoroOptionLabel = "Kokoro-82M (Fast)";
    public const string PocketOptionLabel = "Kyutai Pocket TTS (Natural)";
    public const string SupertonicOptionLabel = "Supertonic 3 (Expressive, 31 langs)";

    public const string KokoroSystemUsageSummary =
        "CPU or CUDA GPU \u00b7 ~80-320 MB disk";
    public const string PocketSystemUsageSummary =
        "CPU only \u00b7 0 MB GPU VRAM \u00b7 ~250-350 MB RAM \u00b7 ~132 MB disk (+ ~6 MB/voice)";
    public const string SupertonicSystemUsageSummary =
        "CPU only \u00b7 0 MB GPU VRAM \u00b7 ~550-750 MB RAM \u00b7 ~398 MB disk (+ ~0.3 MB/voice)";

    private static readonly TtsVoiceDescriptor[] PocketVoiceArray =
    [
        new TtsVoiceDescriptor(
            "alba",
            "Alba (Warm Female, Default)",
            "Female, casual conversational English",
            "Female",
            "Casual English",
            "Warm",
            "CC BY 4.0",
            6_194_424,
            IsDefault: true),
        new TtsVoiceDescriptor(
            "marius",
            "Marius (Calm Male)",
            "Male, calm clear English",
            "Male",
            "General English",
            "Calm",
            "CC0 1.0",
            6_194_424),
        new TtsVoiceDescriptor(
            "javert",
            "Javert (Resonant Male)",
            "Male, clear resonant English",
            "Male",
            "General English",
            "Resonant",
            "CC0 1.0",
            6_194_424),
        new TtsVoiceDescriptor(
            "anna",
            "Anna (UK Female)",
            "Female, UK English",
            "Female",
            "UK English",
            "Clear",
            "CC BY 4.0",
            7_816_440),
        new TtsVoiceDescriptor(
            "vera",
            "Vera (UK Female)",
            "Female, UK English",
            "Female",
            "UK English",
            "Warm",
            "CC BY 4.0",
            6_735_096),
        new TtsVoiceDescriptor(
            "fantine",
            "Fantine (UK Female)",
            "Female, UK English",
            "Female",
            "UK English",
            "Gentle",
            "CC BY 4.0",
            6_538_488),
        new TtsVoiceDescriptor(
            "eponine",
            "Eponine (Scottish Female)",
            "Female, Scottish English",
            "Female",
            "Scottish English",
            "Bright",
            "CC BY 4.0",
            6_931_704),
        new TtsVoiceDescriptor(
            "azelma",
            "Azelma (Canadian Female)",
            "Female, Canadian English",
            "Female",
            "Canadian English",
            "Youthful",
            "CC BY 4.0",
            7_963_896),
        new TtsVoiceDescriptor(
            "charles",
            "Charles (UK Male)",
            "Male, UK English",
            "Male",
            "UK English",
            "Steady",
            "CC BY 4.0",
            6_194_424),
        new TtsVoiceDescriptor(
            "george",
            "George (US Male)",
            "Male, US English",
            "Male",
            "US English",
            "Friendly",
            "CC BY 4.0",
            6_243_576),
    ];

    private static readonly TtsVoiceDescriptor[] SupertonicVoiceArray =
    [
        new TtsVoiceDescriptor(
            "M1",
            "M1 (Upbeat Male)",
            "Male, lively, upbeat, standard clear tone",
            "Male",
            "Multilingual",
            "Upbeat",
            "OpenRAIL-M",
            291_748),
        new TtsVoiceDescriptor(
            "M2",
            "M2 (Deep Calm Male)",
            "Male, deep, robust, calm, serious",
            "Male",
            "Multilingual",
            "Deep Calm",
            "OpenRAIL-M",
            292_055),
        new TtsVoiceDescriptor(
            "M3",
            "M3 (Authoritative Male)",
            "Male, polished, confident, presentation tone",
            "Male",
            "Multilingual",
            "Authoritative",
            "OpenRAIL-M",
            290_198),
        new TtsVoiceDescriptor(
            "M4",
            "M4 (Soft Friendly Male)",
            "Male, soft, neutral, youthful, friendly",
            "Male",
            "Multilingual",
            "Soft Friendly",
            "OpenRAIL-M",
            291_522),
        new TtsVoiceDescriptor(
            "M5",
            "M5 (Warm Storytelling Male)",
            "Male, warm, soft-spoken, soothing",
            "Male",
            "Multilingual",
            "Warm Storytelling",
            "OpenRAIL-M",
            291_469),
        new TtsVoiceDescriptor(
            "F1",
            "F1 (Calm Steady Female, Default)",
            "Female, calm, slightly low, steady, composed",
            "Female",
            "Multilingual",
            "Calm Steady",
            "OpenRAIL-M",
            292_046,
            IsDefault: true),
        new TtsVoiceDescriptor(
            "F2",
            "F2 (Bright Cheerful Female)",
            "Female, bright, lively, playful, youthful",
            "Female",
            "Multilingual",
            "Bright Cheerful",
            "OpenRAIL-M",
            292_423),
        new TtsVoiceDescriptor(
            "F3",
            "F3 (Clear Announcer Female)",
            "Female, clear, articulate, broadcast-ready",
            "Female",
            "Multilingual",
            "Clear Announcer",
            "OpenRAIL-M",
            290_794),
        new TtsVoiceDescriptor(
            "F4",
            "F4 (Crisp Confident Female)",
            "Female, crisp, distinct, expressive",
            "Female",
            "Multilingual",
            "Crisp Confident",
            "OpenRAIL-M",
            291_808),
        new TtsVoiceDescriptor(
            "F5",
            "F5 (Gentle Soothing Female)",
            "Female, kind, gentle, soft-spoken",
            "Female",
            "Multilingual",
            "Gentle Soothing",
            "OpenRAIL-M",
            291_479),
    ];

    private static readonly string[] SupertonicLanguageArray =
    [
        "en", "ko", "ja", "ar", "bg", "cs", "da", "de", "el", "es",
        "et", "fi", "fr", "hi", "hr", "hu", "id", "it", "lt", "lv",
        "nl", "pl", "pt", "ro", "ru", "sk", "sl", "sv", "tr", "uk",
        "vi", "na",
    ];

    private static readonly TtsEngineDescriptor KokoroDescriptor = new(
        Kokoro,
        "Kokoro-82M",
        KokoroOptionLabel,
        "Fast, lightweight local voice",
        "~80-320 MB",
        DefaultKokoroVoice,
        IsDefault: true,
        new TtsEngineSystemUsage(
            "CPU or CUDA GPU",
            "Optional CUDA GPU",
            "Low RAM",
            KokoroSystemUsageSummary,
            CpuOnly: false,
            SupportsCuda: true),
        Array.AsReadOnly(Array.Empty<TtsVoiceDescriptor>()),
        SupportsSpeed: true,
        RequiresDownload: false);

    private static readonly TtsEngineDescriptor PocketTtsDescriptor = new(
        PocketTts,
        "Kyutai Pocket TTS",
        PocketOptionLabel,
        "Natural, CPU-only local voice",
        "~132 MB (+ ~6 MB/voice)",
        DefaultPocketVoice,
        IsDefault: false,
        new TtsEngineSystemUsage(
            "CPU only",
            "0 MB GPU VRAM",
            "~250-350 MB RAM",
            PocketSystemUsageSummary,
            CpuOnly: true,
            SupportsCuda: false),
        Array.AsReadOnly(PocketVoiceArray),
        SupportsSpeed: false,
        RequiresDownload: true);

    private static readonly TtsEngineDescriptor SupertonicDescriptor = new(
        Supertonic,
        "Supertonic 3",
        SupertonicOptionLabel,
        "Expressive, 31 langs, CPU-only",
        "~398 MB (+ ~0.3 MB/voice)",
        DefaultSupertonicVoice,
        IsDefault: false,
        new TtsEngineSystemUsage(
            "CPU only",
            "0 MB GPU VRAM",
            "~550-750 MB RAM",
            SupertonicSystemUsageSummary,
            CpuOnly: true,
            SupportsCuda: false),
        Array.AsReadOnly(SupertonicVoiceArray),
        SupportsSpeed: true,
        RequiresDownload: true);

    /// <summary>All selectable engines in display order (Kokoro default first, then Pocket TTS, then Supertonic 3).</summary>
    public static IReadOnlyList<TtsEngineDescriptor> Engines { get; } =
        Array.AsReadOnly([KokoroDescriptor, PocketTtsDescriptor, SupertonicDescriptor]);

    /// <summary>The 10 curated CC0 / CC BY 4.0 Pocket TTS English voices, alba first.</summary>
    public static IReadOnlyList<TtsVoiceDescriptor> PocketVoices { get; } =
        Array.AsReadOnly(PocketVoiceArray);

    /// <summary>Curated Pocket TTS voice IDs in display order.</summary>
    public static IReadOnlyList<string> PocketVoiceIds { get; } =
        Array.AsReadOnly(PocketVoiceArray.Select(static voice => voice.Id).ToArray());

    /// <summary>The 10 built-in OpenRAIL-M Supertonic 3 voices, M1..M5 then F1..F5 (F1 default).</summary>
    public static IReadOnlyList<TtsVoiceDescriptor> SupertonicVoices { get; } =
        Array.AsReadOnly(SupertonicVoiceArray);

    /// <summary>Built-in Supertonic 3 voice IDs in display order.</summary>
    public static IReadOnlyList<string> SupertonicVoiceIds { get; } =
        Array.AsReadOnly(SupertonicVoiceArray.Select(static voice => voice.Id).ToArray());

    /// <summary>Supertonic 3 spoken language codes (31 languages plus "na").</summary>
    public static IReadOnlyList<string> SupertonicSupportedLanguages { get; } =
        Array.AsReadOnly(SupertonicLanguageArray);

    /// <summary>Alias for <see cref="SupertonicSupportedLanguages"/>.</summary>
    public static IReadOnlyList<string> SupertonicLanguages => SupertonicSupportedLanguages;

    /// <summary>Trims and lowercases an engine key. Empty input falls back to Kokoro.</summary>
    public static string NormalizeKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultEngine;
        }

        string normalized = raw.Trim().ToLowerInvariant();
        return normalized.Length == 0 ? DefaultEngine : normalized;
    }

    /// <summary>True only for the known keys "kokoro", "pocket_tts", and "supertonic" (case-insensitive, trimmed).</summary>
    public static bool IsKnown(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        string normalized = key.Trim().ToLowerInvariant();
        return normalized is Kokoro or PocketTts or Supertonic;
    }

    /// <summary>True when the normalized engine key selects Pocket TTS.</summary>
    public static bool IsPocketTts(string? key) =>
        string.Equals(NormalizeKey(key), PocketTts, StringComparison.Ordinal);

    /// <summary>True when the normalized engine key selects Supertonic 3.</summary>
    public static bool IsSupertonic(string? key) =>
        string.Equals(NormalizeKey(key), Supertonic, StringComparison.Ordinal);

    /// <summary>True when the engine always runs on CPU (Pocket TTS and Supertonic 3).</summary>
    public static bool IsCpuOnly(string? key) =>
        NormalizeKey(key) is PocketTts or Supertonic;

    /// <summary>True when the engine honors the tts.speed setting (Kokoro and Supertonic 3).</summary>
    public static bool SupportsSpeed(string? key) =>
        NormalizeKey(key) is Kokoro or Supertonic;

    /// <summary>Display name for an engine key. Unknown keys resolve to Kokoro-82M.</summary>
    public static string DisplayName(string? key) => GetDescriptor(key).DisplayName;

    /// <summary>Dropdown option label for Settings -> Voice &amp; Audio.</summary>
    public static string OptionLabel(string? key) => GetDescriptor(key).OptionLabel;

    /// <summary>Returns the engine descriptor for a key. Unknown keys resolve to the default engine.</summary>
    public static TtsEngineDescriptor GetDescriptor(string? key)
    {
        string normalized = NormalizeKey(key);
        return normalized switch
        {
            PocketTts => PocketTtsDescriptor,
            Supertonic => SupertonicDescriptor,
            _ => KokoroDescriptor,
        };
    }

    /// <summary>Returns the descriptor for a known engine key, or null when unknown.</summary>
    public static TtsEngineDescriptor? FindDescriptor(string? key)
    {
        string normalized = NormalizeKey(key);
        return normalized switch
        {
            Kokoro => KokoroDescriptor,
            PocketTts => PocketTtsDescriptor,
            Supertonic => SupertonicDescriptor,
            _ => null,
        };
    }

    /// <summary>Returns descriptor metadata for the engine's voices (empty for Kokoro).</summary>
    public static IReadOnlyList<TtsVoiceDescriptor> VoicesFor(string? key) => GetDescriptor(key).Voices;

    /// <summary>True when the ID names one of the 10 curated Pocket TTS voices.</summary>
    public static bool IsKnownPocketVoice(string? voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId))
        {
            return false;
        }

        string normalized = voiceId.Trim().ToLowerInvariant();
        foreach (TtsVoiceDescriptor voice in PocketVoiceArray)
        {
            if (string.Equals(voice.Id, normalized, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Trims and lowercases a Pocket voice ID, falling back to the default voice.</summary>
    public static string NormalizePocketVoice(string? voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId))
        {
            return DefaultPocketVoice;
        }

        string normalized = voiceId.Trim().ToLowerInvariant();
        return IsKnownPocketVoice(normalized) ? normalized : DefaultPocketVoice;
    }

    /// <summary>Returns a Pocket voice descriptor, falling back to the default voice when unknown.</summary>
    public static TtsVoiceDescriptor GetPocketVoice(string? voiceId)
    {
        string normalized = NormalizePocketVoice(voiceId);
        foreach (TtsVoiceDescriptor voice in PocketVoiceArray)
        {
            if (string.Equals(voice.Id, normalized, StringComparison.Ordinal))
            {
                return voice;
            }
        }

        return PocketVoiceArray[0];
    }

    /// <summary>True when the ID names one of the 10 built-in Supertonic 3 voices (case-insensitive).</summary>
    public static bool IsKnownSupertonicVoice(string? voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId))
        {
            return false;
        }

        string normalized = voiceId.Trim().ToUpperInvariant();
        foreach (TtsVoiceDescriptor voice in SupertonicVoiceArray)
        {
            if (string.Equals(voice.Id, normalized, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Trims and uppercases a Supertonic 3 voice ID, falling back to the default voice (F1).</summary>
    public static string NormalizeSupertonicVoice(string? voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId))
        {
            return DefaultSupertonicVoice;
        }

        string normalized = voiceId.Trim().ToUpperInvariant();
        return IsKnownSupertonicVoice(normalized) ? normalized : DefaultSupertonicVoice;
    }

    /// <summary>Returns a Supertonic 3 voice descriptor, falling back to the default voice (F1) when unknown.</summary>
    public static TtsVoiceDescriptor GetSupertonicVoice(string? voiceId)
    {
        string normalized = NormalizeSupertonicVoice(voiceId);
        foreach (TtsVoiceDescriptor voice in SupertonicVoiceArray)
        {
            if (string.Equals(voice.Id, normalized, StringComparison.Ordinal))
            {
                return voice;
            }
        }

        foreach (TtsVoiceDescriptor voice in SupertonicVoiceArray)
        {
            if (voice.IsDefault)
            {
                return voice;
            }
        }

        return SupertonicVoiceArray[0];
    }

    /// <summary>True when the language code is one of the 31 Supertonic 3 languages or "na".</summary>
    public static bool IsKnownSupertonicLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return false;
        }

        string normalized = language.Trim().ToLowerInvariant();
        foreach (string code in SupertonicLanguageArray)
        {
            if (string.Equals(code, normalized, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Trims and lowercases a Supertonic 3 language code, falling back to "en" when unknown.</summary>
    public static string NormalizeSupertonicLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return DefaultSupertonicLanguage;
        }

        string normalized = language.Trim().ToLowerInvariant();
        return IsKnownSupertonicLanguage(normalized) ? normalized : DefaultSupertonicLanguage;
    }

    /// <summary>Alias for <see cref="NormalizeSupertonicLanguage"/>.</summary>
    public static string NormalizeSupertonicLang(string? language) =>
        NormalizeSupertonicLanguage(language);

    /// <summary>Clamps a Supertonic 3 denoising step count into the supported 3..20 range.</summary>
    public static int NormalizeSupertonicSteps(int steps) =>
        Math.Clamp(steps, MinSupertonicSteps, MaxSupertonicSteps);
}
