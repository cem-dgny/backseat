using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace Backseat.Speech.Zonos;

/// <summary>
/// One immutable ZONOS3-Mini model, runtime companion, or preset voice
/// embedding artifact pinned to load from Hugging Face with an exact byte
/// length and optional SHA-256 digest.
/// </summary>
public sealed record ZonosModelArtifact(
    string RelativePath,
    string PrimaryUrl,
    string? FallbackUrl,
    long SizeBytes,
    string? Sha256)
{
    public string FileName => Path.GetFileName(RelativePath);

    public bool HasFallback => !string.IsNullOrWhiteSpace(FallbackUrl);

    public bool HasPinnedSha256 => !string.IsNullOrWhiteSpace(Sha256);

    public IReadOnlyList<string> DownloadUrls => HasFallback
        ? [PrimaryUrl, FallbackUrl!]
        : [PrimaryUrl];
}

/// <summary>
/// Pinned ZONOS3-Mini preset-voice bundle manifest. The minimal runtime bundle
/// is three GGUF files (backbone, decoder, steering) plus the 27 built-in
/// preset voice safetensors files from Hugging Face. Every URL is HTTPS and
/// restricted to the Zyphra Hugging Face repository or its CDN redirect hosts.
/// </summary>
public static class ZonosModelManifest
{
    public const string ModelVersion = ZonosPaths.ModelVersion;
    public const string Repository = "Zyphra/ZONOS3-Mini";
    public const string Revision = "main";
    public const string RepoBaseUrl =
        "https://huggingface.co/" + Repository + "/resolve/" + Revision + "/";
    public const string GgufBaseUrl = RepoBaseUrl + "gguf/";
    public const string VoicesBaseUrl = RepoBaseUrl + "voices/";

    public const string DefaultVoiceId = ZonosPaths.DefaultVoiceId;
    public const string BackboneFileName = "backbone-ptq.gguf";
    public const string DecoderFileName = "zac-keep2.gguf";
    public const string SteerFileName = "steer.gguf";

    public const string BackboneRelativePath = "gguf/" + BackboneFileName;
    public const string DecoderRelativePath = "gguf/" + DecoderFileName;
    public const string SteerRelativePath = "gguf/" + SteerFileName;

    public const int MaxRedirects = 5;

    private static readonly string[] AllowedDownloadHosts =
    [
        "huggingface.co",
        "cdn-lfs.hf.co",
        "cdn-lfs-us-1.hf.co",
        "cdn-lfs-eu-1.hf.co",
        "cas-bridge.xethub.hf.co",
        "transfer.xethub.hf.co",
        "us.aws.cdn.hf.co",
        "eu.aws.cdn.hf.co",
    ];

    private static readonly ZonosModelArtifact[] CoreArray =
    [
        new ZonosModelArtifact(
            BackboneRelativePath,
            GgufBaseUrl + BackboneFileName,
            null,
            663_150_624,
            "66fceb6d73a8c30bde80249e4112bb308380ab7f3384fa11c8e4048115e4ceec"),
        new ZonosModelArtifact(
            DecoderRelativePath,
            GgufBaseUrl + DecoderFileName,
            null,
            452_325_440,
            "834e5b70b88294afc3c702a478487e0664dcc6b574c16fc6167d72444aabeafd"),
        new ZonosModelArtifact(
            SteerRelativePath,
            GgufBaseUrl + SteerFileName,
            null,
            204_960,
            "6e8e3f86e89a09801ce083b9286f43263ec696acfaff72e25aca537aa9efa90c"),
    ];

