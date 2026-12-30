using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Backseat.Core.Contracts;
using Backseat.Speech.Zonos;
using Backseat.Windows.Tests.Audio;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class ZonosModelStoreTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);
    private const long ExpectedTotalCoreBytes = 1_115_681_024;

    [Fact]
    public void Manifest_pins_core_bundle_and_27_preset_voices_on_huggingface()
    {
        Assert.Equal("Zyphra/ZONOS3-Mini", ZonosModelManifest.Repository);
        Assert.Equal(
            "https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/",
            ZonosModelManifest.GgufBaseUrl);
        Assert.Equal(
            "https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/voices/",
            ZonosModelManifest.VoicesBaseUrl);
        Assert.Equal("savannah", ZonosModelManifest.DefaultVoiceId);

        (string RelativePath, long SizeBytes, string Sha256)[] expectedCore =
        [
            (
                "gguf/backbone-ptq.gguf",
                663_150_624L,
                "66fceb6d73a8c30bde80249e4112bb308380ab7f3384fa11c8e4048115e4ceec"),
            (
                "gguf/zac-keep2.gguf",
                452_325_440L,
                "834e5b70b88294afc3c702a478487e0664dcc6b574c16fc6167d72444aabeafd"),
            (
                "gguf/steer.gguf",
                204_960L,
                "6e8e3f86e89a09801ce083b9286f43263ec696acfaff72e25aca537aa9efa90c"),
        ];

        Assert.Equal(expectedCore.Length, ZonosModelManifest.CoreFiles.Count);
        for (int index = 0; index < expectedCore.Length; index++)
        {
            ZonosModelArtifact artifact = ZonosModelManifest.CoreFiles[index];
            Assert.Equal(expectedCore[index].RelativePath, artifact.RelativePath);
            Assert.Equal(expectedCore[index].SizeBytes, artifact.SizeBytes);
            Assert.Equal(expectedCore[index].Sha256, artifact.Sha256);
            Assert.Equal(ZonosModelManifest.GgufBaseUrl + artifact.FileName, artifact.PrimaryUrl);
            Assert.Null(artifact.FallbackUrl);
            Assert.False(artifact.HasFallback);
            Assert.True(artifact.HasPinnedSha256);
            Assert.Equal([artifact.PrimaryUrl], artifact.DownloadUrls);
            Assert.True(ZonosModelManifest.IsAllowedDownloadUrl(artifact.PrimaryUrl));
            Assert.True(ZonosModelManifest.IsSafeRelativePath(artifact.RelativePath));
            Assert.True(ZonosModelManifest.TryValidateArtifact(artifact, out string error));
            Assert.Equal("", error);
        }

        Assert.Equal(ExpectedTotalCoreBytes, ZonosModelManifest.TotalCoreBytes);
        Assert.Equal(3, ZonosModelManifest.CoreFiles.Select(static file => file.Sha256).Distinct().Count());

        Assert.Equal(27, ZonosModelManifest.Voices.Count);
        Assert.Equal(27, ZonosModelManifest.VoiceIds.Count);
        Assert.Equal("savannah", ZonosModelManifest.VoiceIds[0]);
        Assert.True(ZonosModelManifest.TotalVoiceBytes > 200_000);
        Assert.Equal(ZonosModelManifest.TotalCoreBytes + ZonosModelManifest.TotalVoiceBytes, ZonosModelManifest.GrandTotalBytes);
        Assert.InRange(ZonosModelManifest.GrandTotalBytes, 1_115_681_024L, 1_116_200_000L);
        Assert.Equal(ZonosModelManifest.Voices.Values.Sum(static voice => voice.SizeBytes), ZonosModelManifest.TotalVoiceBytes);

        foreach (ZonosModelArtifact voice in ZonosModelManifest.Voices.Values)
        {
            Assert.StartsWith("voices/", voice.RelativePath, StringComparison.Ordinal);
            Assert.EndsWith(".safetensors", voice.FileName, StringComparison.Ordinal);
            Assert.Equal(ZonosModelManifest.VoicesBaseUrl + voice.FileName, voice.PrimaryUrl);
            Assert.InRange(voice.SizeBytes, 1L, 20_000L);
            Assert.True(voice.HasPinnedSha256);
            Assert.Equal(64, voice.Sha256!.Length);
            Assert.True(ZonosModelManifest.IsAllowedDownloadUrl(voice.PrimaryUrl));
            Assert.True(ZonosModelManifest.IsSafeRelativePath(voice.RelativePath));
            Assert.True(ZonosModelManifest.TryValidateArtifact(voice, out string error));
            Assert.Equal("", error);
            Assert.NotNull(ZonosModelManifest.FindVoice(Path.GetFileNameWithoutExtension(voice.FileName)));
        }

        Assert.Same(ZonosModelManifest.DefaultVoice, ZonosModelManifest.GetVoice(" SAVANNAH "));
        Assert.Equal("savannah", ZonosModelManifest.NormalizeVoiceId("unknown"));
        Assert.Null(ZonosModelManifest.FindVoice("../savannah"));
        Assert.Null(ZonosModelManifest.FindVoice("unknown"));
        Assert.Throws<ArgumentException>(() => ZonosModelManifest.GetVoice("unknown"));
        Assert.Throws<ArgumentException>(() => ZonosModelManifest.GetCoreFile("missing.gguf"));
        Assert.Same(ZonosModelManifest.CoreFiles[0], ZonosModelManifest.GetCoreFile("backbone-ptq.gguf"));
    }

    [Theory]
    [InlineData("http://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/backbone-ptq.gguf")]
    [InlineData("https://evil.example/Zyphra/ZONOS3-Mini/resolve/main/gguf/backbone-ptq.gguf")]
    [InlineData("https://huggingface.co.evil.example/Zyphra/ZONOS3-Mini/resolve/main/gguf/backbone-ptq.gguf")]
    [InlineData("https://huggingface.co:8443/Zyphra/ZONOS3-Mini/resolve/main/gguf/backbone-ptq.gguf")]
    [InlineData("https://user:pass@huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/backbone-ptq.gguf")]
    [InlineData("https://127.0.0.1/Zyphra/ZONOS3-Mini/resolve/main/gguf/backbone-ptq.gguf")]
    [InlineData("https://huggingface.co/Zyphra/Other/resolve/main/gguf/backbone-ptq.gguf")]
    [InlineData("https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/../secret")]
    [InlineData("https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/%2e%2e/secret")]
    [InlineData("https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf\\secret")]
    [InlineData("https://cdn-lfs.hf.co/../secret")]
    [InlineData("https://aws.cdn.hf.co/xet-bridge-us/abc/def")]
    [InlineData("https://evil.aws.cdn.hf.co/xet-bridge-us/abc/def")]
    [InlineData("https://us.aws.cdn.hf.co.evil.example/xet-bridge-us/abc/def")]
    [InlineData("https://cdn-lfs.hf.co.evil.example/repos/abc/def")]
    [InlineData("https://evil-xethub.hf.co/abc/def")]
    [InlineData("https://us.aws.cdn.hf.co:8443/xet-bridge-us/abc/def")]
    [InlineData("http://us.aws.cdn.hf.co/xet-bridge-us/abc/def")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/../secret")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/%2e%2e/secret")]
    [InlineData("https://cdn-lfs.hf.co/repos/%25252e%25252e/secret")]
    [InlineData("https://cdn-lfs.hf.co/repos/%25252fsecret")]
    [InlineData("https://cdn-lfs.hf.co/repos/%25255csecret")]
    [InlineData("https://cdn-lfs.hf.co/repos/%2525252e%2525252e/secret")]
    [InlineData("https://cdn-lfs.hf.co/repos/%252525252e%252525252e/secret")]
    [InlineData("https://cdn-lfs.hf.co/repos/foo%00bar")]
    [InlineData("https://cdn-lfs.hf.co/repos/foo%0d%0abar")]
    [InlineData("https://cdn-lfs.hf.co/repos/abc?file=foo%00bar")]
    [InlineData("https://cdn-lfs.hf.co/repos/./secret")]
    [InlineData("https://cdn-lfs.hf.co/repos/.")]
    [InlineData("https://cdn-lfs.hf.co/repos/./")]
    [InlineData("https://cdn-lfs.hf.co/repos/abc#frag")]
    [InlineData("https://cdn-lfs.hf.co/repos/abc#")]
    [InlineData(" https://cdn-lfs.hf.co/repos/abc")]
    [InlineData("https://cdn-lfs.hf.co/repos/abc ")]
    [InlineData("https://cdn-lfs.hf.co/repos/a b/abc")]
    [InlineData("https://cdn-lfs.hf.co/repos/abc\r\nX: y")]
    [InlineData("https://cdn-lfs.hf.co/repos/abc\0def")]
    [InlineData("https://cdn-lfs.hf.co/repos/abc?x=foo\r\nbar")]
    [InlineData("https://cdn-lfs.hf.co/repos/abc?x=foo\0bar")]
    [InlineData("https://foo.hf.space/xet-bridge-us/abc/def")]
    [InlineData("https://cdn-lfs.hf.space/repos/abc/def")]
    [InlineData("https://huggingface.co./Zyphra/ZONOS3-Mini/resolve/main/gguf/backbone-ptq.gguf")]
    [InlineData("ftp://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/backbone-ptq.gguf")]
    [InlineData("")]
    public void Manifest_rejects_non_allowlisted_or_unsafe_download_urls(string url)
    {
        Assert.False(ZonosModelManifest.IsAllowedDownloadUrl(url));
    }

    [Theory]
    [InlineData("https://cdn-lfs.hf.co/repos/abc/def/backbone-ptq.gguf")]
    [InlineData("https://cdn-lfs-us-1.hf.co/repos/abc/def/backbone-ptq.gguf")]
    [InlineData("https://cas-bridge.xethub.hf.co/abc/def")]
    [InlineData("https://transfer.xethub.hf.co/abc/def")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/abc/def")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/abc/def?X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20260101%2Fus-east-1%2Fs3%2Faws4_request&response-content-disposition=inline%3B+filename%3D%22..%2Fbackbone-ptq.gguf%22")]
    [InlineData("https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/backbone-ptq.gguf")]
    [InlineData("https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/voices/Savannah.safetensors")]
    [InlineData("https://cdn-lfs.hf.co/repos/abc/foo%20bar.gguf")]
    public void Manifest_accepts_strict_https_allowlisted_hosts(string url)
    {
        Assert.True(ZonosModelManifest.IsAllowedDownloadUrl(url));
    }

    [Fact]
    public void Manifest_direct_uri_validation_rejects_fragments_whitespace_dot_segments_and_controls()
    {
        Assert.False(ZonosModelManifest.IsAllowedDownloadUri(
            new Uri("https://cdn-lfs.hf.co/repos/abc#frag")));
        Assert.False(ZonosModelManifest.IsAllowedDownloadUri(
            new Uri("https://cdn-lfs.hf.co/repos/./abc")));
        Assert.False(ZonosModelManifest.IsAllowedDownloadUri(
            new Uri("https://cdn-lfs.hf.co/repos/abc?file=foo%00bar")));
        Assert.True(ZonosModelManifest.IsAllowedDownloadUri(
            new Uri("https://cdn-lfs.hf.co/repos/abc/backbone-ptq.gguf?file=foo%20bar.gguf")));
    }

    [Fact]
    public void Manifest_accepts_live_huggingface_xet_cdn_redirect_location_and_signed_query()
    {
        const string liveLocation =
            "https://us.aws.cdn.hf.co/xet-bridge-us/6af1543d87f725ebcea858b9/d17b1b31a4b8231d23c098dd9300247c940da793b61b324ab6f611757ad64769?X-Xet-Cas-Uid=public&xip=o6JVR_kJeNA&user_id=public&response-content-disposition=inline%3B+filename*%3DUTF-8%27%27steer.gguf%3B+filename%3D%22steer.gguf%22%3B&Expires=1798530710&Policy=eyJTdGF0ZW1lbnQiOlt7IlJlc291cmNlIjoiaHR0cHM6Ly91cy5hd3MuY2RuLmhmLmNvL3hldC1icmlkZ2UtdXMvNmFmMTU0M2Q4N2Y3MjVlYmNlYTg1OGI5L2QxN2IxYjMxYTRiODIzMWQyM2MwOThkZDkzMDAyNDdjOTQwZGE3OTNiNjFiMzI0YWI2ZjYxMTc1N2FkNjQ3NjlcXD9YLVhldC1DYXMtVWlkPXB1YmxpYyZ4aXA9bzZKVlJfa0plTkEmdXNlcl9pZD1wdWJsaWMmcmVzcG9uc2UtY29udGVudC1kaXNwb3NpdGlvbj1pbmxpbmUlM0IrZmlsZW5hbWUlMkElM0RVVEYtOCUyNyUyN3N0ZWVyLmdndWYlM0IrZmlsZW5hbWUlM0QlMjJzdGVlci5nZ3VmJTIyJTNCIiwiQ29uZGl0aW9uIjp7IkRhdGVMZXNzVGhhbiI6eyJFcG9jaFRpbWUiOjE3OTg1MzA3MTB9fX1dfQ__&Signature=MEQCIEwtmP-01BqrEu6WbmalV1tMkm8QfANy7EKHgRZrhQx7AiBDJOOBS0uCnf7NoBT8rPqwljaX5igC6XnDQqotP57rxA__&Key-Pair-Id=01KXEF4KZ1B6FV465MAWR4M21F&Hash-Algorithm=SHA256";

        Assert.True(ZonosModelManifest.IsSafeRedirectLocationHeader(liveLocation));
        Assert.True(ZonosModelManifest.IsAllowedDownloadUrl(liveLocation));

        var uri = new Uri(liveLocation);
        Assert.Equal("us.aws.cdn.hf.co", uri.DnsSafeHost);
        Assert.Equal(
            "/xet-bridge-us/6af1543d87f725ebcea858b9/d17b1b31a4b8231d23c098dd9300247c940da793b61b324ab6f611757ad64769",
            uri.AbsolutePath);
        Assert.Contains("response-content-disposition=inline%3B+filename*%3DUTF-8%27%27steer.gguf", uri.Query, StringComparison.Ordinal);
        Assert.Contains("X-Xet-Cas-Uid=public", uri.Query, StringComparison.Ordinal);
        Assert.Contains("Policy=", uri.Query, StringComparison.Ordinal);
        Assert.Contains("Signature=", uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public void Manifest_redirect_header_traversal_checks_apply_to_path_not_signed_query()
    {
        Assert.True(ZonosModelManifest.IsSafeRedirectLocationHeader(
            "https://cdn-lfs.hf.co/repos/abc/backbone-ptq.gguf?X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20260101%2Fus-east-1%2Fs3%2Faws4_request&X-Amz-SignedHeaders=host&response-content-disposition=inline%3B+filename%3D%22..%2Fbackbone-ptq.gguf%22"));
        Assert.True(ZonosModelManifest.IsSafeRedirectLocationHeader(
            "https://us.aws.cdn.hf.co/xet-bridge-us/abc/def?filename=..%2F..%2Fsecret&signature=abc%2Fdef"));
        Assert.True(ZonosModelManifest.IsSafeRedirectLocationHeader(
            "/xet-bridge-us/abc/def?next=https://us.aws.cdn.hf.co/ok"));

        string[] unsafePathLocations =
        [
            "https://us.aws.cdn.hf.co/xet-bridge-us/../secret?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/%2e%2e/secret?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/%252e%252e/secret?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/%25252e%25252e/secret?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/%25252fsecret?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/%25255csecret?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/%2525252e%2525252e/secret?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/foo%00bar?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/foo%0d%0abar?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/a%2fb?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/a//b?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/./other?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/a\\b?filename=ok",
            "https://us.aws.cdn.hf.co/xet-bridge-us/secret#frag",
            " https://us.aws.cdn.hf.co/xet-bridge-us/secret",
            "https://us.aws.cdn.hf.co/xet-bridge-us/secret ",
            "https://us.aws.cdn.hf.co/xet-bridge-us/a b",
            "https://us.aws.cdn.hf.co/xet-bridge-us/secret?x=foo\r\nbar",
            "https://us.aws.cdn.hf.co/xet-bridge-us/secret?x=foo\0bar",
            "//us.aws.cdn.hf.co/xet-bridge-us/secret",
            "/xet-bridge-us/../secret",
            "/xet-bridge-us/%2e%2e/secret?next=https://us.aws.cdn.hf.co/ok",
            "/xet-bridge-us/./other?next=https://us.aws.cdn.hf.co/ok",
            "/xet-bridge-us//other?next=https://us.aws.cdn.hf.co/ok",
            "/xet-bridge-us/%25252e%25252e/secret?next=https://us.aws.cdn.hf.co/ok",
        ];
        foreach (string location in unsafePathLocations)
        {
            Assert.False(ZonosModelManifest.IsSafeRedirectLocationHeader(location), location);
        }
    }

    [Theory]
    [InlineData("../evil.gguf")]
    [InlineData("gguf/../evil.gguf")]
    [InlineData("/absolute.gguf")]
    [InlineData("\\server\\share\\x.gguf")]
    [InlineData("C:\\evil.gguf")]
    [InlineData("gguf/a:b.gguf")]
    [InlineData("voices/a\\b.safetensors")]
    [InlineData("voices//a.safetensors")]
    [InlineData("gguf/./a.gguf")]
    [InlineData("gguf/a\u0001.gguf")]
    [InlineData("gguf/a b.gguf")]
    [InlineData("voices/savannah.")]
    [InlineData("voices/savannah ")]
    [InlineData("voices/savannah. ")]
    [InlineData("gguf/CON")]
    [InlineData("gguf/NUL.gguf")]
    [InlineData("voices/COM1.safetensors")]
    [InlineData("voices/LPT9")]
    [InlineData("voices/prn")]
    [InlineData("voices/aux.txt")]
    [InlineData("voices/com9")]
    [InlineData("voices/LPT1.bin")]
    [InlineData("")]
    [InlineData("   ")]
    public void Manifest_rejects_unsafe_relative_paths(string relativePath)
    {
        Assert.False(ZonosModelManifest.IsSafeRelativePath(relativePath));
        Assert.False(ZonosPathSafety.IsSafeRelativePath(relativePath));
    }

    [Fact]
    public void Manifest_path_resolution_rejects_traversal_and_reparse_escapes()
    {
        using var temp = new TempDirectory();
        Assert.True(ZonosPathSafety.IsSafeRelativePath("gguf/backbone-ptq.gguf"));
        Assert.True(ZonosPathSafety.IsSafeRelativePath("voices/Savannah.safetensors"));
        Assert.True(ZonosPathSafety.TryResolveUnderDirectory(
            temp.Path,
            "voices/Savannah.safetensors",
            out string resolved));
        Assert.Equal(Path.Combine(temp.Path, "voices", "Savannah.safetensors"), resolved);

        Assert.False(ZonosPathSafety.TryResolveUnderDirectory(temp.Path, "../escape.gguf", out _));
        Assert.False(ZonosPathSafety.TryResolveUnderDirectory(temp.Path, "voices/../../escape.gguf", out _));
        Assert.Throws<InvalidOperationException>(
            () => ZonosPathSafety.EnsureSafeModelPath(temp.Path, "../escape.gguf", "test artifact"));
        Assert.Throws<InvalidOperationException>(
            () => ZonosPathSafety.EnsureSafeModelPath(@"\\server\share", "voices/a.safetensors", "test artifact"));

        string allowedUrl = ZonosModelManifest.RepoBaseUrl + "gguf/backbone-ptq.gguf";
        Assert.False(ZonosModelManifest.TryValidateArtifact(
            new ZonosModelArtifact("../evil.gguf", allowedUrl, null, 10, null),
            out string error));
        Assert.Contains("unsafe", error, StringComparison.OrdinalIgnoreCase);

        Assert.False(ZonosModelManifest.TryValidateArtifact(
            new ZonosModelArtifact("gguf/a.gguf", "https://evil.example/a.gguf", null, 10, null),
            out error));
        Assert.Contains("URL", error, StringComparison.OrdinalIgnoreCase);

        Assert.False(ZonosModelManifest.TryValidateArtifact(
            new ZonosModelArtifact("gguf/a.gguf", allowedUrl, null, 0, null),
            out error));
        Assert.Contains("size", error, StringComparison.OrdinalIgnoreCase);

        Assert.False(ZonosModelManifest.TryValidateArtifact(
            new ZonosModelArtifact("gguf/a.gguf", allowedUrl, null, 10, "not-a-sha"),
            out error));
        Assert.Contains("SHA-256", error, StringComparison.OrdinalIgnoreCase);

        Assert.True(ZonosModelManifest.TryValidateArtifact(
            new ZonosModelArtifact("gguf/a.gguf", allowedUrl, null, 10, null),
            out error));
        Assert.Equal("", error);
    }

    [Fact]
    public void Manifest_rejects_all_reserved_windows_device_names_and_trailing_dots()
    {
        string[] reservedNames =
        [
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        ];
        foreach (string name in reservedNames)
        {
            Assert.False(ZonosPathSafety.IsSafeRelativePath($"gguf/{name}"), name);
            Assert.False(ZonosPathSafety.IsSafeRelativePath($"gguf/{name}.gguf"), name);
            Assert.False(ZonosPathSafety.IsSafeRelativePath($"voices/{name.ToLowerInvariant()}.safetensors"), name);
        }

        Assert.False(ZonosPathSafety.IsSafeRelativePath("gguf/backbone."));
        Assert.False(ZonosPathSafety.IsSafeRelativePath("voices/savannah..."));
        Assert.False(ZonosPathSafety.IsSafeRelativePath("voices/savannah "));
        Assert.True(ZonosPathSafety.IsSafeRelativePath("gguf/CONSOLE.gguf"));
        Assert.True(ZonosPathSafety.IsSafeRelativePath("voices/COM10.safetensors"));
    }

    [Fact]
    public void Store_reports_separate_weight_and_binary_readiness()
    {
        using var temp = new TempDirectory();
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        using ZonosModelStore store = ZonosTestFactory.CreateStore(options, manifest);

        Assert.Equal("zonos", store.EngineKey);
        Assert.Equal(options.ModelsDirectory, store.ModelDirectory);
        Assert.Equal(options.ServerExecutablePath, store.ServerExecutablePath);
        Assert.False(store.AreWeightsInstalled);
        Assert.False(store.IsServerBinaryInstalled);
        Assert.False(store.IsReady);
        TtsEngineDownloadStatus initial = store.GetStatus();
        Assert.Equal(TtsEngineDownloadState.NotDownloaded, initial.State);
        Assert.False(initial.CoreFilesPresent);
        Assert.Equal(manifest.TotalBytes, initial.TotalCoreBytes);
        Assert.Equal(manifest.TotalBytes, store.TotalBundleBytes);
        Assert.Equal(manifest.CoreFiles.Sum(static file => file.SizeBytes), store.TotalCoreBytes);
        Assert.Equal(manifest.Voices.Values.Sum(static voice => voice.SizeBytes), store.TotalVoiceBytes);

        ZonosTestFactory.WriteArtifacts(manifest, options.ModelsDirectory);
        Assert.True(store.AreWeightsInstalled);
        Assert.False(store.IsServerBinaryInstalled);
        Assert.False(store.IsReady);
        TtsEngineDownloadStatus weightsOnly = store.GetStatus();
        Assert.Equal(TtsEngineDownloadState.Ready, weightsOnly.State);
        Assert.True(weightsOnly.CoreFilesPresent);
        Assert.Equal(manifest.TotalBytes, weightsOnly.DownloadedBytes);
        Assert.Equal(1.0, weightsOnly.ProgressFraction);
        Assert.Equal(["savannah", "rupert"], weightsOnly.InstalledVoices.ToArray());

        ZonosTestFactory.WriteServerBinary(options);
        Assert.True(store.IsServerBinaryInstalled);
        Assert.True(store.IsReady);

        File.Delete(store.GetVoicePath("rupert"));
        Assert.False(store.AreWeightsInstalled);
        Assert.True(store.IsServerBinaryInstalled);
        Assert.False(store.IsReady);
        Assert.Equal(["savannah"], store.GetStatus().InstalledVoices.ToArray());

        ZonosTestFactory.WriteArtifacts(manifest, options.ModelsDirectory);
        File.Delete(options.ServerExecutablePath);
        Assert.True(store.AreWeightsInstalled);
        Assert.False(store.IsServerBinaryInstalled);
        Assert.False(store.IsReady);
    }

    [Fact]
    public void Store_paths_use_zonos_cache_layout_and_reject_traversal()
    {
        using var temp = new TempDirectory();
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        using ZonosModelStore store = ZonosTestFactory.CreateStore(options, manifest);

        Assert.Equal(
            Path.Combine(options.ModelsDirectory, "gguf", "backbone-ptq.gguf"),
            store.GetCorePath("backbone-ptq.gguf"));
        Assert.Equal(
            Path.Combine(options.ModelsDirectory, "gguf", "zac-keep2.gguf"),
            store.GetCorePath("gguf/zac-keep2.gguf"));
        Assert.Equal(
            Path.Combine(options.ModelsDirectory, "voices", "Savannah.safetensors"),
            store.GetVoicePath("  SAVANNAH  "));
        Assert.Throws<ArgumentException>(() => store.GetCorePath("../escape.gguf"));
        Assert.Throws<ArgumentException>(() => store.GetVoicePath("../escape"));
        Assert.Throws<ArgumentException>(() => store.GetVoicePath("nobody"));
        Assert.Throws<ArgumentException>(() => store.GetVoicePath("   "));

        var defaults = new ZonosServerOptions();
        Assert.EndsWith(
            Path.Combine("models", "zonos3-mini"),
            defaults.ModelsDirectory,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            Path.Combine(defaults.ModelsDirectory, "bin", "zonos3-server.exe"),
            defaults.ServerExecutablePath);
        Assert.Equal(ZonosComputeMode.CpuOnly, defaults.ComputeMode);
        Assert.Equal(TimeSpan.FromMinutes(5), defaults.IdleUnloadTimeout);
        Assert.Equal(TimeSpan.FromSeconds(60), defaults.StartupTimeout);
        Assert.Equal(TimeSpan.FromSeconds(30), defaults.RequestTimeout);

        var customExe = new ZonosServerOptions(
            modelsDirectory: temp.Combine("custom-models"),
            serverExecutablePath: temp.Combine("custom-bin", "zonos.exe"));
        Assert.Equal(Path.GetFullPath(temp.Combine("custom-bin", "zonos.exe")), customExe.ServerExecutablePath);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ZonosServerOptions(maxAudioChunkBytes: 1));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ZonosServerOptions(maxAudioChunkBytes: 3));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ZonosServerOptions(maxTotalResponseBytes: 1));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ZonosServerOptions(startupTimeout: TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ZonosServerOptions(requestTimeout: TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ZonosServerOptions(idleUnloadTimeout: TimeSpan.FromSeconds(-2)));
        Assert.Equal(
            Timeout.InfiniteTimeSpan,
            new ZonosServerOptions(idleUnloadTimeout: Timeout.InfiniteTimeSpan).IdleUnloadTimeout);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_downloads_atomically_verifies_sha256_and_reports_progress()
    {
        using var temp = new TempDirectory();
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        var handler = new ZonosAsyncHttpMessageHandler((request, _) =>
        {
            string url = request.RequestUri!.ToString();
            return Task.FromResult(manifest.UrlContent.TryGetValue(url, out byte[]? content)
                ? StubHttpMessageHandler.Bytes(content)
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        var logger = new TestListLogger();
        using ZonosModelStore store = ZonosTestFactory.CreateStore(options, manifest, handler, logger);
        var recorder = new ZonosProgressRecorder();

        TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync(recorder);

        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.True(status.CoreFilesPresent);
        Assert.Equal(manifest.TotalBytes, status.DownloadedBytes);
        Assert.Equal(manifest.TotalBytes, status.TotalCoreBytes);
        Assert.Equal(1.0, status.ProgressFraction);
        Assert.Equal(["savannah", "rupert"], status.InstalledVoices.ToArray());
        Assert.Equal("", status.ErrorMessage);

        List<string> expectedUrls = manifest.CoreFiles
            .Select(static file => file.PrimaryUrl)
            .Concat(manifest.Voices.Values.Select(static voice => voice.PrimaryUrl))
            .ToList();
        Assert.Equal(expectedUrls, handler.Requests.Select(static request => request.RequestUri.ToString()).ToList());
        Assert.All(handler.Requests, static request => Assert.Equal(HttpMethod.Get, request.Method));

        foreach (KeyValuePair<string, byte[]> pair in manifest.ContentByRelativePath)
        {
            string path = ZonosPathSafety.EnsureSafeModelPath(options.ModelsDirectory, pair.Key, "test file");
            Assert.Equal(pair.Value, File.ReadAllBytes(path));
        }

        Assert.Empty(Directory.GetFiles(options.ModelsDirectory, "*.part", SearchOption.AllDirectories));
        List<double> progress = recorder.Snapshot();
        Assert.True(progress.Count >= 3, "Expected aggregate download progress updates.");
        Assert.All(progress, static value => Assert.InRange(value, 0.0, 1.0));
        for (int index = 1; index < progress.Count; index++)
        {
            Assert.True(progress[index] > progress[index - 1], "Progress must be strictly monotonic.");
        }

        Assert.Contains(progress, static value => value > 0.0 && value < 1.0);
        Assert.Equal(1.0, progress[^1]);
        Assert.True(logger.HasEntry(LogLevel.Information, "Downloaded ZONOS3 backbone-ptq.gguf"));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_cached_verified_files_skip_http()
    {
        using var temp = new TempDirectory();
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        ZonosTestFactory.WriteArtifacts(manifest, options.ModelsDirectory);
        var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using ZonosModelStore store = ZonosTestFactory.CreateStore(options, manifest, handler);
        var recorder = new ZonosProgressRecorder();

        TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync(recorder);

        Assert.Empty(handler.Requests);
        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.True(status.CoreFilesPresent);
        Assert.Equal(manifest.TotalBytes, status.DownloadedBytes);
        Assert.Equal(1.0, status.ProgressFraction);
        Assert.Equal([1.0], recorder.Snapshot());
        Assert.Empty(Directory.GetFiles(options.ModelsDirectory, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_sha256_mismatch_fails_closed_and_deletes_part()
    {
        using var temp = new TempDirectory();
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        string firstUrl = manifest.CoreFiles[0].PrimaryUrl;
        byte[] corrupt = (byte[])manifest.ContentByRelativePath[manifest.CoreFiles[0].RelativePath].Clone();
        corrupt[^1] ^= 0xFF;
        var handler = new ZonosAsyncHttpMessageHandler((request, _) =>
        {
            string url = request.RequestUri!.ToString();
            return Task.FromResult(url == firstUrl
                ? StubHttpMessageHandler.Bytes(corrupt)
                : StubHttpMessageHandler.Bytes(manifest.UrlContent[url]));
        });
        var logger = new TestListLogger();
        using ZonosModelStore store = ZonosTestFactory.CreateStore(options, manifest, handler, logger);

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(
            () => store.EnsureCoreModelsAsync());

        Assert.Contains("SHA256 mismatch", error.Message, StringComparison.Ordinal);
        Assert.Contains(manifest.CoreFiles[0].Sha256!, error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(store.GetCorePath("backbone-ptq.gguf")));
        Assert.Empty(Directory.GetFiles(options.ModelsDirectory, "*.part", SearchOption.AllDirectories));
        Assert.Single(handler.Requests);
        TtsEngineDownloadStatus status = store.GetStatus();
        Assert.Equal(TtsEngineDownloadState.Error, status.State);
        Assert.False(status.CoreFilesPresent);
        Assert.Contains("SHA256 mismatch", status.ErrorMessage, StringComparison.Ordinal);
        Assert.True(logger.HasEntry(LogLevel.Error, "Failed to ensure ZONOS3-Mini models"));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_rejects_oversized_and_short_streams()
    {
        using var temp = new TempDirectory();
        byte[] expected = ZonosSyntheticManifest.MakePayload(64, 7);
        byte[] oversized = ZonosSyntheticManifest.MakePayload(96, 7);
        byte[] shorter = ZonosSyntheticManifest.MakePayload(32, 7);
        string relative = "gguf/backbone-ptq.gguf";
        string url = ZonosSyntheticManifest.BaseUrl + relative;
        var artifact = new ZonosModelArtifact(
            relative,
            url,
            null,
            expected.Length,
            ZonosSyntheticManifest.Sha256Hex(expected));

        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp, "oversized");
        using (var handler = new ZonosAsyncHttpMessageHandler(
                   (_, _) => Task.FromResult(StubHttpMessageHandler.Bytes(oversized))))
        using (var store = new ZonosModelStore(
                   options,
                   [artifact],
                   new Dictionary<string, ZonosModelArtifact>(),
                   handler))
        {
            InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.EnsureCoreModelsAsync());
            Assert.Contains("expected", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("size", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(store.GetCorePath("backbone-ptq.gguf")));
            Assert.Empty(Directory.GetFiles(options.ModelsDirectory, "*.part", SearchOption.AllDirectories));
            Assert.Equal(TtsEngineDownloadState.Error, store.GetStatus().State);
        }

        ZonosServerOptions shortOptions = ZonosTestFactory.CreateOptions(temp, "short");
        using (var handler = new ZonosAsyncHttpMessageHandler(
                   (_, _) => Task.FromResult(StubHttpMessageHandler.Bytes(shorter))))
        using (var store = new ZonosModelStore(
                   shortOptions,
                   [artifact],
                   new Dictionary<string, ZonosModelArtifact>(),
                   handler))
        {
            InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.EnsureCoreModelsAsync());
            Assert.Contains("size mismatch", error.Message, StringComparison.Ordinal);
            Assert.Contains("expected 64 bytes, got 32", error.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(store.GetCorePath("backbone-ptq.gguf")));
            Assert.Empty(Directory.GetFiles(shortOptions.ModelsDirectory, "*.part", SearchOption.AllDirectories));
        }
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_cancellation_and_cancel_active_clean_part()
    {
        using var temp = new TempDirectory();
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        using var handler = new HangingDownloadHandler();
        using ZonosModelStore store = ZonosTestFactory.CreateStore(options, manifest, handler);
        using var cts = new CancellationTokenSource();

        Task<TtsEngineDownloadStatus> download = store.EnsureCoreModelsAsync(ct: cts.Token);
        await handler.Started.WaitAsync(SlowCiTimeout);
        Assert.NotEmpty(Directory.GetFiles(options.ModelsDirectory, "*.part", SearchOption.AllDirectories));
        Assert.False(File.Exists(store.GetCorePath("backbone-ptq.gguf")));

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => download.WaitAsync(SlowCiTimeout));
        Assert.False(File.Exists(store.GetCorePath("backbone-ptq.gguf")));
        Assert.Empty(Directory.GetFiles(options.ModelsDirectory, "*.part", SearchOption.AllDirectories));
        Assert.Equal(TtsEngineDownloadState.NotDownloaded, store.GetStatus().State);

        ZonosServerOptions cancelOptions = ZonosTestFactory.CreateOptions(temp, "cancel-active");
        using var secondHandler = new HangingDownloadHandler();
        using ZonosModelStore secondStore = ZonosTestFactory.CreateStore(cancelOptions, manifest, secondHandler);
        Task<TtsEngineDownloadStatus> secondDownload = secondStore.EnsureCoreModelsAsync();
        await secondHandler.Started.WaitAsync(SlowCiTimeout);
        Assert.NotEmpty(Directory.GetFiles(cancelOptions.ModelsDirectory, "*.part", SearchOption.AllDirectories));

        secondStore.CancelActiveDownload();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => secondDownload.WaitAsync(SlowCiTimeout));
        Assert.Empty(Directory.GetFiles(cancelOptions.ModelsDirectory, "*.part", SearchOption.AllDirectories));
        Assert.False(File.Exists(secondStore.GetCorePath("backbone-ptq.gguf")));
        Assert.Equal(TtsEngineDownloadState.NotDownloaded, secondStore.GetStatus().State);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_unpinned_hash_installs_without_sha_check()
    {
        using var temp = new TempDirectory();
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault(pinHashes: false);
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        var handler = new ZonosAsyncHttpMessageHandler((request, _) =>
        {
            string url = request.RequestUri!.ToString();
            return Task.FromResult(manifest.UrlContent.TryGetValue(url, out byte[]? content)
                ? StubHttpMessageHandler.Bytes(content)
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using ZonosModelStore store = ZonosTestFactory.CreateStore(options, manifest, handler);

        TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync();

        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.All(manifest.CoreFiles, static file => Assert.False(file.HasPinnedSha256));
        Assert.All(manifest.Voices.Values, static voice => Assert.False(voice.HasPinnedSha256));
        foreach (KeyValuePair<string, byte[]> pair in manifest.ContentByRelativePath)
        {
            string path = ZonosPathSafety.EnsureSafeModelPath(options.ModelsDirectory, pair.Key, "test file");
            Assert.Equal(pair.Value, File.ReadAllBytes(path));
        }

        Assert.Equal(manifest.CoreFiles.Count + manifest.Voices.Count, handler.Requests.Count);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_follows_allowlisted_cdn_redirect_and_rejects_bad_redirects()
    {
        using var temp = new TempDirectory();
        byte[] content = ZonosSyntheticManifest.MakePayload(128, 4);
        string relative = "gguf/backbone-ptq.gguf";
        string primaryUrl = ZonosSyntheticManifest.BaseUrl + relative;
        const string cdnUrl = "https://cdn-lfs.hf.co/repos/abc/backbone-ptq.gguf";
        var artifact = new ZonosModelArtifact(
            relative,
            primaryUrl,
            null,
            content.Length,
            ZonosSyntheticManifest.Sha256Hex(content));

        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp, "redirect-ok");
        var handler = new ZonosAsyncHttpMessageHandler((request, _) =>
        {
            string url = request.RequestUri!.ToString();
            if (url == primaryUrl)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(cdnUrl);
                return Task.FromResult(redirect);
            }

            if (url == cdnUrl)
            {
                return Task.FromResult(StubHttpMessageHandler.Bytes(content));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using (var store = new ZonosModelStore(
                   options,
                   [artifact],
                   new Dictionary<string, ZonosModelArtifact>(),
                   handler))
        {
            TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync();
            Assert.Equal(TtsEngineDownloadState.Ready, status.State);
            Assert.Equal(content, File.ReadAllBytes(store.GetCorePath("backbone-ptq.gguf")));
            Assert.Equal([primaryUrl, cdnUrl], handler.Requests.Select(static request => request.RequestUri.ToString()).ToArray());
            Assert.Empty(Directory.GetFiles(options.ModelsDirectory, "*.part", SearchOption.AllDirectories));
        }

        ZonosServerOptions badOptions = ZonosTestFactory.CreateOptions(temp, "redirect-bad");
        var badHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://evil.example/backbone-ptq.gguf");
            return Task.FromResult(redirect);
        });
        using (var store = new ZonosModelStore(
                   badOptions,
                   [artifact],
                   new Dictionary<string, ZonosModelArtifact>(),
                   badHandler))
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => store.EnsureCoreModelsAsync());
            Assert.Contains("redirect", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(store.GetCorePath("backbone-ptq.gguf")));
            Assert.Empty(Directory.GetFiles(badOptions.ModelsDirectory, "*.part", SearchOption.AllDirectories));
            Assert.Single(badHandler.Requests);
        }

        ZonosServerOptions autoOptions = ZonosTestFactory.CreateOptions(temp, "auto-redirect");
        var autoHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
        {
            HttpResponseMessage response = StubHttpMessageHandler.Bytes(content);
            response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, new Uri(cdnUrl));
            return Task.FromResult(response);
        });
        using (var store = new ZonosModelStore(
                   autoOptions,
                   [artifact],
                   new Dictionary<string, ZonosModelArtifact>(),
                   autoHandler))
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => store.EnsureCoreModelsAsync());
            Assert.Contains("Automatic redirects", error.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(store.GetCorePath("backbone-ptq.gguf")));
        }
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_follows_live_hf_xet_cdn_redirect_and_preserves_signed_query()
    {
        using var temp = new TempDirectory();
        byte[] content = ZonosSyntheticManifest.MakePayload(128, 4);
        string relative = "gguf/backbone-ptq.gguf";
        string primaryUrl = ZonosSyntheticManifest.BaseUrl + relative;
        const string liveCdnLocation =
            "https://us.aws.cdn.hf.co/xet-bridge-us/6af1543d87f725ebcea858b9/d17b1b31a4b8231d23c098dd9300247c940da793b61b324ab6f611757ad64769?X-Xet-Cas-Uid=public&xip=o6JVR_kJeNA&user_id=public&response-content-disposition=inline%3B+filename*%3DUTF-8%27%27steer.gguf%3B+filename%3D%22steer.gguf%22%3B&Expires=1798530710&Policy=eyJTdGF0ZW1lbnQiOlt7IlJlc291cmNlIjoiaHR0cHM6Ly91cy5hd3MuY2RuLmhmLmNvL3hldC1icmlkZ2UtdXMvNmFmMTU0M2Q4N2Y3MjVlYmNlYTg1OGI5L2QxN2IxYjMxYTRiODIzMWQyM2MwOThkZDkzMDAyNDdjOTQwZGE3OTNiNjFiMzI0YWI2ZjYxMTc1N2FkNjQ3NjlcXD9YLVhldC1DYXMtVWlkPXB1YmxpYyZ4aXA9bzZKVlJfa0plTkEmdXNlcl9pZD1wdWJsaWMmcmVzcG9uc2UtY29udGVudC1kaXNwb3NpdGlvbj1pbmxpbmUlM0IrZmlsZW5hbWUlMkElM0RVVEYtOCUyNyUyN3N0ZWVyLmdndWYlM0IrZmlsZW5hbWUlM0QlMjJzdGVlci5nZ3VmJTIyJTNCIiwiQ29uZGl0aW9uIjp7IkRhdGVMZXNzVGhhbiI6eyJFcG9jaFRpbWUiOjE3OTg1MzA3MTB9fX1dfQ__&Signature=MEQCIEwtmP-01BqrEu6WbmalV1tMkm8QfANy7EKHgRZrhQx7AiBDJOOBS0uCnf7NoBT8rPqwljaX5igC6XnDQqotP57rxA__&Key-Pair-Id=01KXEF4KZ1B6FV465MAWR4M21F&Hash-Algorithm=SHA256";
        var artifact = new ZonosModelArtifact(
            relative,
            primaryUrl,
            null,
            content.Length,
            ZonosSyntheticManifest.Sha256Hex(content));

        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp, "live-redirect-shape");
        string expectedCdnUrl = new Uri(liveCdnLocation).AbsoluteUri;
        var handler = new ZonosAsyncHttpMessageHandler((request, _) =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url == primaryUrl)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.TryAddWithoutValidation("Location", liveCdnLocation);
                return Task.FromResult(redirect);
            }

            if (url == expectedCdnUrl)
            {
                return Task.FromResult(StubHttpMessageHandler.Bytes(content));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using (var store = new ZonosModelStore(
                   options,
                   [artifact],
                   new Dictionary<string, ZonosModelArtifact>(),
                   handler))
        {
            TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync();
            Assert.Equal(TtsEngineDownloadState.Ready, status.State);
            Assert.Equal(content, File.ReadAllBytes(store.GetCorePath("backbone-ptq.gguf")));
            Assert.Empty(Directory.GetFiles(options.ModelsDirectory, "*.part", SearchOption.AllDirectories));
        }

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(primaryUrl, handler.Requests[0].RequestUri.ToString());
        Uri cdnRequest = handler.Requests[1].RequestUri;
        Assert.Equal("us.aws.cdn.hf.co", cdnRequest.DnsSafeHost);
        Assert.Equal(
            "/xet-bridge-us/6af1543d87f725ebcea858b9/d17b1b31a4b8231d23c098dd9300247c940da793b61b324ab6f611757ad64769",
            cdnRequest.AbsolutePath);
        Assert.Contains("response-content-disposition=inline%3B+filename*%3DUTF-8%27%27steer.gguf", cdnRequest.Query, StringComparison.Ordinal);
        Assert.Contains("X-Xet-Cas-Uid=public", cdnRequest.Query, StringComparison.Ordinal);
        Assert.Contains("Policy=", cdnRequest.Query, StringComparison.Ordinal);
        Assert.Contains("Signature=", cdnRequest.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_allows_signed_redirect_query_with_encoded_slashes_and_dots()
    {
        using var temp = new TempDirectory();
        byte[] content = ZonosSyntheticManifest.MakePayload(128, 4);
        string relative = "gguf/backbone-ptq.gguf";
        string primaryUrl = ZonosSyntheticManifest.BaseUrl + relative;
        const string signedCdnLocation =
            "https://cdn-lfs.hf.co/repos/abc/backbone-ptq.gguf?X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20260101%2Fus-east-1%2Fs3%2Faws4_request&X-Amz-SignedHeaders=host&response-content-disposition=inline%3B+filename%3D%22..%2Fbackbone-ptq.gguf%22&X-Amz-Signature=0123456789abcdef";
        var artifact = new ZonosModelArtifact(
            relative,
            primaryUrl,
            null,
            content.Length,
            ZonosSyntheticManifest.Sha256Hex(content));

        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp, "signed-query-redirect");
        string expectedCdnUrl = new Uri(signedCdnLocation).AbsoluteUri;
        var handler = new ZonosAsyncHttpMessageHandler((request, _) =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url == primaryUrl)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.TryAddWithoutValidation("Location", signedCdnLocation);
                return Task.FromResult(redirect);
            }

            if (url == expectedCdnUrl)
            {
                return Task.FromResult(StubHttpMessageHandler.Bytes(content));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using var store = new ZonosModelStore(
            options,
            [artifact],
            new Dictionary<string, ZonosModelArtifact>(),
            handler);

        TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync();

        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.Equal(content, File.ReadAllBytes(store.GetCorePath("backbone-ptq.gguf")));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20260101", handler.Requests[1].RequestUri.Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://evil.example/backbone-ptq.gguf")]
    [InlineData("https://evil.aws.cdn.hf.co/xet-bridge-us/abc/def")]
    [InlineData("https://us.aws.cdn.hf.co.evil.example/xet-bridge-us/abc/def")]
    [InlineData("https://cdn-lfs.hf.co.evil.example/repos/abc/def")]
    [InlineData("https://aws.cdn.hf.co/xet-bridge-us/abc/def")]
    [InlineData("http://us.aws.cdn.hf.co/xet-bridge-us/abc/def")]
    [InlineData("https://us.aws.cdn.hf.co:8443/xet-bridge-us/abc/def")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/../secret")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/%2e%2e/secret")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/%25252e%25252e/secret")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/%2525252e%2525252e/secret")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/foo%00bar")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/foo%0d%0abar")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/./other")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/secret#frag")]
    [InlineData("https://us.aws.cdn.hf.co/xet-bridge-us/a b")]
    [InlineData("https://foo.hf.space/xet-bridge-us/secret")]
    [InlineData("/xet-bridge-us/%2e%2e/secret?next=https://us.aws.cdn.hf.co/ok")]
    [InlineData("/xet-bridge-us/./other?next=https://us.aws.cdn.hf.co/ok")]
    [InlineData("/xet-bridge-us//other?next=https://us.aws.cdn.hf.co/ok")]
    public async Task EnsureCoreModelsAsync_rejects_malicious_redirect_hosts_downgrade_and_path_traversal(string badLocation)
    {
        using var temp = new TempDirectory();
        byte[] content = ZonosSyntheticManifest.MakePayload(64, 5);
        string relative = "gguf/backbone-ptq.gguf";
        string primaryUrl = ZonosSyntheticManifest.BaseUrl + relative;
        var artifact = new ZonosModelArtifact(
            relative,
            primaryUrl,
            null,
            content.Length,
            ZonosSyntheticManifest.Sha256Hex(content));
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp, "bad-redirect");
        var handler = new ZonosAsyncHttpMessageHandler((_, _) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.TryAddWithoutValidation("Location", badLocation);
            return Task.FromResult(redirect);
        });
        using var store = new ZonosModelStore(
            options,
            [artifact],
            new Dictionary<string, ZonosModelArtifact>(),
            handler);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.EnsureCoreModelsAsync());

        Assert.Contains("redirect", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(handler.Requests);
        Assert.False(File.Exists(store.GetCorePath("backbone-ptq.gguf")));
        Assert.Empty(Directory.GetFiles(options.ModelsDirectory, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_rejects_multiple_redirect_location_headers()
    {
        using var temp = new TempDirectory();
        byte[] content = ZonosSyntheticManifest.MakePayload(128, 4);
        string relative = "gguf/backbone-ptq.gguf";
        string primaryUrl = ZonosSyntheticManifest.BaseUrl + relative;
        const string firstLocation = "https://cdn-lfs.hf.co/repos/abc/first.gguf";
        const string secondLocation = "https://cdn-lfs.hf.co/repos/abc/second.gguf";
        var artifact = new ZonosModelArtifact(
            relative,
            primaryUrl,
            null,
            content.Length,
            ZonosSyntheticManifest.Sha256Hex(content));
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp, "duplicate-location");
        var handler = new ZonosAsyncHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.AbsoluteUri == primaryUrl)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.TryAddWithoutValidation("Location", firstLocation);
                redirect.Headers.TryAddWithoutValidation("Location", secondLocation);
                return Task.FromResult(redirect);
            }

            return Task.FromResult(StubHttpMessageHandler.Bytes(content));
        });
        using var store = new ZonosModelStore(
            options,
            [artifact],
            new Dictionary<string, ZonosModelArtifact>(),
            handler);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.EnsureCoreModelsAsync());

        Assert.Contains("multiple", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Location", error.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
        Assert.False(File.Exists(store.GetCorePath("backbone-ptq.gguf")));
        Assert.Empty(Directory.GetFiles(options.ModelsDirectory, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EnsureVoiceAsync_downloads_single_voice_and_rejects_unsafe_or_unknown_ids()
    {
        using var temp = new TempDirectory();
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        var handler = new ZonosAsyncHttpMessageHandler((request, _) =>
        {
            string url = request.RequestUri!.ToString();
            return Task.FromResult(manifest.UrlContent.TryGetValue(url, out byte[]? content)
                ? StubHttpMessageHandler.Bytes(content)
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using ZonosModelStore store = ZonosTestFactory.CreateStore(options, manifest, handler);
        var recorder = new ZonosProgressRecorder();

        string path = await store.EnsureVoiceAsync("  SAVANNAH  ", recorder);

        Assert.Equal(Path.Combine(options.ModelsDirectory, "voices", "Savannah.safetensors"), path);
        Assert.Equal(
            manifest.ContentByRelativePath["voices/Savannah.safetensors"],
            File.ReadAllBytes(path));
        Assert.Single(handler.Requests);
        Assert.Equal(manifest.Voices["savannah"].PrimaryUrl, handler.Requests[0].RequestUri.ToString());
        Assert.All(recorder.Snapshot(), static value => Assert.InRange(value, 0.0, 1.0));
        Assert.Equal(1.0, recorder.Snapshot()[^1]);
        Assert.Empty(Directory.GetFiles(options.ModelsDirectory, "*.part", SearchOption.AllDirectories));

        TtsEngineDownloadStatus status = store.GetStatus();
        Assert.Equal(TtsEngineDownloadState.NotDownloaded, status.State);
        Assert.False(status.CoreFilesPresent);
        Assert.Equal(["savannah"], status.InstalledVoices.ToArray());
        Assert.False(File.Exists(store.GetCorePath("backbone-ptq.gguf")));

        await Assert.ThrowsAsync<ArgumentException>(() => store.EnsureVoiceAsync("../escape"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.EnsureVoiceAsync("nobody"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.EnsureVoiceAsync("   "));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_sweeps_stale_parts_and_keeps_recent_ones()
    {
        using var temp = new TempDirectory();
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        Directory.CreateDirectory(options.ModelsDirectory);
        string stale = Path.Combine(options.ModelsDirectory, $"backbone.{Guid.NewGuid():N}.part");
        string recent = Path.Combine(options.ModelsDirectory, $"backbone.{Guid.NewGuid():N}.part");
        File.WriteAllBytes(stale, [1, 2, 3]);
        File.WriteAllBytes(recent, [1, 2, 3]);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddMinutes(-11));
        File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddMinutes(-1));
        var handler = new ZonosAsyncHttpMessageHandler((request, _) =>
        {
            string url = request.RequestUri!.ToString();
            return Task.FromResult(manifest.UrlContent.TryGetValue(url, out byte[]? content)
                ? StubHttpMessageHandler.Bytes(content)
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using ZonosModelStore store = ZonosTestFactory.CreateStore(options, manifest, handler);

        TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync();

        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void ServerOptions_rejects_ads_colons_relative_paths_unc_and_device_prefixes()
    {
        string[] invalidDirectories =
        [
            "relative\\models",
            ".\\models",
            "..\\models",
            @"\\server\share\models",
            "//server/share/models",
            @"\/server\share\models",
            @"/\server\share\models",
            @"\\?\C:\models",
            @"\\.\C:\models",
            "//?/C:/models",
            "//./C:/models",
            @"C:\models\foo:ads",
            @"C:\models\foo:bar",
        ];
        foreach (string directory in invalidDirectories)
        {
            ArgumentException error = Assert.Throws<ArgumentException>(
                () => new ZonosServerOptions(modelsDirectory: directory));
            Assert.Contains("fully qualified local drive path", error.Message, StringComparison.Ordinal);
        }

        string[] invalidExecutables =
        [
            "bin\\zonos3-server.exe",
            @".\bin\zonos3-server.exe",
            @"\\server\share\bin\zonos3-server.exe",
            "//server/share/bin/zonos3-server.exe",
            @"\\?\C:\models\bin\zonos3-server.exe",
            @"\\.\C:\models\bin\zonos3-server.exe",
            @"C:\models\foo:ads\zonos3-server.exe",
            @"C:\models\bin\zonos3-server.exe:ads",
        ];
        foreach (string executable in invalidExecutables)
        {
            ArgumentException error = Assert.Throws<ArgumentException>(
                () => new ZonosServerOptions(
                    modelsDirectory: @"C:\models\zonos3-mini",
                    serverExecutablePath: executable));
            Assert.Contains("fully qualified local drive path", error.Message, StringComparison.Ordinal);
        }

        var valid = new ZonosServerOptions(
            modelsDirectory: @"C:\models\zonos3-mini",
            serverExecutablePath: @"C:\models\zonos3-mini\bin\zonos3-server.exe");
        Assert.Equal(@"C:\models\zonos3-mini", valid.ModelsDirectory);
        Assert.Equal(@"C:\models\zonos3-mini\bin\zonos3-server.exe", valid.ServerExecutablePath);
    }

    [Fact]
    public async Task Download_connect_callback_rejects_non_public_and_mixed_dns_answers()
    {
        string[] disallowedIps =
        [
            "127.0.0.1",
            "127.10.20.30",
            "::1",
            "10.0.0.5",
            "172.16.5.1",
            "192.168.1.10",
            "169.254.169.254",
            "fe80::1",
            "100.64.0.1",
            "fc00::1",
            "fd12:3456::1",
            "::ffff:127.0.0.1",
            "::ffff:8.8.8.8",
            "224.0.0.1",
            "ff02::1",
            "0.0.0.0",
            "255.255.255.255",
            "2001:db8::1",
            "192.0.2.1",
            "198.51.100.1",
            "203.0.113.1",
            "198.18.0.1",
        ];
        foreach (string ip in disallowedIps)
        {
            Assert.True(
                ZonosModelStore.IsDisallowedDownloadIpAddress(IPAddress.Parse(ip)),
                $"Expected {ip} to be rejected as a non-public address.");
        }

        string[] allowedIps =
        [
            "8.8.8.8",
            "1.1.1.1",
            "172.32.0.1",
            "2606:4700:4700::1111",
        ];
        foreach (string ip in allowedIps)
        {
            Assert.False(
                ZonosModelStore.IsDisallowedDownloadIpAddress(IPAddress.Parse(ip)),
                $"Expected {ip} to be accepted as a public address.");
        }

        foreach (string ip in disallowedIps)
        {
            await Assert.ThrowsAsync<HttpRequestException>(
                async () => await ZonosModelStore.ConnectAsync(
                    new DnsEndPoint("huggingface.co", 443),
                    ResolveTo(ip),
                    CancellationToken.None));
        }

        await Assert.ThrowsAsync<HttpRequestException>(
            async () => await ZonosModelStore.ConnectAsync(
                new DnsEndPoint("huggingface.co", 443),
                (_, _) => ValueTask.FromResult(Array.Empty<IPAddress>()),
                CancellationToken.None));
        await Assert.ThrowsAsync<HttpRequestException>(
            async () => await ZonosModelStore.ConnectAsync(
                new DnsEndPoint("huggingface.co", 443),
                ResolveTo("8.8.8.8", "10.0.0.1"),
                CancellationToken.None));
        await Assert.ThrowsAsync<HttpRequestException>(
            async () => await ZonosModelStore.ConnectAsync(
                new DnsEndPoint("huggingface.co", 443),
                ResolveTo("8.8.8.8", "2001:db8::1"),
                CancellationToken.None));

        using SocketsHttpHandler handler = ZonosModelStore.CreateDownloadHandler(ResolveTo("8.8.8.8"));
        Assert.NotNull(handler.ConnectCallback);
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
        Assert.False(handler.UseCookies);

        using HttpClient callbackClient = new(
            ZonosModelStore.CreateDownloadHandler(ResolveTo("8.8.8.8", "10.0.0.1")),
            disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(5),
        };
        HttpRequestException callbackError = await Assert.ThrowsAsync<HttpRequestException>(
            () => callbackClient.GetAsync(new Uri("https://huggingface.co/")));
        Assert.Contains("public network address", callbackError.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_rejects_redirect_loops_double_encoding_and_raw_dot_segments()
    {
        byte[] payload = ZonosSyntheticManifest.MakePayload(32, 9);
        string relative = "gguf/backbone-ptq.gguf";
        string primaryUrl = ZonosSyntheticManifest.BaseUrl + relative;
        var artifact = new ZonosModelArtifact(
            relative,
            primaryUrl,
            null,
            payload.Length,
            ZonosSyntheticManifest.Sha256Hex(payload));

        using var temp = new TempDirectory();
        ZonosServerOptions loopOptions = ZonosTestFactory.CreateOptions(temp, "redirect-loop");
        var loopHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri(
                "https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/loop.gguf");
            return Task.FromResult(redirect);
        });
        using (var store = new ZonosModelStore(
                   loopOptions,
                   [artifact],
                   new Dictionary<string, ZonosModelArtifact>(),
                   loopHandler))
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => store.EnsureCoreModelsAsync());
            Assert.Contains("too many redirects", error.Message, StringComparison.Ordinal);
            Assert.Equal(ZonosModelManifest.MaxRedirects + 1, loopHandler.Requests.Count);
        }

        string[] unsafeRawLocations =
        [
            "https://cdn-lfs.hf.co/repos/%252e%252e/secret",
            "https://cdn-lfs.hf.co/repos/%252f%252fsecret",
            "https://cdn-lfs.hf.co/repos/%255csecret",
            "https://cdn-lfs.hf.co/repos/../secret",
            "https://cdn-lfs.hf.co/repos/%2e%2e/secret",
            "//cdn-lfs.hf.co/repos/secret",
            @"https:\\cdn-lfs.hf.co\repos\secret",
        ];
        int index = 0;
        foreach (string rawLocation in unsafeRawLocations)
        {
            index++;
            ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp, $"redirect-raw-{index}");
            var handler = new ZonosAsyncHttpMessageHandler((_, _) =>
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.TryAddWithoutValidation("Location", rawLocation);
                return Task.FromResult(redirect);
            });
            using var store = new ZonosModelStore(
                options,
                [artifact],
                new Dictionary<string, ZonosModelArtifact>(),
                handler);
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => store.EnsureCoreModelsAsync());
            Assert.Contains("redirect", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Single(handler.Requests);
            Assert.False(File.Exists(store.GetCorePath("backbone-ptq.gguf")));
            Assert.Empty(Directory.GetFiles(options.ModelsDirectory, "*.part", SearchOption.AllDirectories));
        }

        Assert.False(ZonosModelManifest.IsAllowedDownloadUrl(
            "https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/%252e%252e/secret"));
        Assert.False(ZonosModelManifest.IsAllowedDownloadUrl(
            "https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/%252fsecret"));
        Assert.False(ZonosModelManifest.IsAllowedDownloadUrl(
            "https://huggingface.co/Zyphra/ZONOS3-Mini/resolve/main/gguf/%255csecret"));
    }

    [Fact]
    public async Task Store_and_launcher_reject_real_junction_reparse_points()
    {
        using var temp = new TempDirectory();
        string realModels = temp.Combine("real-models");
        string linkModels = temp.Combine("linked-models");
        string realBin = temp.Combine("real-bin");
        string linkedBin = temp.Combine("linked-bin");
        Directory.CreateDirectory(realModels);
        Directory.CreateDirectory(realBin);
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault();
        ZonosTestFactory.WriteArtifacts(manifest, realModels);
        ZonosTestFactory.WriteServerBinary(
            new ZonosServerOptions(
                modelsDirectory: realModels,
                serverExecutablePath: Path.Combine(realBin, "zonos3-server.exe")));
        ZonosJunction.Create(linkModels, realModels);
        ZonosJunction.Create(linkedBin, realBin);
        try
        {
            var linkedModelsOptions = new ZonosServerOptions(modelsDirectory: linkModels);
            using var linkedStore = ZonosTestFactory.CreateStore(linkedModelsOptions, manifest);
            Assert.True(Directory.Exists(linkedModelsOptions.ModelsDirectory));
            Assert.False(linkedStore.IsServerBinaryInstalled);
            Assert.False(linkedStore.AreWeightsInstalled);
            Assert.False(linkedStore.IsReady);
            Assert.NotEqual(TtsEngineDownloadState.Ready, linkedStore.GetStatus().State);
            Assert.Throws<InvalidOperationException>(
                () => linkedStore.GetCorePath("backbone-ptq.gguf"));
            Assert.Throws<InvalidOperationException>(
                () => linkedStore.GetVoicePath("savannah"));

            var neverHandler = new ZonosAsyncHttpMessageHandler(
                (_, _) => Task.FromException<HttpResponseMessage>(
                    new InvalidOperationException("HTTP should not run for a reparse-point models directory.")));
            using var linkedDownloadStore = ZonosTestFactory.CreateStore(
                linkedModelsOptions,
                manifest,
                neverHandler);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => linkedDownloadStore.EnsureCoreModelsAsync());
            Assert.Empty(neverHandler.Requests);

            var linkedBinStore = ZonosTestFactory.CreateStore(
                new ZonosServerOptions(
                    modelsDirectory: realModels,
                    serverExecutablePath: Path.Combine(linkedBin, "zonos3-server.exe")),
                manifest);
            Assert.True(linkedBinStore.AreWeightsInstalled);
            Assert.False(linkedBinStore.IsServerBinaryInstalled);
            Assert.False(linkedBinStore.IsReady);

            var managerLauncher = new ZonosFakeProcessLauncher(_ => new ZonosFakeProcessHandle());
            using var manager = new ZonosServerProcessManager(
                linkedModelsOptions,
                managerLauncher,
                clock: new ZonosFakeClock(),
                healthHandler: new ZonosAsyncHttpMessageHandler((_, _) =>
                    Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))),
                portAllocator: () => 20100,
                stopGracePeriod: TimeSpan.FromMilliseconds(20));
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.EnsureStartedAsync());
            Assert.Equal(0, managerLauncher.StartCount);

            var launcher = new ZonosProcessLauncher();
            Assert.Throws<InvalidOperationException>(() => launcher.Start(new ZonosServerLaunchRequest(
                Path.Combine(linkModels, "bin", "zonos3-server.exe"),
                ["--host", "127.0.0.1", "--port", "20100", "--cpu"],
                linkModels,
                20100,
                ZonosComputeMode.CpuOnly)));
            Assert.Throws<InvalidOperationException>(() => launcher.Start(new ZonosServerLaunchRequest(
                Path.Combine(linkedBin, "zonos3-server.exe"),
                ["--host", "127.0.0.1", "--port", "20100", "--cpu"],
                realModels,
                20100,
                ZonosComputeMode.CpuOnly)));

            var linkedExeLauncher = new ZonosFakeProcessLauncher(_ => new ZonosFakeProcessHandle());
            using var linkedExeManager = new ZonosServerProcessManager(
                new ZonosServerOptions(
                    modelsDirectory: realModels,
                    serverExecutablePath: Path.Combine(linkedBin, "zonos3-server.exe")),
                linkedExeLauncher,
                clock: new ZonosFakeClock(),
                healthHandler: new ZonosAsyncHttpMessageHandler((_, _) =>
                    Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))),
                portAllocator: () => 20101,
                stopGracePeriod: TimeSpan.FromMilliseconds(20));
            await Assert.ThrowsAsync<InvalidOperationException>(() => linkedExeManager.EnsureStartedAsync());
            Assert.Equal(0, linkedExeLauncher.StartCount);
        }
        finally
        {
            ZonosJunction.Delete(linkModels);
            ZonosJunction.Delete(linkedBin);
        }
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_rejects_nested_junction_escape_inside_models_directory()
    {
        using var temp = new TempDirectory();
        string models = temp.Combine("models");
        string realGgufTarget = temp.Combine("external-gguf");
        string junctionGguf = Path.Combine(models, "gguf");
        Directory.CreateDirectory(models);
        Directory.CreateDirectory(realGgufTarget);
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault();
        foreach (ZonosModelArtifact artifact in manifest.CoreFiles)
        {
            File.WriteAllBytes(
                Path.Combine(realGgufTarget, artifact.FileName),
                manifest.ContentByRelativePath[artifact.RelativePath]);
        }

        ZonosJunction.Create(junctionGguf, realGgufTarget);
        try
        {
            var options = new ZonosServerOptions(modelsDirectory: models);
            ZonosTestFactory.WriteServerBinary(options);
            var handler = new ZonosAsyncHttpMessageHandler(
                (_, _) => Task.FromException<HttpResponseMessage>(
                    new InvalidOperationException("HTTP should not run for a nested junction.")));
            using var store = ZonosTestFactory.CreateStore(options, manifest, handler);

            Assert.False(store.AreWeightsInstalled);
            Assert.False(store.IsReady);
            Assert.NotEqual(TtsEngineDownloadState.Ready, store.GetStatus().State);
            Assert.Throws<InvalidOperationException>(
                () => store.GetCorePath("backbone-ptq.gguf"));
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => store.EnsureCoreModelsAsync());
            Assert.Contains("symlink or reparse point", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(handler.Requests);
            Assert.Empty(Directory.GetFiles(models, "*.part", SearchOption.AllDirectories));
        }
        finally
        {
            ZonosJunction.Delete(junctionGguf);
        }
    }

    [Fact]
    public async Task Store_after_dispose_rejects_downloads_and_voice_ensures_without_http()
    {
        using var temp = new TempDirectory();
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        var handler = new ZonosAsyncHttpMessageHandler(
            (_, _) => Task.FromException<HttpResponseMessage>(
                new InvalidOperationException("HTTP should not run after disposal.")));
        using ZonosModelStore store = ZonosTestFactory.CreateStore(options, manifest, handler);
        store.Dispose();
        store.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.EnsureCoreModelsAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.EnsureVoiceAsync("savannah"));
        Assert.Empty(handler.Requests);
    }

    private static Func<string, CancellationToken, ValueTask<IPAddress[]>> ResolveTo(params string[] addresses) =>
        (_, _) => ValueTask.FromResult(addresses.Select(IPAddress.Parse).ToArray());
}
