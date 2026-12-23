using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Backseat.Core.Contracts;
using Backseat.Speech;
using Backseat.Speech.PocketTts;
using Backseat.Windows.Tests.Audio;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class PocketTtsModelStoreTests
{
    [Fact]
    public void Manifest_pins_exact_core_bundle_artifacts_and_immutable_urls()
    {
        Assert.Equal("58a6d00cf13d239b6748cb0769f35c580a8f606c", PocketTtsModelManifest.CoreCommit);
        Assert.Equal("e041936c75475d350b405bc870bcf7c22da4e9e6", PocketTtsModelManifest.VoiceCommit);
        Assert.Equal("407e6f1f54a36fa1af6396cdd9e74d6ae74aa367", PocketTtsModelManifest.MirrorCommit);
        Assert.Equal(
            "https://huggingface.co/KevinAHM/pocket-tts-onnx/resolve/58a6d00cf13d239b6748cb0769f35c580a8f606c/onnx/english_2026-04/",
            PocketTtsModelManifest.CorePrimaryBaseUrl);
        Assert.Equal(
            "https://huggingface.co/PageEcho/pocket-tts-onnx/resolve/407e6f1f54a36fa1af6396cdd9e74d6ae74aa367/onnx/english_2026-04/",
            PocketTtsModelManifest.CoreFallbackBaseUrl);

        (string FileName, long Size, string Sha256)[] expected =
        [
            ("bundle.json", 24_381, "bab643150f437f37df080a710520ff39ed9ebd9a339f8ebdc739f7eddfc28b3f"),
            ("tokenizer.model", 59_339, "d461765ae179566678c93091c5fa6f2984c31bbe990bf1aa62d92c64d91bc3f6"),
            ("text_conditioner.onnx", 16_388_344, "4ecee995fb69f85c7a7493d11f7b5ee15d9950facc7ab3f5c9c49ef1e03847bb"),
            ("flow_lm_main_int8.onnx", 76_341_079, "f9bd8106b79a0192c1c43399ab938fb24900a95c1c599870d75a884e99000116"),
            ("flow_lm_flow_int8.onnx", 9_962_530, "3dd781ee5abee9e195320bf0106bebd6372a852b3b36352524ee78b40554635d"),
            ("mimi_decoder_int8.onnx", 22_684_077, "3630450a3297a101792a6ac66619ebc70ab916b265e6220c2afaef8b1673f925"),
        ];

        Assert.Equal(6, PocketTtsModelManifest.CoreFiles.Count);
        Assert.Equal(125_459_750L, PocketTtsModelManifest.TotalCoreBytes);
        for (int i = 0; i < expected.Length; i++)
        {
            PocketTtsModelArtifact artifact = PocketTtsModelManifest.CoreFiles[i];
            Assert.Equal(expected[i].FileName, artifact.FileName);
            Assert.Equal(expected[i].Size, artifact.SizeBytes);
            Assert.Equal(expected[i].Sha256, artifact.Sha256);
            Assert.Equal(PocketTtsModelManifest.CorePrimaryBaseUrl + artifact.FileName, artifact.PrimaryUrl);
            Assert.Equal(PocketTtsModelManifest.CoreFallbackBaseUrl + artifact.FileName, artifact.FallbackUrl);
            Assert.True(artifact.HasFallback);
            Assert.Equal([artifact.PrimaryUrl, artifact.FallbackUrl!], artifact.DownloadUrls);
            Assert.DoesNotContain("/resolve/main/", artifact.PrimaryUrl, StringComparison.Ordinal);
            Assert.DoesNotContain("/resolve/main/", artifact.FallbackUrl!, StringComparison.Ordinal);
            Assert.Equal(64, artifact.Sha256.Length);
        }
    }

    [Fact]
    public void Manifest_pins_ten_curated_voices_with_mirror_allowlist()
    {
        Assert.Equal(
            "https://huggingface.co/kyutai/pocket-tts-without-voice-cloning/resolve/e041936c75475d350b405bc870bcf7c22da4e9e6/languages/english_2026-04/embeddings/",
            PocketTtsModelManifest.VoicePrimaryBaseUrl);
        Assert.Equal(
            "https://huggingface.co/PageEcho/pocket-tts-onnx/resolve/407e6f1f54a36fa1af6396cdd9e74d6ae74aa367/languages/english_2026-04/embeddings/",
            PocketTtsModelManifest.VoiceFallbackBaseUrl);

        (string Id, long Size, string Sha256, bool Mirrored)[] expected =
        [
            ("alba", 6_194_424, "69c32db63ca56843d994f81f343f62e0bf2d73f7e4c9bc73e44bb1110b1d8845", true),
            ("marius", 6_194_424, "04f84efcb77a0547ba582c058db496f7ff4920891d49d37b9950d128422582a8", true),
            ("javert", 6_194_424, "0ae88e03ca4e76a0e16cbf321a807428febda9d9e9bc0358c02e7f9c9e2c263b", false),
            ("anna", 7_816_440, "5ea82f78db006c9fd34e32ddd5aae82674b5b32646097977436458d00af80dfa", true),
            ("vera", 6_735_096, "4bf50ddd957b5d218b264fdcf18efbbc7384d12da3eca98ca19b9e8dd6976acc", true),
            ("fantine", 6_538_488, "51a8a4355d7f912d4959e4b1918314fda85ad47eba0a33a1d78a4a505d3465f5", false),
            ("eponine", 6_931_704, "bda3b76a384ff355fe0350736387765946304ae8ca16e59f60ea3296a1c99cc6", false),
            ("azelma", 7_963_896, "9f3e69f29075f991fd47774566865ef0e0e637cb5a35992c9919761b5b84b1de", false),
            ("charles", 6_194_424, "299edc20182eeccfbf94e308626f259da4fbf339daa8d5905218f2b1774639b8", true),
            ("george", 6_243_576, "0c1c6c57c55a98d81254b33728150c7776f40647fe95258d1a6c1a02780b5d02", true),
        ];

        Assert.Equal("alba", PocketTtsModelManifest.DefaultVoiceId);
        Assert.Equal(10, PocketTtsModelManifest.Voices.Count);
        Assert.Equal(expected.Select(static item => item.Id).ToArray(), PocketTtsModelManifest.VoiceIds.ToArray());
        foreach ((string id, long size, string sha, bool mirrored) in expected)
        {
            PocketTtsModelArtifact? artifact = PocketTtsModelManifest.FindVoice(id);
            Assert.NotNull(artifact);
            Assert.Equal($"{id}.safetensors", artifact.FileName);
            Assert.Equal(size, artifact.SizeBytes);
            Assert.Equal(sha, artifact.Sha256);
            Assert.Equal(PocketTtsModelManifest.VoicePrimaryBaseUrl + artifact.FileName, artifact.PrimaryUrl);
            Assert.Equal(mirrored, artifact.HasFallback);
            Assert.Equal(
                mirrored ? PocketTtsModelManifest.VoiceFallbackBaseUrl + artifact.FileName : null,
                artifact.FallbackUrl);
            Assert.Equal(mirrored ? 2 : 1, artifact.DownloadUrls.Count);
            Assert.Same(artifact, PocketTtsModelManifest.GetVoice(id.ToUpperInvariant()));
        }

        Assert.Null(PocketTtsModelManifest.FindVoice("cosette"));
        Assert.Null(PocketTtsModelManifest.FindVoice("jean"));
        Assert.Null(PocketTtsModelManifest.FindVoice("unknown"));
        Assert.Throws<ArgumentException>(() => PocketTtsModelManifest.GetVoice("cosette"));
        Assert.Equal("alba", PocketTtsModelManifest.NormalizeVoiceId("cosette"));
        Assert.Equal("marius", PocketTtsModelManifest.NormalizeVoiceId(" MARIUS "));
        Assert.NotNull(PocketTtsModelManifest.FindCoreFile("BUNDLE.JSON"));
        Assert.Throws<ArgumentException>(() => PocketTtsModelManifest.GetCoreFile("missing.onnx"));
    }

    [Fact]
    public void Store_paths_and_initial_status_use_pocket_tts_cache_directory()
    {
        var store = new PocketTtsModelStore();
        IPocketTtsModelManager manager = store;

        Assert.Equal(SpeechPaths.PocketTtsModelsDirectory, store.ModelDirectory);
        Assert.EndsWith(
            Path.Combine("models", "pocket-tts", "english_2026-04"),
            store.ModelDirectory,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(store.ModelDirectory, "voices"), store.VoicesDirectory);
        Assert.Equal(125_459_750L, store.TotalCoreBytes);
        Assert.Equal(Path.Combine(store.ModelDirectory, "bundle.json"), store.GetCorePath("bundle.json"));
        Assert.Equal(Path.Combine(store.VoicesDirectory, "anna.safetensors"), store.GetVoicePath(" Anna "));

        Assert.NotNull(manager);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_downloads_atomically_verifies_and_reports_progress()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "pocket-tts");
        var handler = ContentHandler(manifest);
        using var client = new HttpClient(handler);
        var logger = new TestListLogger();
        var store = CreateStore(modelDir, client, manifest, logger);
        var recorder = new ProgressRecorder();

        Assert.Equal(PocketTtsDownloadState.NotDownloaded, store.GetStatus().State);

        PocketTtsModelStatus status = await store.EnsureCoreModelsAsync(recorder, CancellationToken.None);

        Assert.Equal(PocketTtsDownloadState.Ready, status.State);
        Assert.True(status.CoreFilesPresent);
        Assert.Equal(manifest.TotalCoreBytes, status.DownloadedBytes);
        Assert.Equal(manifest.TotalCoreBytes, status.TotalCoreBytes);
        Assert.Equal(1.0, status.ProgressFraction);
        Assert.Empty(status.InstalledVoices);
        Assert.Equal("", status.ErrorMessage);

        foreach (PocketTtsModelArtifact artifact in manifest.CoreFiles)
        {
            string path = store.GetCorePath(artifact.FileName);
            Assert.Equal(manifest.ContentByFileName[artifact.FileName], File.ReadAllBytes(path));
        }

        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        Assert.Equal(
            manifest.CoreFiles.Select(static f => f.PrimaryUrl).ToArray(),
            handler.Requests.Select(static r => r.RequestUri!.ToString()).ToArray());
        List<double> values = recorder.Snapshot();
        Assert.True(values.Count >= 3, "Expected aggregate progress values across the core bundle.");
        Assert.All(values, value => Assert.InRange(value, 0.0, 1.0));
        for (int i = 1; i < values.Count; i++)
        {
            Assert.True(values[i] > values[i - 1], "Progress must be strictly monotonic.");
        }

        Assert.Contains(values, value => value > 0.0 && value < 1.0);
        Assert.Equal(1.0, values[^1]);
        Assert.True(logger.HasEntry(LogLevel.Information, "Downloaded Pocket TTS bundle.json"));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_cached_verified_files_skip_http_and_report_complete()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "pocket-tts");
        Directory.CreateDirectory(modelDir);
        foreach (PocketTtsModelArtifact artifact in manifest.CoreFiles)
        {
            File.WriteAllBytes(Path.Combine(modelDir, artifact.FileName), manifest.ContentByFileName[artifact.FileName]);
        }

        var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);
        var recorder = new ProgressRecorder();

        PocketTtsModelStatus status = await store.EnsureCoreModelsAsync(recorder, CancellationToken.None);

        Assert.Empty(handler.Requests);
        Assert.Equal(PocketTtsDownloadState.Ready, status.State);
        Assert.True(status.CoreFilesPresent);
        Assert.Equal(manifest.TotalCoreBytes, status.DownloadedBytes);
        Assert.Equal(1.0, status.ProgressFraction);
        Assert.Equal([1.0], recorder.Snapshot());
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_redownloads_corrupt_or_wrong_size_cached_files()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "pocket-tts");
        Directory.CreateDirectory(modelDir);
        foreach (PocketTtsModelArtifact artifact in manifest.CoreFiles)
        {
            File.WriteAllBytes(Path.Combine(modelDir, artifact.FileName), manifest.ContentByFileName[artifact.FileName]);
        }

        PocketTtsModelArtifact tokenizer = manifest.CoreFiles[1];
        byte[] corrupt = (byte[])manifest.ContentByFileName[tokenizer.FileName].Clone();
        corrupt[^1] ^= 0xFF;
        File.WriteAllBytes(Path.Combine(modelDir, tokenizer.FileName), corrupt);

        PocketTtsModelArtifact model = manifest.CoreFiles[2];
        File.WriteAllBytes(Path.Combine(modelDir, model.FileName), [1, 2, 3]);

        var handler = ContentHandler(manifest);
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);

        PocketTtsModelStatus status = await store.EnsureCoreModelsAsync();

        Assert.Equal(PocketTtsDownloadState.Ready, status.State);
        Assert.Equal(
            [tokenizer.PrimaryUrl, model.PrimaryUrl],
            handler.Requests.Select(static r => r.RequestUri!.ToString()).ToArray());
        foreach (PocketTtsModelArtifact artifact in manifest.CoreFiles)
        {
            Assert.Equal(
                manifest.ContentByFileName[artifact.FileName],
                File.ReadAllBytes(store.GetCorePath(artifact.FileName)));
        }
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_sha256_mismatch_throws_and_leaves_no_model()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "pocket-tts");
        var logger = new TestListLogger();
        byte[] wrong = (byte[])manifest.ContentByFileName["bundle.json"].Clone();
        wrong[^1] ^= 0x01;
        var handler = new AsyncStubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.Bytes(wrong)));
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest, logger);

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(
            () => store.EnsureCoreModelsAsync());

        Assert.Contains("SHA256 mismatch", error.Message, StringComparison.Ordinal);
        Assert.Contains(manifest.CoreFiles[0].Sha256, error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(store.GetCorePath("bundle.json")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        Assert.Equal(2, handler.Requests.Count);
        Assert.True(logger.HasEntry(LogLevel.Warning, "trying verified mirror"));

        PocketTtsModelStatus status = store.GetStatus();
        Assert.Equal(PocketTtsDownloadState.Error, status.State);
        Assert.False(status.CoreFilesPresent);
        Assert.Contains("SHA256 mismatch", status.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_falls_back_to_mirror_after_primary_failure()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "pocket-tts");
        var logger = new TestListLogger();
        var handler = new AsyncStubHttpMessageHandler((request, _) =>
        {
            string url = request.RequestUri!.ToString();
            if (url.StartsWith("https://primary.test/", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            return Task.FromResult(StubHttpMessageHandler.Bytes(manifest.UrlContent[url]));
        });
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest, logger);

        PocketTtsModelStatus status = await store.EnsureCoreModelsAsync();

        Assert.Equal(PocketTtsDownloadState.Ready, status.State);
        Assert.Equal(manifest.CoreFiles.Count * 2, handler.Requests.Count);
        var expectedUrls = new List<string>();
        foreach (PocketTtsModelArtifact artifact in manifest.CoreFiles)
        {
            expectedUrls.Add(artifact.PrimaryUrl);
            expectedUrls.Add(artifact.FallbackUrl!);
        }

        Assert.Equal(expectedUrls, handler.Requests.Select(static r => r.RequestUri!.ToString()).ToList());
        foreach (PocketTtsModelArtifact artifact in manifest.CoreFiles)
        {
            Assert.Equal(
                manifest.ContentByFileName[artifact.FileName],
                File.ReadAllBytes(store.GetCorePath(artifact.FileName)));
        }

        Assert.True(logger.HasEntry(LogLevel.Warning, "trying verified mirror"));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_falls_back_to_mirror_after_primary_hash_mismatch()
    {
        using var temp = new TempDirectory();
        byte[] content = MakePayload(512, 3);
        var artifact = new PocketTtsModelArtifact(
            "bundle.json",
            "https://primary.test/bundle.json",
            "https://mirror.test/bundle.json",
            content.Length,
            Sha256Hex(content));
        byte[] wrong = (byte[])content.Clone();
        wrong[0] ^= 0xFF;
        var handler = new StubHttpMessageHandler(request =>
        {
            string url = request.RequestUri!.ToString();
            return url.StartsWith("https://primary.test/", StringComparison.Ordinal)
                ? StubHttpMessageHandler.Bytes(wrong)
                : StubHttpMessageHandler.Bytes(content);
        });
        using var client = new HttpClient(handler);
        var store = new PocketTtsModelStore(
            temp.Combine("pocket-tts"),
            client,
            null,
            [artifact],
            new Dictionary<string, PocketTtsModelArtifact>());

        PocketTtsModelStatus status = await store.EnsureCoreModelsAsync();

        Assert.Equal(PocketTtsDownloadState.Ready, status.State);
        Assert.Equal([artifact.PrimaryUrl, artifact.FallbackUrl!], handler.Requests.Select(static r => r.RequestUri!.ToString()).ToArray());
        Assert.Equal(content, File.ReadAllBytes(store.GetCorePath("bundle.json")));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_failure_without_mirror_throws_and_cleans_part()
    {
        using var temp = new TempDirectory();
        byte[] content = MakePayload(256, 1);
        var artifact = new PocketTtsModelArtifact(
            "bundle.json",
            "https://primary.test/bundle.json",
            null,
            content.Length,
            Sha256Hex(content));
        string modelDir = temp.Combine("pocket-tts");
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var client = new HttpClient(handler);
        var store = new PocketTtsModelStore(
            modelDir,
            client,
            null,
            [artifact],
            new Dictionary<string, PocketTtsModelArtifact>());

        await Assert.ThrowsAsync<HttpRequestException>(() => store.EnsureCoreModelsAsync());

        Assert.Single(handler.Requests);
        Assert.False(File.Exists(store.GetCorePath("bundle.json")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        PocketTtsModelStatus status = store.GetStatus();
        Assert.Equal(PocketTtsDownloadState.Error, status.State);
        Assert.NotEqual("", status.ErrorMessage);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_retry_after_failure_recovers_and_clears_error()
    {
        using var temp = new TempDirectory();
        byte[] content = MakePayload(256, 1);
        var artifact = new PocketTtsModelArtifact(
            "bundle.json",
            "https://primary.test/bundle.json",
            null,
            content.Length,
            Sha256Hex(content));
        string modelDir = temp.Combine("pocket-tts");
        bool healthy = false;
        var handler = new AsyncStubHttpMessageHandler((_, _) => Task.FromResult(
            healthy
                ? StubHttpMessageHandler.Bytes(content)
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var client = new HttpClient(handler);
        var store = new PocketTtsModelStore(
            modelDir,
            client,
            null,
            [artifact],
            new Dictionary<string, PocketTtsModelArtifact>());
        var recorder = new ProgressRecorder();

        await Assert.ThrowsAsync<HttpRequestException>(() => store.EnsureCoreModelsAsync());
        Assert.Equal(PocketTtsDownloadState.Error, store.GetStatus().State);

        healthy = true;
        PocketTtsModelStatus status = await store.EnsureCoreModelsAsync(recorder);

        Assert.Equal(PocketTtsDownloadState.Ready, status.State);
        Assert.Equal("", status.ErrorMessage);
        Assert.Equal(1.0, recorder.Snapshot()[^1]);
        List<double> values = recorder.Snapshot();
        for (int i = 1; i < values.Count; i++)
        {
            Assert.True(values[i] > values[i - 1], "Progress must be strictly monotonic.");
        }

        Assert.Equal(content, File.ReadAllBytes(store.GetCorePath("bundle.json")));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_size_mismatch_throws_and_cleans_part()
    {
        using var temp = new TempDirectory();
        byte[] expected = MakePayload(512, 2);
        byte[] shorter = MakePayload(256, 2);
        var artifact = new PocketTtsModelArtifact(
            "bundle.json",
            "https://primary.test/bundle.json",
            null,
            expected.Length,
            Sha256Hex(expected));
        string modelDir = temp.Combine("pocket-tts");
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Bytes(shorter));
        using var client = new HttpClient(handler);
        var store = new PocketTtsModelStore(
            modelDir,
            client,
            null,
            [artifact],
            new Dictionary<string, PocketTtsModelArtifact>());

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(
            () => store.EnsureCoreModelsAsync());

        Assert.Contains("size mismatch", error.Message, StringComparison.Ordinal);
        Assert.Contains("expected 512 bytes, got 256", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(store.GetCorePath("bundle.json")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_cancellation_cleans_part_and_propagates()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "pocket-tts");
        var handler = new HangingDownloadHandler();
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);
        using var cts = new CancellationTokenSource();

        Task<PocketTtsModelStatus> download = store.EnsureCoreModelsAsync(ct: cts.Token);
        await handler.Started.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEmpty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        Assert.False(File.Exists(store.GetCorePath("bundle.json")));

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);

        Assert.False(File.Exists(store.GetCorePath("bundle.json")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        Assert.Equal(PocketTtsDownloadState.NotDownloaded, store.GetStatus().State);
    }

    [Fact]
    public async Task CancelActiveDownload_aborts_inflight_download_and_cleans_part()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "pocket-tts");
        var handler = new HangingDownloadHandler();
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);

        Task<PocketTtsModelStatus> download = store.EnsureCoreModelsAsync();
        await handler.Started.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEmpty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));

        store.CancelActiveDownload();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);

        Assert.False(File.Exists(store.GetCorePath("bundle.json")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        Assert.Equal(PocketTtsDownloadState.NotDownloaded, store.GetStatus().State);
    }

    [Fact]
    public async Task EnsureVoiceAsync_downloads_lazily_once_and_reports_installed_voices()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "pocket-tts");
        var handler = ContentHandler(manifest);
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);
        var recorder = new ProgressRecorder();

        string albaPath = await store.EnsureVoiceAsync("alba", recorder);

        Assert.Equal(Path.Combine(store.VoicesDirectory, "alba.safetensors"), albaPath);
        Assert.Equal(manifest.ContentByFileName["alba.safetensors"], File.ReadAllBytes(albaPath));
        Assert.Single(handler.Requests);
        Assert.Equal(manifest.Voices["alba"].PrimaryUrl, handler.Requests[0].RequestUri!.ToString());
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        Assert.All(recorder.Snapshot(), value => Assert.InRange(value, 0.0, 1.0));
        Assert.Equal(1.0, recorder.Snapshot()[^1]);

        PocketTtsModelStatus status = store.GetStatus();
        Assert.Equal(PocketTtsDownloadState.NotDownloaded, status.State);
        Assert.False(status.CoreFilesPresent);
        Assert.Equal(["alba"], status.InstalledVoices.ToArray());
        foreach (PocketTtsModelArtifact core in manifest.CoreFiles)
        {
            Assert.False(File.Exists(store.GetCorePath(core.FileName)));
        }

        string cachedPath = await store.EnsureVoiceAsync("alba");
        Assert.Equal(albaPath, cachedPath);
        Assert.Single(handler.Requests);

        string mariusPath = await store.EnsureVoiceAsync("  MARIUS  ");
        Assert.Equal(Path.Combine(store.VoicesDirectory, "marius.safetensors"), mariusPath);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(
            manifest.Voices["marius"].PrimaryUrl,
            handler.Requests[1].RequestUri!.ToString());
        Assert.Equal(["alba", "marius"], store.GetStatus().InstalledVoices.ToArray());
    }

    [Fact]
    public async Task EnsureVoiceAsync_unknown_voice_throws_without_http()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = CreateStore(temp.Combine("pocket-tts"), client, manifest);

        ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(
            () => store.EnsureVoiceAsync("cosette"));

        Assert.Contains("Unknown Pocket TTS voice 'cosette'", error.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.EnsureVoiceAsync("   "));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task EnsureVoiceAsync_uses_mirror_only_when_voice_artifact_has_fallback()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest(mirrorVoices: false);
        byte[] albaContent = manifest.ContentByFileName["alba.safetensors"];
        var alba = new PocketTtsModelArtifact(
            "alba.safetensors",
            "https://primary.test/alba.safetensors",
            "https://mirror.test/alba.safetensors",
            albaContent.Length,
            Sha256Hex(albaContent));
        var marius = manifest.Voices["marius"];
        string modelDir = temp.Combine("pocket-tts");
        var logger = new TestListLogger();
        var handler = new AsyncStubHttpMessageHandler((request, _) =>
        {
            string url = request.RequestUri!.ToString();
            if (url == alba.FallbackUrl)
            {
                return Task.FromResult(StubHttpMessageHandler.Bytes(albaContent));
            }

            if (url == alba.PrimaryUrl)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        });
        using var client = new HttpClient(handler);
        var store = new PocketTtsModelStore(
            modelDir,
            client,
            logger,
            [manifest.CoreFiles[0]],
            new Dictionary<string, PocketTtsModelArtifact>(StringComparer.Ordinal)
            {
                ["alba"] = alba,
                ["marius"] = marius,
            });

        string path = await store.EnsureVoiceAsync("alba");
        Assert.Equal(albaContent, File.ReadAllBytes(path));
        Assert.True(logger.HasEntry(LogLevel.Warning, "trying verified mirror"));

        int requestsBeforeMarius = handler.Requests.Count;
        await Assert.ThrowsAsync<HttpRequestException>(() => store.EnsureVoiceAsync("marius"));
        Assert.Equal(requestsBeforeMarius + 1, handler.Requests.Count);
        Assert.False(File.Exists(store.GetVoicePath("marius")));
        Assert.Empty(Directory.GetFiles(store.VoicesDirectory, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_concurrent_calls_share_single_download()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "pocket-tts");
        var handler = new AsyncStubHttpMessageHandler(async (request, token) =>
        {
            await Task.Delay(50, token).ConfigureAwait(false);
            return StubHttpMessageHandler.Bytes(manifest.UrlContent[request.RequestUri!.ToString()]);
        });
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);

        PocketTtsModelStatus[] statuses = await Task.WhenAll(
            store.EnsureCoreModelsAsync(),
            store.EnsureCoreModelsAsync());

        Assert.All(statuses, static status => Assert.Equal(PocketTtsDownloadState.Ready, status.State));
        Assert.Equal(manifest.CoreFiles.Count, handler.Requests.Count);
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_sweeps_stale_part_files_and_keeps_recent_ones()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "pocket-tts");
        Directory.CreateDirectory(modelDir);
        string stale = Path.Combine(modelDir, $"bundle.json.stale.{Guid.NewGuid():N}.part");
        string recent = Path.Combine(modelDir, $"bundle.json.recent.{Guid.NewGuid():N}.part");
        File.WriteAllBytes(stale, [1, 2, 3]);
        File.WriteAllBytes(recent, [1, 2, 3]);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow - TimeSpan.FromMinutes(11));
        File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddMinutes(-1));
        var handler = ContentHandler(manifest);
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);

        PocketTtsModelStatus status = await store.EnsureCoreModelsAsync();

        Assert.Equal(PocketTtsDownloadState.Ready, status.State);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(recent));
    }

    private static PocketTtsModelStore CreateStore(
        string modelDir,
        HttpClient client,
        SyntheticManifest manifest,
        ILogger? logger = null) =>
        new(
            modelDir,
            client,
            logger,
            manifest.CoreFiles,
            manifest.Voices);

    private static StubHttpMessageHandler ContentHandler(SyntheticManifest manifest) =>
        new(request =>
        {
            string url = request.RequestUri!.ToString();
            return manifest.UrlContent.TryGetValue(url, out byte[]? content)
                ? StubHttpMessageHandler.Bytes(content)
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        });

    private static SyntheticManifest BuildSyntheticManifest(bool mirrorVoices = true)
    {
        byte[] bundle = MakePayload(128, 1);
        byte[] tokenizer = MakePayload(256, 2);
        byte[] model = MakePayload(512, 3);
        byte[] alba = MakePayload(96, 4);
        byte[] marius = MakePayload(112, 5);

        PocketTtsModelArtifact[] core =
        [
            Artifact("bundle.json", bundle, mirrored: true),
            Artifact("tokenizer.model", tokenizer, mirrored: true),
            Artifact("model.onnx", model, mirrored: true),
        ];

        var voices = new Dictionary<string, PocketTtsModelArtifact>(StringComparer.Ordinal)
        {
            ["alba"] = Artifact("alba.safetensors", alba, mirrorVoices),
            ["marius"] = Artifact("marius.safetensors", marius, mirrorVoices),
        };

        var contentByFileName = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["bundle.json"] = bundle,
            ["tokenizer.model"] = tokenizer,
            ["model.onnx"] = model,
            ["alba.safetensors"] = alba,
            ["marius.safetensors"] = marius,
        };

        var urlContent = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (PocketTtsModelArtifact artifact in core.Concat(voices.Values))
        {
            byte[] content = contentByFileName[artifact.FileName];
            urlContent[artifact.PrimaryUrl] = content;
            if (artifact.FallbackUrl is not null)
            {
                urlContent[artifact.FallbackUrl] = content;
            }
        }

        return new SyntheticManifest(
            core,
            voices,
            contentByFileName,
            urlContent,
            core.Sum(static artifact => artifact.SizeBytes));
    }

    private static PocketTtsModelArtifact Artifact(string fileName, byte[] content, bool mirrored)
    {
        string primaryBase = "https://primary.test/";
        string mirrorBase = "https://mirror.test/";
        return new PocketTtsModelArtifact(
            fileName,
            primaryBase + fileName,
            mirrored ? mirrorBase + fileName : null,
            content.Length,
            Sha256Hex(content));
    }

    private static byte[] MakePayload(int length, int seed)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            data[i] = (byte)((i * 37 + seed * 11 + 3) & 0xFF);
        }

        return data;
    }

    private static string Sha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private sealed record SyntheticManifest(
        IReadOnlyList<PocketTtsModelArtifact> CoreFiles,
        IReadOnlyDictionary<string, PocketTtsModelArtifact> Voices,
        IReadOnlyDictionary<string, byte[]> ContentByFileName,
        IReadOnlyDictionary<string, byte[]> UrlContent,
        long TotalCoreBytes);

    private sealed class ProgressRecorder : IProgress<double>
    {
        private readonly object _gate = new();
        private readonly List<double> _values = [];

        public void Report(double value)
        {
            lock (_gate)
            {
                _values.Add(value);
            }
        }

        public List<double> Snapshot()
        {
            lock (_gate)
            {
                return [.. _values];
            }
        }
    }

    private sealed class AsyncStubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;
        private readonly object _gate = new();
        private readonly List<HttpRequestMessage> _requests = [];

        public AsyncStubHttpMessageHandler(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        public List<HttpRequestMessage> Requests
        {
            get
            {
                lock (_gate)
                {
                    return [.. _requests];
                }
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _requests.Add(request);
            }

            return _handler(request, cancellationToken);
        }
    }
}