    private static readonly ZonosModelArtifact[] VoiceArray =
    [
        Voice("savannah", 7_752, "f2b3e33ecc9ef09026e60a6550698c8d6d068765273d464ab0e27e87e9719326"),
        Voice("cillian", 6_712, "b3ac00931602dffb19e8a678afd169cff9e6ef67a8433485458a20af7adb00f1"),
        Voice("imogen", 8_512, "abbf7cac4f5a726e846c69d554222f599fd885e5a2b4d45143f9c1f27829769e"),
        Voice("jett", 7_392, "a4b8b71a060f3bc6e11b69c8e7f630f7123ed55cfcbc302ccb2c993b621898b1"),
        Voice("morgana", 13_232, "54901c9ea9fcbf4d25144bf41477a19d7a96942e9c04089e93d705fcf2122554"),
        Voice("rupert", 8_832, "57e089b435140fd5413df96613f19fac97f4021e66bdb0bc18dbf50f6e0c9d1f"),
        Voice("sakura", 9_952, "e8392853a4caef824cb4320a90c3778bd41e7e5f9776da9fd68e3a993f4b189d"),
        Voice("thaddeus", 10_152, "81bc4e1ad1c08b18a7d73cbc5859048b940d98eb965b0fd2e67736663d4071bb"),
        Voice("willow", 15_832, "a225c1d8de693b3c5299cc9f0c01043084d80e93591fbf4ee6dc87c9326fa6da"),
        Voice("wyatt", 11_032, "f314270659da0ae2efac61fcc80759a16030c29029a3f87f189df6e6b5276a7e"),
        Voice("gaspard", 12_272, "c5cb5656594ca9e71e8c9e4f0d89187a8e6165c77edf6c4d428f1dbbd9d127f7"),
        Voice("liesel", 7_712, "bc1b534f7a786873eb24b7ea804bb4c4c7728950ceba6d1c304fc8da3339dda9"),
        Voice("wolfgang", 8_272, "acb1acd3668dc796020fa626281d8b807ae42dee7b850ed32dc27c4be746d9d2"),
        Voice("ananya", 8_552, "17258d11921a619133c8d53d50e654acef5a157252f53f0e9a73a3e297566a9d"),
        Voice("arjun", 7_912, "78b3c7aed9386117fee2e3e8b70a092f15b0361e1810be99eb79c50ed76a8177"),
        Voice("ginevra", 7_592, "eacefd6d373aac196aec5bf69c2097aaddae5aa8287606c9d6db28cd24f5b385"),
        Voice("lorenzo", 8_272, "0a8f704f181e3479d4976b914fe8164391a1e35ffcb1c4e0760f0396ebbc0f9e"),
        Voice("minjun", 8_072, "ec946424c0ea231a1ccda8e856c1fe34dbc4310a4956457d9940509814a81574"),
        Voice("seoyeon", 7_832, "2ebeae823ccc31144aeee29d7b6d1a9df89f780de87b22d049d8955caa230552"),
        Voice("haoran", 7_392, "ba3b8469ad79657bb7ba0951e3e443eb414436f5668f02d5d020c848bf90a3bd"),
        Voice("meilin", 7_672, "b4c6248da45b6f7dc4317d159ce4a8525bd04c3e040835ec69f58bb0c33e6bef"),
        Voice("leonor", 8_232, "3b3b8f7ade1c4bf36e29bb644b19a20df8a3b4d1b4f38c4eb64f542048580ff3"),
        Voice("thiago", 9_632, "fd6d13dc33420f2d5abfa46a6afbdfb474e005c77d5b1c5e178c73826433b968"),
        Voice("rodrigo", 7_192, "1dd42b6dc716c445a512f9a7d8cdd6cdc9d01d9473dc5f24b7aa4273f69c3752"),
        Voice("ximena", 8_752, "6cf2ea5169d0f01454a5cf33b66214e94c400aff37973524a0a2248ba660e8f3"),
        Voice("chaitanya", 7_152, "c5720baa1afe9e538567cd6eef6d52090937e916401c982908c50e46cab02a36"),
        Voice("sravya", 7_712, "627d3ea6d6af263159de6e9efcca84b8e1b937fed153e2f3864c363c450e4ba0"),
    ];

    static ZonosModelManifest()
    {
        foreach (ZonosModelArtifact artifact in CoreArray)
        {
            ValidateBuiltInArtifact(artifact);
        }

        foreach (ZonosModelArtifact artifact in VoiceArray)
        {
            ValidateBuiltInArtifact(artifact);
        }
    }

    public static IReadOnlyList<ZonosModelArtifact> CoreFiles { get; } = Array.AsReadOnly(CoreArray);

    public static IReadOnlyDictionary<string, ZonosModelArtifact> Voices { get; } = BuildVoiceDictionary();

