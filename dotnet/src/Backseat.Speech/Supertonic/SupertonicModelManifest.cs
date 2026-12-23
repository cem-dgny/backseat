using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Backseat.Core.Contracts;

namespace Backseat.Speech.Supertonic;

/// <summary>
/// One immutable Supertonic 3 model, license, or voice artifact pinned to an
/// exact HuggingFace commit, byte length, and SHA-256 digest.
/// </summary>
public sealed record SupertonicModelArtifact(
    string RelativePath,
    string PrimaryUrl,
    string? FallbackUrl,
    long SizeBytes,
    string Sha256)
{
    /// <summary>Leaf file name of the artifact (for example "M1.json" or "LICENSE").</summary>
    public string FileName => Path.GetFileName(RelativePath);

    /// <summary>True when a verified fallback mirror URL is available.</summary>
    public bool HasFallback => !string.IsNullOrWhiteSpace(FallbackUrl);

    /// <summary>Primary URL first, then the optional verified mirror URL.</summary>
    public IReadOnlyList<string> DownloadUrls => HasFallback
        ? [PrimaryUrl, FallbackUrl!]
        : [PrimaryUrl];
}

/// <summary>
/// Resolved on-disk paths for a Supertonic 3 model cache. Preserves the upstream
/// repository layout: <c>onnx/*.onnx</c>, <c>onnx/tts.json</c>,
/// <c>onnx/unicode_indexer.json</c>, <c>LICENSE</c>, and <c>voice_styles/*.json</c>.
/// </summary>
public sealed record SupertonicModelPaths(
    string ModelDirectory,
    string OnnxDirectory,
    string VoiceStylesDirectory,
    string DurationPredictorPath,
    string TextEncoderPath,
    string VectorEstimatorPath,
    string VocoderPath,
    string TtsConfigPath,
    string UnicodeIndexerPath,
    string LicensePath)
{
    /// <summary>Builds the standard model path layout under a cache directory.</summary>
    public static SupertonicModelPaths ForDirectory(string modelDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelDirectory);
        string directory = Path.GetFullPath(modelDirectory);
        string onnx = Path.Combine(directory, "onnx");
        return new SupertonicModelPaths(
            directory,
            onnx,
            Path.Combine(directory, "voice_styles"),
            Path.Combine(onnx, "duration_predictor.onnx"),
            Path.Combine(onnx, "text_encoder.onnx"),
            Path.Combine(onnx, "vector_estimator.onnx"),
            Path.Combine(onnx, "vocoder.onnx"),
            Path.Combine(onnx, "tts.json"),
            Path.Combine(onnx, "unicode_indexer.json"),
            Path.Combine(directory, SupertonicModelManifest.LicenseFileName));
    }

    /// <summary>Resolves the cached style JSON path for a Supertonic 3 voice ID.</summary>
    public string GetVoiceStylePath(string voiceId) =>
        Path.Combine(
            VoiceStylesDirectory,
            $"{TtsEngineCatalog.NormalizeSupertonicVoice(voiceId)}.json");
}

/// <summary>
/// Pinned Supertonic 3 (Supertone/supertonic-3, FP32 ONNX) download manifest
/// verified against HuggingFace APIs without authentication. Every URL uses an
/// immutable commit SHA (never /resolve/main/), every file is verified by exact
/// byte count and SHA-256 before promotion from its .part file, and every
/// artifact also pins the verified supertone-oss-archive mirror.
/// </summary>
public static class SupertonicModelManifest
{
    public const string ModelVersion = "supertonic-3";
    public const string PrimaryRepo = "Supertone/supertonic-3";
    public const string FallbackRepo = "supertone-oss-archive/supertonic-3";

    public const string PrimaryCommit = "3cadd1ee6394adea1bd021217a0e650ede09a323";
    public const string FallbackCommit = "aafc6e32416a594460b32413efc49d7fe4ce6d46";
    public const string MirrorCommit = FallbackCommit;

    public const string PrimaryBaseUrl =
        "https://huggingface.co/" + PrimaryRepo + "/resolve/" + PrimaryCommit + "/";
    public const string FallbackBaseUrl =
        "https://huggingface.co/" + FallbackRepo + "/resolve/" + FallbackCommit + "/";

    public const string OnnxPathPrefix = "onnx/";
    public const string VoiceStylesPathPrefix = "voice_styles/";

    public const string LicenseFileName = "LICENSE";
    public const string LicenseName = "BigScience OpenRAIL-M";
    public const long LicenseBytes = 15_007;
    public const string LicenseSha256 = "0d944a9110fed9a9602d60e0423a272903e7bd21ab060490774efc77c2275e9f";

