using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Backseat.Core.Contracts;

namespace Backseat.Speech.PocketTts;

/// <summary>
/// One immutable Pocket TTS model or voice artifact pinned to an exact
/// HuggingFace commit, byte length, and SHA-256 digest.
/// </summary>
public sealed record PocketTtsModelArtifact(
    string FileName,
    string PrimaryUrl,
    string? FallbackUrl,
    long SizeBytes,
    string Sha256)
{
    /// <summary>True when a verified fallback mirror URL is available.</summary>
    public bool HasFallback => !string.IsNullOrWhiteSpace(FallbackUrl);

    /// <summary>Primary URL first, then the optional verified mirror URL.</summary>
    public IReadOnlyList<string> DownloadUrls => HasFallback
        ? [PrimaryUrl, FallbackUrl!]
        : [PrimaryUrl];
}

/// <summary>
/// Pinned Pocket TTS (english_2026-04, INT8) download manifest verified
/// against HuggingFace and GitHub APIs without authentication. Every URL uses
/// an immutable commit SHA (never /resolve/main/) and every file is verified by
/// exact byte count and SHA-256 before promotion from its .part file.
/// </summary>
public static class PocketTtsModelManifest
{
    public const string LanguageBundle = "english_2026-04";

    public const string CoreCommit = "58a6d00cf13d239b6748cb0769f35c580a8f606c";
    public const string VoiceCommit = "e041936c75475d350b405bc870bcf7c22da4e9e6";
    public const string MirrorCommit = "407e6f1f54a36fa1af6396cdd9e74d6ae74aa367";

    public const string CorePrimaryBaseUrl =
        "https://huggingface.co/KevinAHM/pocket-tts-onnx/resolve/" + CoreCommit + "/onnx/" + LanguageBundle + "/";
    public const string CoreFallbackBaseUrl =
        "https://huggingface.co/PageEcho/pocket-tts-onnx/resolve/" + MirrorCommit + "/onnx/" + LanguageBundle + "/";
    public const string VoicePrimaryBaseUrl =
        "https://huggingface.co/kyutai/pocket-tts-without-voice-cloning/resolve/" + VoiceCommit + "/languages/" + LanguageBundle + "/embeddings/";
    public const string VoiceFallbackBaseUrl =
        "https://huggingface.co/PageEcho/pocket-tts-onnx/resolve/" + MirrorCommit + "/languages/" + LanguageBundle + "/embeddings/";

    public const string DefaultVoiceId = TtsEngineCatalog.DefaultPocketVoice;

    private const string BundleJsonSha256 = "bab643150f437f37df080a710520ff39ed9ebd9a339f8ebdc739f7eddfc28b3f";
    private const string TokenizerModelSha256 = "d461765ae179566678c93091c5fa6f2984c31bbe990bf1aa62d92c64d91bc3f6";
    private const string TextConditionerSha256 = "4ecee995fb69f85c7a7493d11f7b5ee15d9950facc7ab3f5c9c49ef1e03847bb";
    private const string FlowLmMainSha256 = "f9bd8106b79a0192c1c43399ab938fb24900a95c1c599870d75a884e99000116";
    private const string FlowLmFlowSha256 = "3dd781ee5abee9e195320bf0106bebd6372a852b3b36352524ee78b40554635d";
    private const string MimiDecoderSha256 = "3630450a3297a101792a6ac66619ebc70ab916b265e6220c2afaef8b1673f925";

    private static readonly PocketTtsModelArtifact[] VoiceArray =
    [
        Voice("alba", 6_194_424, "69c32db63ca56843d994f81f343f62e0bf2d73f7e4c9bc73e44bb1110b1d8845", mirrored: true),
        Voice("marius", 6_194_424, "04f84efcb77a0547ba582c058db496f7ff4920891d49d37b9950d128422582a8", mirrored: true),
        Voice("javert", 6_194_424, "0ae88e03ca4e76a0e16cbf321a807428febda9d9e9bc0358c02e7f9c9e2c263b", mirrored: false),
        Voice("anna", 7_816_440, "5ea82f78db006c9fd34e32ddd5aae82674b5b32646097977436458d00af80dfa", mirrored: true),
        Voice("vera", 6_735_096, "4bf50ddd957b5d218b264fdcf18efbbc7384d12da3eca98ca19b9e8dd6976acc", mirrored: true),
        Voice("fantine", 6_538_488, "51a8a4355d7f912d4959e4b1918314fda85ad47eba0a33a1d78a4a505d3465f5", mirrored: false),
        Voice("eponine", 6_931_704, "bda3b76a384ff355fe0350736387765946304ae8ca16e59f60ea3296a1c99cc6", mirrored: false),
        Voice("azelma", 7_963_896, "9f3e69f29075f991fd47774566865ef0e0e637cb5a35992c9919761b5b84b1de", mirrored: false),
        Voice("charles", 6_194_424, "299edc20182eeccfbf94e308626f259da4fbf339daa8d5905218f2b1774639b8", mirrored: true),
        Voice("george", 6_243_576, "0c1c6c57c55a98d81254b33728150c7776f40647fe95258d1a6c1a02780b5d02", mirrored: true),
    ];