public sealed class PocketTtsCudaRuntimeBootstrapTests
{
    [Theory]
    [InlineData("cuda", "pocket_tts", false)]
    [InlineData(" CUDA ", "pocket_tts", false)]
    [InlineData("cuda", " POCKET_TTS ", false)]
    [InlineData("cuda", "kokoro", true)]
    [InlineData(" CUDA ", "kokoro", true)]
    [InlineData("cuda", "", true)]
    [InlineData("cuda", "unknown_engine", true)]
    [InlineData("cpu", "pocket_tts", false)]
    public void RequiresCudnn9_is_false_when_pocket_tts_is_active(
        string ttsDevice,
        string ttsEngine,
        bool expected)
    {
        Assert.Equal(expected, CudaRuntimeBootstrap.RequiresCudnn9(ttsDevice, ttsEngine));
    }

    [Theory]
    [InlineData("cpu", "cuda", "pocket_tts", false)]
    [InlineData("cpu", "cuda", " POCKET_TTS ", false)]
    [InlineData("cuda", "cuda", "pocket_tts", true)]
    [InlineData("cuda", "cpu", "pocket_tts", true)]
    [InlineData("cpu", "cuda", "kokoro", true)]
    [InlineData("cpu", "cpu", "kokoro", false)]
    [InlineData("cpu", "cuda", "", true)]
    public void RequiresCudaRuntime_ignores_tts_device_when_pocket_tts_is_active(
        string sttDevice,
        string ttsDevice,
        string ttsEngine,
        bool expected)
    {
        Assert.Equal(expected, CudaRuntimeBootstrap.RequiresCudaRuntime(sttDevice, ttsDevice, ttsEngine));
    }

    [Fact]
    public void Legacy_single_and_two_arg_overloads_keep_kokoro_behavior()
    {
        Assert.True(CudaRuntimeBootstrap.RequiresCudnn9("cuda"));
        Assert.False(CudaRuntimeBootstrap.RequiresCudnn9("cpu"));
        Assert.False(CudaRuntimeBootstrap.RequiresCudnn9("mps"));

        Assert.True(CudaRuntimeBootstrap.RequiresCudaRuntime("cuda", "cpu"));
        Assert.True(CudaRuntimeBootstrap.RequiresCudaRuntime("cpu", "cuda"));
        Assert.True(CudaRuntimeBootstrap.RequiresCudaRuntime("cuda", "cuda"));
        Assert.False(CudaRuntimeBootstrap.RequiresCudaRuntime("cpu", "cpu"));
    }
}