    public const string DefaultVoiceId = TtsEngineCatalog.DefaultSupertonicVoice;
    public const string DefaultLanguage = TtsEngineCatalog.DefaultSupertonicLanguage;
    public const int DefaultSteps = TtsEngineCatalog.DefaultSupertonicSteps;

    private const string DurationPredictorSha256 = "c3eb91414d5ff8a7a239b7fe9e34e7e2bf8a8140d8375ffb14718b1c639325db";
    private const string TextEncoderSha256 = "c7befd5ea8c3119769e8a6c1486c4edc6a3bc8365c67621c881bbb774b9902ff";
    private const string VectorEstimatorSha256 = "883ac868ea0275ef0e991524dc64f16b3c0376efd7c320af6b53f5b780d7c61c";
    private const string VocoderSha256 = "085de76dd8e8d5836d6ca66826601f615939218f90e519f70ee8a36ed2a4c4ba";
    private const string TtsConfigSha256 = "42078d3aef1cd43ab43021f3c54f47d2d75ceb4e75f627f118890128b06a0d09";
    private const string UnicodeIndexerSha256 = "9bf7346e43883a81f8645c81224f786d43c5b57f3641f6e7671a7d6c493cb24f";

    private static readonly SupertonicModelArtifact[] VoiceArray =
    [
        Voice("M1", 291_748, "e35604687f5d23694b8e91593a93eec0e4eca6c0b02bb8ed69139ab2ea6b0a5b"),
        Voice("M2", 292_055, "b76cbf62bac707c710cf0ae5aba5e31eea1a6339a9734bfae33ab98499534a50"),
        Voice("M3", 290_198, "ea1ac35ccb91b0d7ecad533a2fbd0eec10c91513d8951e3b25fbba99954e159b"),
        Voice("M4", 291_522, "ca8eefad4fcd989c9379032ff3e50738adc547eeb5e221b82593a6d7b3bac303"),
        Voice("M5", 291_469, "dd22b92740314321f8ae11c5e87f8dd60d060f15dd3a632b5adf77f471f77af2"),
        Voice("F1", 292_046, "bbdec6ee00231c2c742ad05483df5334cab3b52fda3ba38e6a07059c4563dbc2"),
        Voice("F2", 292_423, "7c722c6a72707b1a77f035d67f0d1351ba187738e06f7683e8c72b1df3477fc6"),
        Voice("F3", 290_794, "12f6ef2573baa2defa1128069cb59f203e3ab67c92af77b42df8a0e3a2f7c6ab"),
        Voice("F4", 291_808, "c2fa764c1225a76dfc3e2c73e8aa4f70d9ee48793860eb34c295fff01c2e032b"),
        Voice("F5", 291_479, "45966e73316415626cf41a7d1c6f3b4c70dbc1ba2bee5c1978ef0ce33244fc8d"),
    ];

    private static readonly SupertonicModelArtifact[] CoreArray =
    [
        Core(OnnxPathPrefix + "duration_predictor.onnx", 3_700_147, DurationPredictorSha256),
        Core(OnnxPathPrefix + "text_encoder.onnx", 36_416_150, TextEncoderSha256),
        Core(OnnxPathPrefix + "vector_estimator.onnx", 256_534_781, VectorEstimatorSha256),
        Core(OnnxPathPrefix + "vocoder.onnx", 101_424_195, VocoderSha256),
        Core(OnnxPathPrefix + "tts.json", 8_253, TtsConfigSha256),
        Core(OnnxPathPrefix + "unicode_indexer.json", 277_676, UnicodeIndexerSha256),
        Core(LicenseFileName, LicenseBytes, LicenseSha256),
    ];

    /// <summary>The 7 core artifacts in download order (4 ONNX graphs, 2 JSON configs, LICENSE).</summary>
    public static IReadOnlyList<SupertonicModelArtifact> CoreFiles { get; } = Array.AsReadOnly(CoreArray);

    /// <summary>Total expected byte length of the core bundle plus LICENSE (398,376,209 bytes).</summary>
    public static long TotalCoreBytes { get; } = CoreArray.Sum(static file => file.SizeBytes);

    /// <summary>The 10 built-in OpenRAIL-M Supertonic 3 voices keyed by uppercase voice ID.</summary>
    public static IReadOnlyDictionary<string, SupertonicModelArtifact> Voices { get; } = BuildVoiceDictionary();