    private static readonly PocketTtsModelArtifact[] CoreArray =
    [
        Core("bundle.json", 24_381, BundleJsonSha256),
        Core("tokenizer.model", 59_339, TokenizerModelSha256),
        Core("text_conditioner.onnx", 16_388_344, TextConditionerSha256),
        Core("flow_lm_main_int8.onnx", 76_341_079, FlowLmMainSha256),
        Core("flow_lm_flow_int8.onnx", 9_962_530, FlowLmFlowSha256),
        Core("mimi_decoder_int8.onnx", 22_684_077, MimiDecoderSha256),
    ];

    /// <summary>The 6 core INT8 bundle files in download order.</summary>
    public static IReadOnlyList<PocketTtsModelArtifact> CoreFiles { get; } = Array.AsReadOnly(CoreArray);

    /// <summary>Total expected byte length of the core bundle (125,459,750 bytes, ~132 MB with default voice).</summary>
    public static long TotalCoreBytes { get; } = CoreArray.Sum(static file => file.SizeBytes);

    /// <summary>The 10 curated CC0 / CC BY 4.0 Pocket TTS voices keyed by lowercase voice ID.</summary>
    public static IReadOnlyDictionary<string, PocketTtsModelArtifact> Voices { get; } = BuildVoiceDictionary();

    /// <summary>Curated voice IDs in display order, alba default first.</summary>
    public static IReadOnlyList<string> VoiceIds { get; } = Array.AsReadOnly(
        VoiceArray.Select(static file => Path.GetFileNameWithoutExtension(file.FileName)).ToArray());

    /// <summary>Returns the core artifact matching a case-insensitive file name, or null.</summary>
    public static PocketTtsModelArtifact? FindCoreFile(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        string normalized = fileName.Trim();
        foreach (PocketTtsModelArtifact file in CoreArray)
        {
            if (string.Equals(file.FileName, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }
        }

        return null;
    }

    /// <summary>Returns the core artifact for a file name or throws ArgumentException when unknown.</summary>
    public static PocketTtsModelArtifact GetCoreFile(string fileName) =>
        FindCoreFile(fileName)
        ?? throw new ArgumentException($"Unknown Pocket TTS core file '{fileName}'.", nameof(fileName));

    /// <summary>Returns the pinned artifact for a curated voice ID, or null when unknown.</summary>
    public static PocketTtsModelArtifact? FindVoice(string? voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId))
        {
            return null;
        }

        string normalized = voiceId.Trim().ToLowerInvariant();
        return Voices.TryGetValue(normalized, out PocketTtsModelArtifact? artifact) ? artifact : null;
    }

    /// <summary>Tries to resolve a curated voice ID to its pinned artifact.</summary>
    public static bool TryGetVoice(
        string? voiceId,
        [NotNullWhen(true)] out PocketTtsModelArtifact? artifact)
    {
        artifact = FindVoice(voiceId);
        return artifact is not null;
    }

    /// <summary>Returns the pinned artifact for a curated voice ID or throws ArgumentException.</summary>
    public static PocketTtsModelArtifact GetVoice(string voiceId) =>
        FindVoice(voiceId)
        ?? throw new ArgumentException($"Unknown Pocket TTS voice '{voiceId}'.", nameof(voiceId));

    /// <summary>Normalizes a voice ID, falling back to the default curated voice when unknown.</summary>
    public static string NormalizeVoiceId(string? voiceId) =>
        TtsEngineCatalog.NormalizePocketVoice(voiceId);

    private static PocketTtsModelArtifact Core(string fileName, long sizeBytes, string sha256) =>
        new(
            fileName,
            CorePrimaryBaseUrl + fileName,
            CoreFallbackBaseUrl + fileName,
            sizeBytes,
            sha256);

    private static PocketTtsModelArtifact Voice(
        string voiceId,
        long sizeBytes,
        string sha256,
        bool mirrored)
    {
        string fileName = $"{voiceId}.safetensors";
        return new PocketTtsModelArtifact(
            fileName,
            VoicePrimaryBaseUrl + fileName,
            mirrored ? VoiceFallbackBaseUrl + fileName : null,
            sizeBytes,
            sha256);
    }

    private static ReadOnlyDictionary<string, PocketTtsModelArtifact> BuildVoiceDictionary()
    {
        var map = new Dictionary<string, PocketTtsModelArtifact>(VoiceArray.Length, StringComparer.Ordinal);
        foreach (PocketTtsModelArtifact artifact in VoiceArray)
        {
            map[Path.GetFileNameWithoutExtension(artifact.FileName)] = artifact;
        }

        return new ReadOnlyDictionary<string, PocketTtsModelArtifact>(map);
    }
}
