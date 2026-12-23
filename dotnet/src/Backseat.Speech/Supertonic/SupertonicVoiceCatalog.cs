using Backseat.Core.Contracts;

namespace Backseat.Speech.Supertonic;

/// <summary>
/// Exposes the 10 built-in OpenRAIL-M Supertonic 3 voices from
/// <see cref="TtsEngineCatalog.SupertonicVoices"/> with <c>F1</c> (Calm Steady
/// Female) as the default, plus the 31 supported languages and the
/// language-agnostic <c>"na"</c> code.
/// </summary>
public sealed class SupertonicVoiceCatalog : IVoiceCatalog
{
    public const string DefaultVoiceId = TtsEngineCatalog.DefaultSupertonicVoice;
    public const string DefaultLanguage = TtsEngineCatalog.DefaultSupertonicLanguage;

    private static readonly IReadOnlyList<VoiceOption> OptionList = Array.AsReadOnly(
        TtsEngineCatalog.SupertonicVoices
            .Select(static voice => new VoiceOption(voice.Id, voice.Label))
            .ToArray());

    /// <summary>Full curated voice descriptors aligned with the core engine catalog.</summary>
    public static IReadOnlyList<TtsVoiceDescriptor> Voices => TtsEngineCatalog.SupertonicVoices;

    /// <summary>Built-in voice IDs in display order, M1..M5 then F1..F5.</summary>
    public static IReadOnlyList<string> VoiceIds => TtsEngineCatalog.SupertonicVoiceIds;

    /// <summary>Curated voice options in display order, M1..M5 then F1..F5.</summary>
    public static IReadOnlyList<VoiceOption> Options => OptionList;

    /// <summary>Supported spoken language codes (31 languages plus "na").</summary>
    public static IReadOnlyList<string> Languages => TtsEngineCatalog.SupertonicSupportedLanguages;

    public string DefaultVoice => DefaultVoiceId;

    public IReadOnlyList<VoiceOption> ListVoices(string? includeVoiceId = null) => OptionList;

    public static bool IsKnownVoice(string? voiceId) =>
        TtsEngineCatalog.IsKnownSupertonicVoice(voiceId);

    public static string NormalizeVoiceId(string? voiceId) =>
        TtsEngineCatalog.NormalizeSupertonicVoice(voiceId);

    public static TtsVoiceDescriptor GetVoice(string? voiceId) =>
        TtsEngineCatalog.GetSupertonicVoice(voiceId);

    public static bool IsKnownLanguage(string? language) =>
        TtsEngineCatalog.IsKnownSupertonicLanguage(language);

    public static string NormalizeLanguage(string? language) =>
        TtsEngineCatalog.NormalizeSupertonicLanguage(language);
}
