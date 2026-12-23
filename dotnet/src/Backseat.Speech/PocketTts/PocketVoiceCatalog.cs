using Backseat.Core.Contracts;

namespace Backseat.Speech.PocketTts;

/// <summary>
/// Exposes the 10 curated CC0 / CC BY 4.0 Pocket TTS English voices from
/// <see cref="TtsEngineCatalog.PocketVoices"/> with <c>alba</c> as the default.
/// </summary>
public sealed class PocketVoiceCatalog : IVoiceCatalog
{
    public const string DefaultVoiceId = TtsEngineCatalog.DefaultPocketVoice;

    private static readonly IReadOnlyList<VoiceOption> OptionList = Array.AsReadOnly(
        TtsEngineCatalog.PocketVoices
            .Select(static voice => new VoiceOption(voice.Id, voice.Label))
            .ToArray());

    /// <summary>Full curated voice descriptors aligned with the core engine catalog.</summary>
    public static IReadOnlyList<TtsVoiceDescriptor> Voices => TtsEngineCatalog.PocketVoices;

    /// <summary>Curated voice IDs in display order, alba first.</summary>
    public static IReadOnlyList<string> VoiceIds => TtsEngineCatalog.PocketVoiceIds;

    /// <summary>Curated voice options in display order, alba first.</summary>
    public static IReadOnlyList<VoiceOption> Options => OptionList;

    public string DefaultVoice => DefaultVoiceId;

    public IReadOnlyList<VoiceOption> ListVoices(string? includeVoiceId = null) => OptionList;

    public static bool IsKnownVoice(string? voiceId) => TtsEngineCatalog.IsKnownPocketVoice(voiceId);

    public static string NormalizeVoiceId(string? voiceId) =>
        TtsEngineCatalog.NormalizePocketVoice(voiceId);

    public static TtsVoiceDescriptor GetVoice(string? voiceId) =>
        TtsEngineCatalog.GetPocketVoice(voiceId);
}