    /// <summary>Built-in voice IDs in display order, M1..M5 then F1..F5.</summary>
    public static IReadOnlyList<string> VoiceIds { get; } = Array.AsReadOnly(
        VoiceArray.Select(static file => Path.GetFileNameWithoutExtension(file.RelativePath)).ToArray());

    /// <summary>Total expected byte length of all 10 voice style files (2,915,542 bytes).</summary>
    public static long TotalVoiceBytes { get; } = VoiceArray.Sum(static file => file.SizeBytes);

    /// <summary>Grand total of core, LICENSE, and all 10 voices (401,291,751 bytes).</summary>
    public static long GrandTotalBytes { get; } = TotalCoreBytes + TotalVoiceBytes;

    /// <summary>The pinned BigScience OpenRAIL-M license artifact.</summary>
    public static SupertonicModelArtifact LicenseFile => CoreArray[^1];

    /// <summary>Returns the core or LICENSE artifact matching a relative path or leaf name, or null.</summary>
    public static SupertonicModelArtifact? FindCoreFile(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        string normalized = fileName.Trim().Replace('\\', '/');
        foreach (SupertonicModelArtifact file in CoreArray)
        {
            if (string.Equals(file.RelativePath, normalized, StringComparison.OrdinalIgnoreCase)
                || string.Equals(file.FileName, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }
        }

        return null;
    }

    /// <summary>Returns the core artifact for a relative path or leaf name, or throws when unknown.</summary>
    public static SupertonicModelArtifact GetCoreFile(string fileName) =>
        FindCoreFile(fileName)
        ?? throw new ArgumentException($"Unknown Supertonic core file '{fileName}'.", nameof(fileName));

    /// <summary>Returns the pinned artifact for a built-in voice ID, or null when unknown.</summary>
    public static SupertonicModelArtifact? FindVoice(string? voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId))
        {
            return null;
        }

        string normalized = voiceId.Trim().ToUpperInvariant();
        return Voices.TryGetValue(normalized, out SupertonicModelArtifact? artifact) ? artifact : null;
    }

    /// <summary>Tries to resolve a built-in voice ID to its pinned artifact.</summary>
    public static bool TryGetVoice(
        string? voiceId,
        [NotNullWhen(true)] out SupertonicModelArtifact? artifact)
    {
        artifact = FindVoice(voiceId);
        return artifact is not null;
    }

    /// <summary>Returns the pinned artifact for a built-in voice ID or throws ArgumentException.</summary>
    public static SupertonicModelArtifact GetVoice(string voiceId) =>
        FindVoice(voiceId)
        ?? throw new ArgumentException($"Unknown Supertonic voice '{voiceId}'.", nameof(voiceId));

    /// <summary>Normalizes a voice ID, falling back to the default voice (F1) when unknown.</summary>
    public static string NormalizeVoiceId(string? voiceId) =>
        TtsEngineCatalog.NormalizeSupertonicVoice(voiceId);

    /// <summary>Builds the resolved model path layout for a cache directory.</summary>
    public static SupertonicModelPaths CreatePaths(string? modelDirectory = null)
    {
        string directory = string.IsNullOrWhiteSpace(modelDirectory)
            ? SpeechPaths.SupertonicModelsDirectory
            : Path.GetFullPath(modelDirectory);
        return SupertonicModelPaths.ForDirectory(directory);
    }

    private static SupertonicModelArtifact Core(string relativePath, long sizeBytes, string sha256) =>
        new(
            relativePath,
            PrimaryBaseUrl + relativePath,
            FallbackBaseUrl + relativePath,
            sizeBytes,
            sha256);

    private static SupertonicModelArtifact Voice(string voiceId, long sizeBytes, string sha256)
    {
        string relativePath = $"{VoiceStylesPathPrefix}{voiceId}.json";
        return new SupertonicModelArtifact(
            relativePath,
            PrimaryBaseUrl + relativePath,
            FallbackBaseUrl + relativePath,
            sizeBytes,
            sha256);
    }

    private static ReadOnlyDictionary<string, SupertonicModelArtifact> BuildVoiceDictionary()
    {
        var map = new Dictionary<string, SupertonicModelArtifact>(VoiceArray.Length, StringComparer.Ordinal);
        foreach (SupertonicModelArtifact artifact in VoiceArray)
        {
            map[Path.GetFileNameWithoutExtension(artifact.RelativePath)] = artifact;
        }

        return new ReadOnlyDictionary<string, SupertonicModelArtifact>(map);
    }
}
