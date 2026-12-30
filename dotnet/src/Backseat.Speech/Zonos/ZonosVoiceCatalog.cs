using Backseat.Core.Contracts;

namespace Backseat.Speech.Zonos;

/// <summary>
/// Exposes the 27 built-in Apache-2.0 ZONOS3-Mini preset voices with
/// <c>savannah</c> (American Female, natural) as the default. Voice IDs are
/// validated strictly so path traversal or control characters can never reach
/// the model path resolver or HTTP client.
/// </summary>
public sealed class ZonosVoiceCatalog : IVoiceCatalog
{
    public const string DefaultVoiceId = ZonosModelManifest.DefaultVoiceId;
    public const string DefaultLanguage = "en";
    public const string License = "Apache-2.0";

    private static readonly TtsVoiceDescriptor[] DescriptorArray = BuildDescriptors();

    private static readonly IReadOnlyList<TtsVoiceDescriptor> DescriptorList =
        Array.AsReadOnly(DescriptorArray);

    private static readonly IReadOnlyList<VoiceOption> OptionList = Array.AsReadOnly(
        DescriptorArray
            .Select(static descriptor => new VoiceOption(descriptor.Id, descriptor.Label))
            .ToArray());

    public static IReadOnlyList<TtsVoiceDescriptor> Voices => DescriptorList;

    public static IReadOnlyList<string> VoiceIds { get; } = Array.AsReadOnly(
        DescriptorArray.Select(static descriptor => descriptor.Id).ToArray());

    public static IReadOnlyList<VoiceOption> Options => OptionList;

    public string DefaultVoice => DefaultVoiceId;

    public IReadOnlyList<VoiceOption> ListVoices(string? includeVoiceId = null) => OptionList;

    public static bool IsSafeVoiceId(string? voiceId) =>
        ZonosModelManifest.IsSafeVoiceId(voiceId);

    public static bool IsKnownVoice(string? voiceId) =>
        ZonosModelManifest.FindVoice(voiceId) is not null;

    public static string NormalizeVoiceId(string? voiceId) =>
        ZonosModelManifest.NormalizeVoiceId(voiceId);

    public static bool TryValidateVoiceId(string? voiceId, out string normalized)
    {
        normalized = DefaultVoiceId;
        if (!IsSafeVoiceId(voiceId))
        {
            return false;
        }

        string candidate = voiceId!.Trim().ToLowerInvariant();
        if (!ZonosModelManifest.Voices.ContainsKey(candidate))
        {
            return false;
        }

        normalized = candidate;
        return true;
    }

    public static string ValidateVoiceId(string? voiceId)
    {
        if (!TryValidateVoiceId(voiceId, out string normalized))
        {
            throw new ArgumentException(
                $"Invalid or unknown ZONOS3 voice ID '{voiceId}'. Available voices: {string.Join(", ", VoiceIds)}.",
                nameof(voiceId));
        }

        return normalized;
    }

    public static TtsVoiceDescriptor GetVoice(string? voiceId)
    {
        string normalized = NormalizeVoiceId(voiceId);
        foreach (TtsVoiceDescriptor descriptor in DescriptorArray)
        {
            if (string.Equals(descriptor.Id, normalized, StringComparison.Ordinal))
            {
                return descriptor;
            }
        }

        return DescriptorArray[0];
    }

    private static TtsVoiceDescriptor[] BuildDescriptors()
    {
        (string Id, string Label, string Description, string Gender, string Accent, string Tone)[] entries =
        [
            ("savannah", "Savannah (American Female, Default)", "Female, American English, natural conversational tone", "Female", "American English", "Natural"),
            ("cillian", "Cillian (Irish Male)", "Male, Irish English, warm conversational tone", "Male", "Irish English", "Warm"),
            ("imogen", "Imogen (British Female)", "Female, British English, clear articulate tone", "Female", "British English", "Clear"),
            ("jett", "Jett (Energetic Male)", "Male, English, upbeat energetic delivery", "Male", "English", "Energetic"),
            ("morgana", "Morgana (Witch Female)", "Female, English, theatrical witch voice", "Female", "English", "Theatrical"),
            ("rupert", "Rupert (British Male)", "Male, British English, steady composed tone", "Male", "British English", "Steady"),
            ("sakura", "Sakura (Anime Female)", "Female, English, bright anime style", "Female", "English", "Bright"),
            ("thaddeus", "Thaddeus (Announcer Male)", "Male, English, projected announcer voice", "Male", "English", "Announcer"),
            ("willow", "Willow (ASMR Female)", "Female, English, soft ASMR whisper tone", "Female", "English", "ASMR"),
            ("wyatt", "Wyatt (American Male)", "Male, American English, friendly casual tone", "Male", "American English", "Friendly"),
            ("gaspard", "Gaspard (French Male)", "Male, French, calm conversational tone", "Male", "French", "Calm"),
            ("liesel", "Liesel (German Female)", "Female, German, warm clear tone", "Female", "German", "Warm"),
            ("wolfgang", "Wolfgang (German Male)", "Male, German, steady deep tone", "Male", "German", "Steady"),
            ("ananya", "Ananya (Hindi Female)", "Female, Hindi, clear friendly tone", "Female", "Hindi", "Clear"),
            ("arjun", "Arjun (Hindi Male)", "Male, Hindi, calm confident tone", "Male", "Hindi", "Calm"),
            ("ginevra", "Ginevra (Italian Female)", "Female, Italian, warm expressive tone", "Female", "Italian", "Warm"),
            ("lorenzo", "Lorenzo (Italian Male)", "Male, Italian, steady conversational tone", "Male", "Italian", "Steady"),
            ("minjun", "Minjun (Korean Male)", "Male, Korean, calm clear tone", "Male", "Korean", "Calm"),
            ("seoyeon", "Seoyeon (Korean Female)", "Female, Korean, bright natural tone", "Female", "Korean", "Bright"),
            ("haoran", "Haoran (Mandarin Male)", "Male, Mandarin Chinese, energetic delivery", "Male", "Mandarin Chinese", "Energetic"),
            ("meilin", "Meilin (Mandarin Female)", "Female, Mandarin Chinese, energetic delivery", "Female", "Mandarin Chinese", "Energetic"),
            ("leonor", "Leonor (Portuguese Female)", "Female, Portuguese, warm natural tone", "Female", "Portuguese", "Warm"),
            ("thiago", "Thiago (Portuguese Male)", "Male, Portuguese, friendly conversational tone", "Male", "Portuguese", "Friendly"),
            ("rodrigo", "Rodrigo (Spanish Male)", "Male, Spanish, steady clear tone", "Male", "Spanish", "Steady"),
            ("ximena", "Ximena (Spanish Female)", "Female, Spanish, warm expressive tone", "Female", "Spanish", "Warm"),
            ("chaitanya", "Chaitanya (Telugu Male)", "Male, Telugu, clear confident tone", "Male", "Telugu", "Clear"),
            ("sravya", "Sravya (Telugu Female)", "Female, Telugu, warm friendly tone", "Female", "Telugu", "Warm"),
        ];

        var descriptors = new TtsVoiceDescriptor[entries.Length];
        for (int index = 0; index < entries.Length; index++)
        {
            (string id, string label, string description, string gender, string accent, string tone) = entries[index];
            ZonosModelArtifact artifact = ZonosModelManifest.GetVoice(id);
            descriptors[index] = new TtsVoiceDescriptor(
                id,
                label,
                description,
                gender,
                accent,
                tone,
                License,
                artifact.SizeBytes,
                string.Equals(id, DefaultVoiceId, StringComparison.Ordinal));
        }

        return descriptors;
    }
}