    public static IReadOnlyList<string> VoiceIds { get; } = Array.AsReadOnly(
        VoiceArray.Select(static artifact => Path.GetFileNameWithoutExtension(artifact.FileName).ToLowerInvariant()).ToArray());

    public static long TotalCoreBytes { get; } = CoreArray.Sum(static file => file.SizeBytes);

    public static long TotalVoiceBytes { get; } = VoiceArray.Sum(static file => file.SizeBytes);

    public static long GrandTotalBytes { get; } = TotalCoreBytes + TotalVoiceBytes;

    public static long TotalBundleBytes => GrandTotalBytes;

    public static ZonosModelArtifact DefaultVoice => GetVoice(DefaultVoiceId);

    public static bool IsAllowedDownloadHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        foreach (string allowedHost in AllowedDownloadHosts)
        {
            if (string.Equals(host, allowedHost, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsAllowedDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || HasUnsafeOriginalUrlText(url))
        {
            return false;
        }

        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && IsAllowedDownloadUri(uri);
    }

    public static bool IsAllowedDownloadUri(Uri? uri)
    {
        if (uri is null
            || !uri.IsAbsoluteUri
            || uri.Fragment.Length > 0
            || HasUnsafeOriginalUrlText(uri.OriginalString))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort)
        {
            return false;
        }

        string host = uri.DnsSafeHost;
        if (string.IsNullOrWhiteSpace(host)
            || host.EndsWith(".", StringComparison.Ordinal)
            || uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            || IPAddress.TryParse(host, out _)
            || !IsAllowedDownloadHost(host))
        {
            return false;
        }

        foreach (char c in host)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c) || c == '%' || c == '\\')
            {
                return false;
            }
        }

        string rawPath = ExtractRawPath(uri);
        if (!IsSafeUrlPath(rawPath, uri.AbsolutePath))
        {
            return false;
        }

        if (string.Equals(host, "huggingface.co", StringComparison.OrdinalIgnoreCase))
        {
            string requiredPrefix = "/" + Repository + "/resolve/" + Revision + "/";
            if (!uri.AbsolutePath.StartsWith(requiredPrefix, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return uri.AbsolutePath.Length > 1;
    }

    public static bool IsSafeRelativePath(string? relativePath) =>
        ZonosPathSafety.IsSafeRelativePath(relativePath);

    internal static bool IsSafeRedirectLocationHeader(string? rawLocation)
    {
        if (string.IsNullOrWhiteSpace(rawLocation) || HasUnsafeOriginalUrlText(rawLocation))
        {
            return false;
        }

        if (rawLocation.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        // Only inspect the path for traversal or separators. Signed CDN
        // redirect query strings legitimately contain percent-encoded slashes
        // and dot segments (for example X-Amz-Credential, Policy, Signature,
        // and response-content-disposition values).
        string rawPath = ExtractRawPath(rawLocation);
        if (!HasSafePathSegment(rawPath))
        {
            return false;
        }

        return true;
    }

    public static bool IsSafeVoiceId(string? voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId))
        {
            return false;
        }

        foreach (char c in voiceId)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        string candidate = voiceId.Trim();
        if (candidate.Length is 0 or > 64)
        {
            return false;
        }

        foreach (char c in candidate)
        {
            bool allowed = (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c == '-';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    public static bool TryValidateArtifact(ZonosModelArtifact? artifact, out string error)
    {
        error = string.Empty;
        if (artifact is null)
        {
            error = "Artifact is null.";
            return false;
        }

        if (!IsSafeRelativePath(artifact.RelativePath))
        {
            error = $"Artifact relative path '{artifact.RelativePath}' is unsafe.";
            return false;
        }

        if (artifact.SizeBytes <= 0)
        {
            error = $"Artifact '{artifact.RelativePath}' must have a positive byte size.";
            return false;
        }

        if (artifact.HasPinnedSha256 && !IsValidSha256(artifact.Sha256))
        {
            error = $"Artifact '{artifact.RelativePath}' has an invalid SHA-256 digest.";
            return false;
        }

        if (!IsAllowedDownloadUrl(artifact.PrimaryUrl))
        {
            error = $"Artifact '{artifact.RelativePath}' has a primary URL outside the allowlist.";
            return false;
        }

        if (artifact.HasFallback && !IsAllowedDownloadUrl(artifact.FallbackUrl))
        {
            error = $"Artifact '{artifact.RelativePath}' has a fallback URL outside the allowlist.";
            return false;
        }

        return true;
    }

    public static ZonosModelArtifact? FindCoreFile(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        string normalized = fileName.Trim().Replace('\\', '/');
        foreach (ZonosModelArtifact file in CoreArray)
        {
            if (string.Equals(file.RelativePath, normalized, StringComparison.OrdinalIgnoreCase)
                || string.Equals(file.FileName, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }
        }

        return null;
    }

    public static ZonosModelArtifact GetCoreFile(string fileName) =>
        FindCoreFile(fileName)
        ?? throw new ArgumentException($"Unknown ZONOS3 core file '{fileName}'.", nameof(fileName));

    public static ZonosModelArtifact? FindVoice(string? voiceId)
    {
        if (!IsSafeVoiceId(voiceId))
        {
            return null;
        }

        string normalized = voiceId!.Trim().ToLowerInvariant();
        return Voices.TryGetValue(normalized, out ZonosModelArtifact? artifact) ? artifact : null;
    }

    public static bool TryGetVoice(
        string? voiceId,
        [NotNullWhen(true)] out ZonosModelArtifact? artifact)
    {
        artifact = FindVoice(voiceId);
        return artifact is not null;
    }

    public static ZonosModelArtifact GetVoice(string voiceId) =>
        FindVoice(voiceId)
        ?? throw new ArgumentException($"Unknown ZONOS3 voice '{voiceId}'.", nameof(voiceId));

    public static string NormalizeVoiceId(string? voiceId)
    {
        if (!IsSafeVoiceId(voiceId))
        {
            return DefaultVoiceId;
        }

        string normalized = voiceId!.Trim().ToLowerInvariant();
        return Voices.ContainsKey(normalized) ? normalized : DefaultVoiceId;
    }

    private static ZonosModelArtifact Voice(string id, long sizeBytes, string sha256)
    {
        string fileName = char.ToUpperInvariant(id[0]) + id[1..] + ".safetensors";
        string relativePath = "voices/" + fileName;
        return new ZonosModelArtifact(
            relativePath,
            VoicesBaseUrl + fileName,
            null,
            sizeBytes,
            sha256);
    }

    private static ReadOnlyDictionary<string, ZonosModelArtifact> BuildVoiceDictionary()
    {
        var map = new Dictionary<string, ZonosModelArtifact>(VoiceArray.Length, StringComparer.OrdinalIgnoreCase);
        foreach (ZonosModelArtifact artifact in VoiceArray)
        {
            map[Path.GetFileNameWithoutExtension(artifact.FileName).ToLowerInvariant()] = artifact;
        }

        return new ReadOnlyDictionary<string, ZonosModelArtifact>(map);
    }

    private static void ValidateBuiltInArtifact(ZonosModelArtifact artifact)
    {
        if (!TryValidateArtifact(artifact, out string error))
        {
            throw new InvalidOperationException("Invalid ZONOS3 manifest: " + error);
        }
    }

    private static bool IsValidSha256(string? sha256)
    {
        if (sha256 is null || sha256.Length != 64)
        {
            return false;
        }

        foreach (char c in sha256)
        {
            bool hex = (c >= '0' && c <= '9')
                || (c >= 'a' && c <= 'f')
                || (c >= 'A' && c <= 'F');
            if (!hex)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSafeUrlPath(string rawPath, string absolutePath)
        => HasSafePathSegment(rawPath) && HasSafePathSegment(absolutePath);

    private static bool HasSafePathSegment(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return true;
        }

        string candidate = path;
        bool converged = false;
        for (int pass = 0; pass < 4; pass++)
        {
            if (HasUnsafeDecodedPathText(candidate, rejectDoubleSlash: true))
            {
                return false;
            }

            string decoded;
            try
            {
                decoded = Uri.UnescapeDataString(candidate);
            }
            catch (UriFormatException)
            {
                return false;
            }

            if (string.Equals(decoded, candidate, StringComparison.Ordinal))
            {
                converged = true;
                break;
            }

            candidate = decoded;
        }

        return converged;
    }

    private static bool HasUnsafeDecodedPathText(string candidate, bool rejectDoubleSlash)
    {
        if (candidate.Contains("..", StringComparison.Ordinal)
            || candidate.Contains('\\', StringComparison.Ordinal)
            || (rejectDoubleSlash && candidate.Contains("//", StringComparison.Ordinal))
            || HasSingleDotSegment(candidate)
            || HasEncodedTraversalOrSeparator(candidate)
            || HasEncodedControlCharacter(candidate))
        {
            return true;
        }

        foreach (char c in candidate)
        {
            if (char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasSingleDotSegment(string value)
    {
        foreach (string segment in value.Split('/'))
        {
            if (string.Equals(segment, ".", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasUnsafeOriginalUrlText(string value)
    {
        foreach (char c in value)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\')
            {
                return true;
            }
        }

        return value.Contains('#', StringComparison.Ordinal)
            || HasEncodedControlCharacter(value);
    }

    private static bool HasEncodedControlCharacter(string value)
    {
        for (int i = 0; i + 2 < value.Length; i++)
        {
            if (value[i] != '%'
                || !TryParseHexDigit(value[i + 1], out int high)
                || !TryParseHexDigit(value[i + 2], out int low))
            {
                continue;
            }

            int decoded = (high << 4) | low;
            if (decoded < 0x20 || decoded == 0x7F)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryParseHexDigit(char c, out int value)
    {
        if (c >= '0' && c <= '9')
        {
            value = c - '0';
            return true;
        }

        if (c >= 'a' && c <= 'f')
        {
            value = c - 'a' + 10;
            return true;
        }

        if (c >= 'A' && c <= 'F')
        {
            value = c - 'A' + 10;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool HasEncodedTraversalOrSeparator(string candidate) =>
        candidate.Contains("%2e", StringComparison.OrdinalIgnoreCase)
            || candidate.Contains("%2f", StringComparison.OrdinalIgnoreCase)
            || candidate.Contains("%5c", StringComparison.OrdinalIgnoreCase)
            || candidate.Contains("%252e", StringComparison.OrdinalIgnoreCase)
            || candidate.Contains("%252f", StringComparison.OrdinalIgnoreCase)
            || candidate.Contains("%255c", StringComparison.OrdinalIgnoreCase);

    private static string ExtractRawPath(Uri uri)
        => ExtractRawPath(uri.OriginalString);

    private static string ExtractRawPath(string rawLocation)
    {
        string original = rawLocation;
        int schemeIndex = original.IndexOf("://", StringComparison.Ordinal);
        if (!HasRfc3986SchemePrefix(original, schemeIndex))
        {
            int queryIndex = original.IndexOfAny(['?', '#']);
            return queryIndex >= 0 ? original[..queryIndex] : original;
        }

        int authorityStart = schemeIndex + 3;
        int pathStart = -1;
        for (int i = authorityStart; i < original.Length; i++)
        {
            char c = original[i];
            if (c == '/')
            {
                pathStart = i;
                break;
            }

            if (c is '?' or '#')
            {
                break;
            }
        }

        if (pathStart < 0)
        {
            return string.Empty;
        }

        int pathEnd = original.Length;
        for (int i = pathStart; i < original.Length; i++)
        {
            if (original[i] is '?' or '#')
            {
                pathEnd = i;
                break;
            }
        }

        return original[pathStart..pathEnd];
    }

    private static bool HasRfc3986SchemePrefix(string value, int schemeIndex)
    {
        if (schemeIndex <= 0)
        {
            return false;
        }

        for (int i = 0; i < schemeIndex; i++)
        {
            char c = value[i];
            if (c is '/' or '?' or '#')
            {
                return false;
            }

            bool valid = i == 0
                ? IsAsciiLetter(c)
                : IsAsciiLetter(c) || (c >= '0' && c <= '9') || c is '+' or '-' or '.';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAsciiLetter(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
}
