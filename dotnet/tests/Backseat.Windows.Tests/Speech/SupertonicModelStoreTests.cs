using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Backseat.Core.Contracts;
using Backseat.Speech;
using Backseat.Speech.Supertonic;
using Backseat.Windows.Tests.Audio;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class SupertonicModelStoreTests
{
    [Fact]
    public void Manifest_pins_exact_core_bundle_artifacts_and_immutable_urls()
    {
        Assert.Equal("3cadd1ee6394adea1bd021217a0e650ede09a323", SupertonicModelManifest.PrimaryCommit);
        Assert.Equal("aafc6e32416a594460b32413efc49d7fe4ce6d46", SupertonicModelManifest.FallbackCommit);
        Assert.Equal(SupertonicModelManifest.FallbackCommit, SupertonicModelManifest.MirrorCommit);
        Assert.Equal(
            "https://huggingface.co/Supertone/supertonic-3/resolve/3cadd1ee6394adea1bd021217a0e650ede09a323/",
            SupertonicModelManifest.PrimaryBaseUrl);
        Assert.Equal(
            "https://huggingface.co/supertone-oss-archive/supertonic-3/resolve/aafc6e32416a594460b32413efc49d7fe4ce6d46/",
            SupertonicModelManifest.FallbackBaseUrl);

        (string RelativePath, long Size, string Sha256)[] expected =
        [
            ("onnx/duration_predictor.onnx", 3_700_147, "c3eb91414d5ff8a7a239b7fe9e34e7e2bf8a8140d8375ffb14718b1c639325db"),
            ("onnx/text_encoder.onnx", 36_416_150, "c7befd5ea8c3119769e8a6c1486c4edc6a3bc8365c67621c881bbb774b9902ff"),
            ("onnx/vector_estimator.onnx", 256_534_781, "883ac868ea0275ef0e991524dc64f16b3c0376efd7c320af6b53f5b780d7c61c"),
            ("onnx/vocoder.onnx", 101_424_195, "085de76dd8e8d5836d6ca66826601f615939218f90e519f70ee8a36ed2a4c4ba"),
            ("onnx/tts.json", 8_253, "42078d3aef1cd43ab43021f3c54f47d2d75ceb4e75f627f118890128b06a0d09"),
            ("onnx/unicode_indexer.json", 277_676, "9bf7346e43883a81f8645c81224f786d43c5b57f3641f6e7671a7d6c493cb24f"),
            ("LICENSE", 15_007, "0d944a9110fed9a9602d60e0423a272903e7bd21ab060490774efc77c2275e9f"),
        ];

        Assert.Equal(7, SupertonicModelManifest.CoreFiles.Count);
        Assert.Equal(398_376_209L, SupertonicModelManifest.TotalCoreBytes);
        Assert.Equal(15_007L, SupertonicModelManifest.LicenseBytes);
        Assert.Equal(
            "0d944a9110fed9a9602d60e0423a272903e7bd21ab060490774efc77c2275e9f",
            SupertonicModelManifest.LicenseSha256);
        Assert.Same(SupertonicModelManifest.CoreFiles[^1], SupertonicModelManifest.LicenseFile);
        for (int i = 0; i < expected.Length; i++)
        {
            SupertonicModelArtifact artifact = SupertonicModelManifest.CoreFiles[i];
            Assert.Equal(expected[i].RelativePath, artifact.RelativePath);
            Assert.Equal(Path.GetFileName(expected[i].RelativePath), artifact.FileName);
            Assert.Equal(expected[i].Size, artifact.SizeBytes);
            Assert.Equal(expected[i].Sha256, artifact.Sha256);
            Assert.Equal(SupertonicModelManifest.PrimaryBaseUrl + artifact.RelativePath, artifact.PrimaryUrl);
            Assert.Equal(SupertonicModelManifest.FallbackBaseUrl + artifact.RelativePath, artifact.FallbackUrl);
            Assert.True(artifact.HasFallback);
            Assert.Equal([artifact.PrimaryUrl, artifact.FallbackUrl!], artifact.DownloadUrls);
            Assert.DoesNotContain("/resolve/main/", artifact.PrimaryUrl, StringComparison.Ordinal);
            Assert.DoesNotContain("/resolve/main/", artifact.FallbackUrl!, StringComparison.Ordinal);
            Assert.Equal(64, artifact.Sha256.Length);
        }

        Assert.Same(
            SupertonicModelManifest.CoreFiles[0],
            SupertonicModelManifest.FindCoreFile("ONNX/DURATION_PREDICTOR.ONNX"));
        Assert.Same(
            SupertonicModelManifest.CoreFiles[4],
            SupertonicModelManifest.FindCoreFile("tts.json"));
        Assert.Same(
            SupertonicModelManifest.CoreFiles[6],
            SupertonicModelManifest.FindCoreFile("license"));
        Assert.Null(SupertonicModelManifest.FindCoreFile("missing.onnx"));
        Assert.Throws<ArgumentException>(() => SupertonicModelManifest.GetCoreFile("missing.onnx"));
    }

    [Fact]
    public void Manifest_pins_ten_voices_with_f1_default_and_verified_mirror()
    {
        (string Id, long Size, string Sha256)[] expected =
        [
            ("M1", 291_748, "e35604687f5d23694b8e91593a93eec0e4eca6c0b02bb8ed69139ab2ea6b0a5b"),
            ("M2", 292_055, "b76cbf62bac707c710cf0ae5aba5e31eea1a6339a9734bfae33ab98499534a50"),
            ("M3", 290_198, "ea1ac35ccb91b0d7ecad533a2fbd0eec10c91513d8951e3b25fbba99954e159b"),
            ("M4", 291_522, "ca8eefad4fcd989c9379032ff3e50738adc547eeb5e221b82593a6d7b3bac303"),
            ("M5", 291_469, "dd22b92740314321f8ae11c5e87f8dd60d060f15dd3a632b5adf77f471f77af2"),
            ("F1", 292_046, "bbdec6ee00231c2c742ad05483df5334cab3b52fda3ba38e6a07059c4563dbc2"),
            ("F2", 292_423, "7c722c6a72707b1a77f035d67f0d1351ba187738e06f7683e8c72b1df3477fc6"),
            ("F3", 290_794, "12f6ef2573baa2defa1128069cb59f203e3ab67c92af77b42df8a0e3a2f7c6ab"),
            ("F4", 291_808, "c2fa764c1225a76dfc3e2c73e8aa4f70d9ee48793860eb34c295fff01c2e032b"),
            ("F5", 291_479, "45966e73316415626cf41a7d1c6f3b4c70dbc1ba2bee5c1978ef0ce33244fc8d"),
        ];

        Assert.Equal("F1", SupertonicModelManifest.DefaultVoiceId);
        Assert.Equal("en", SupertonicModelManifest.DefaultLanguage);
        Assert.Equal(5, SupertonicModelManifest.DefaultSteps);
        Assert.Equal(10, SupertonicModelManifest.Voices.Count);
        Assert.Equal(expected.Select(static item => item.Id).ToArray(), SupertonicModelManifest.VoiceIds.ToArray());
        Assert.Equal(2_915_542L, SupertonicModelManifest.TotalVoiceBytes);
        Assert.Equal(401_291_751L, SupertonicModelManifest.GrandTotalBytes);

        foreach ((string id, long size, string sha) in expected)
        {
            SupertonicModelArtifact? artifact = SupertonicModelManifest.FindVoice(id);
            Assert.NotNull(artifact);
            Assert.Equal($"voice_styles/{id}.json", artifact.RelativePath);
            Assert.Equal($"{id}.json", artifact.FileName);
            Assert.Equal(size, artifact.SizeBytes);
            Assert.Equal(sha, artifact.Sha256);
            Assert.Equal(SupertonicModelManifest.PrimaryBaseUrl + artifact.RelativePath, artifact.PrimaryUrl);
            Assert.Equal(SupertonicModelManifest.FallbackBaseUrl + artifact.RelativePath, artifact.FallbackUrl);
            Assert.True(artifact.HasFallback);
            Assert.Equal([artifact.PrimaryUrl, artifact.FallbackUrl!], artifact.DownloadUrls);
            Assert.DoesNotContain("/resolve/main/", artifact.PrimaryUrl, StringComparison.Ordinal);
            Assert.DoesNotContain("/resolve/main/", artifact.FallbackUrl!, StringComparison.Ordinal);
            Assert.Same(artifact, SupertonicModelManifest.GetVoice(id.ToLowerInvariant()));
            Assert.True(SupertonicModelManifest.TryGetVoice($" {id.ToLowerInvariant()} ", out SupertonicModelArtifact? resolved));
            Assert.Same(artifact, resolved);
        }

        Assert.Null(SupertonicModelManifest.FindVoice("M6"));
        Assert.Null(SupertonicModelManifest.FindVoice("unknown"));
        Assert.False(SupertonicModelManifest.TryGetVoice("unknown", out _));
        Assert.Throws<ArgumentException>(() => SupertonicModelManifest.GetVoice("M6"));
        Assert.Equal("F1", SupertonicModelManifest.NormalizeVoiceId("unknown"));
        Assert.Equal("M5", SupertonicModelManifest.NormalizeVoiceId(" m5 "));
    }

    [Fact]
    public void Store_paths_and_interfaces_use_supertonic_cache_directory()
    {
        var store = new SupertonicModelStore();
        ITtsModelManager manager = store;
        ISupertonicModelManager supertonicManager = store;

        Assert.Equal("supertonic", store.EngineKey);
        Assert.Equal("supertonic", manager.EngineKey);
        Assert.NotNull(supertonicManager);
        Assert.Equal(SpeechPaths.SupertonicModelsDirectory, store.ModelDirectory);
        Assert.EndsWith(
            Path.Combine("models", "supertonic-3"),
            store.ModelDirectory,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(store.ModelDirectory, "onnx"), store.OnnxDirectory);
        Assert.Equal(Path.Combine(store.ModelDirectory, "voice_styles"), store.VoiceStylesDirectory);
        Assert.Equal(Path.Combine(store.ModelDirectory, "LICENSE"), store.LicensePath);
        Assert.Equal(store.LicensePath, store.GetLicensePath());
        Assert.Equal(398_376_209L, store.TotalCoreBytes);
        Assert.Equal("F1", store.DefaultVoiceId);
        Assert.Equal(Path.Combine(store.ModelDirectory, "onnx", "tts.json"), store.GetCorePath("onnx/tts.json"));
        Assert.Equal(store.GetCorePath("onnx/tts.json"), store.GetCorePath("tts.json"));
        Assert.Equal(store.LicensePath, store.GetCorePath("LICENSE"));
        Assert.Equal(Path.Combine(store.VoiceStylesDirectory, "F1.json"), store.GetVoicePath(" f1 "));
        Assert.Equal(
            Path.Combine(store.ModelDirectory, "onnx", "duration_predictor.onnx"),
            store.ModelPaths.DurationPredictorPath);
        Assert.Equal(
            Path.Combine(store.ModelDirectory, "onnx", "unicode_indexer.json"),
            store.ModelPaths.UnicodeIndexerPath);
        Assert.Equal(store.LicensePath, store.ModelPaths.LicensePath);
        Assert.Equal(
            Path.Combine(store.VoiceStylesDirectory, "F1.json"),
            store.ModelPaths.GetVoiceStylePath(" f1 "));
    }

    [Fact]
    public void Store_initial_status_is_not_downloaded_with_full_core_total()
    {
        using var temp = new TempDirectory();
        var store = new SupertonicModelStore(temp.Combine("models", "supertonic-3"));

        TtsEngineDownloadStatus status = store.GetStatus();

        Assert.Equal(TtsEngineDownloadState.NotDownloaded, status.State);
        Assert.False(status.CoreFilesPresent);
        Assert.Equal(0, status.DownloadedBytes);
        Assert.Equal(398_376_209L, status.TotalCoreBytes);
        Assert.Equal(0.0, status.ProgressFraction);
        Assert.Empty(status.InstalledVoices);
        Assert.Equal("", status.ErrorMessage);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_downloads_atomically_verifies_license_and_reports_progress()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "supertonic-3");
        var handler = ContentHandler(manifest);
        using var client = new HttpClient(handler);
        var logger = new TestListLogger();
        var store = CreateStore(modelDir, client, manifest, logger);
        var recorder = new ProgressRecorder();

        Assert.Equal(TtsEngineDownloadState.NotDownloaded, store.GetStatus().State);

        TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync(recorder, CancellationToken.None);

        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.True(status.CoreFilesPresent);
        Assert.Equal(manifest.TotalCoreBytes, status.DownloadedBytes);
        Assert.Equal(manifest.TotalCoreBytes, status.TotalCoreBytes);
        Assert.Equal(1.0, status.ProgressFraction);
        Assert.Equal(["F1"], status.InstalledVoices.ToArray());
        Assert.Equal("", status.ErrorMessage);

        foreach (SupertonicModelArtifact artifact in manifest.CoreFiles)
        {
            string path = store.GetCorePath(artifact.RelativePath);
            Assert.Equal(manifest.ContentByRelativePath[artifact.RelativePath], File.ReadAllBytes(path));
        }

        Assert.True(File.Exists(store.GetLicensePath()));
        Assert.Equal(
            manifest.ContentByRelativePath["voice_styles/F1.json"],
            File.ReadAllBytes(store.GetVoicePath("F1")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        var expectedUrls = manifest.CoreFiles.Select(static f => f.PrimaryUrl).ToList();
        expectedUrls.Add(manifest.Voices["F1"].PrimaryUrl);
        Assert.Equal(
            expectedUrls,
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
        Assert.True(logger.HasEntry(LogLevel.Information, "Downloaded Supertonic"));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_cached_verified_files_skip_http_and_report_complete()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "supertonic-3");
        Directory.CreateDirectory(modelDir);
        foreach (SupertonicModelArtifact artifact in manifest.CoreFiles)
        {
            string path = Path.Combine(
                modelDir,
                artifact.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, manifest.ContentByRelativePath[artifact.RelativePath]);
        }

        string f1Path = Path.Combine(modelDir, "voice_styles", "F1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(f1Path)!);
        File.WriteAllBytes(f1Path, manifest.ContentByRelativePath["voice_styles/F1.json"]);

        var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);
        var recorder = new ProgressRecorder();

        TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync(recorder, CancellationToken.None);

        Assert.Empty(handler.Requests);
        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.True(status.CoreFilesPresent);
        Assert.Equal(manifest.TotalCoreBytes, status.DownloadedBytes);
        Assert.Equal(1.0, status.ProgressFraction);
        Assert.Equal(["F1"], status.InstalledVoices.ToArray());
        Assert.Equal([1.0], recorder.Snapshot());
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_redownloads_corrupt_or_wrong_size_cached_files()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "supertonic-3");
        Directory.CreateDirectory(modelDir);
        foreach (SupertonicModelArtifact artifact in manifest.CoreFiles)
        {
            string path = Path.Combine(
                modelDir,
                artifact.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, manifest.ContentByRelativePath[artifact.RelativePath]);
        }

        string f1Path = Path.Combine(modelDir, "voice_styles", "F1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(f1Path)!);
        File.WriteAllBytes(f1Path, manifest.ContentByRelativePath["voice_styles/F1.json"]);

        SupertonicModelArtifact ttsJson = manifest.CoreFiles[1];
        byte[] corrupt = (byte[])manifest.ContentByRelativePath[ttsJson.RelativePath].Clone();
        corrupt[^1] ^= 0xFF;
        File.WriteAllBytes(storePath(modelDir, ttsJson), corrupt);

        SupertonicModelArtifact license = manifest.CoreFiles[2];
        File.WriteAllBytes(storePath(modelDir, license), [1, 2, 3]);

        var handler = ContentHandler(manifest);
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);

        TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync();

        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.Equal(
            [ttsJson.PrimaryUrl, license.PrimaryUrl],
            handler.Requests.Select(static r => r.RequestUri!.ToString()).ToArray());
        foreach (SupertonicModelArtifact artifact in manifest.CoreFiles)
        {
            Assert.Equal(
                manifest.ContentByRelativePath[artifact.RelativePath],
                File.ReadAllBytes(store.GetCorePath(artifact.RelativePath)));
        }
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_sha256_mismatch_throws_and_leaves_no_model()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "supertonic-3");
        var logger = new TestListLogger();
        byte[] wrong = (byte[])manifest.ContentByRelativePath["onnx/model.onnx"].Clone();
        wrong[^1] ^= 0x01;
        var handler = new AsyncStubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.Bytes(wrong)));
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest, logger);

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(
            () => store.EnsureCoreModelsAsync());

        Assert.Contains("SHA256 mismatch", error.Message, StringComparison.Ordinal);
        Assert.Contains(manifest.CoreFiles[0].Sha256, error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(store.GetCorePath("onnx/model.onnx")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        Assert.Equal(2, handler.Requests.Count);
        Assert.True(logger.HasEntry(LogLevel.Warning, "trying verified mirror"));

        TtsEngineDownloadStatus status = store.GetStatus();
        Assert.Equal(TtsEngineDownloadState.Error, status.State);
        Assert.False(status.CoreFilesPresent);
        Assert.Contains("SHA256 mismatch", status.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_falls_back_to_mirror_after_primary_failure()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "supertonic-3");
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

        TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync();

        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.Equal((manifest.CoreFiles.Count + 1) * 2, handler.Requests.Count);
        var expectedUrls = new List<string>();
        foreach (SupertonicModelArtifact artifact in manifest.CoreFiles)
        {
            expectedUrls.Add(artifact.PrimaryUrl);
            expectedUrls.Add(artifact.FallbackUrl!);
        }

        expectedUrls.Add(manifest.Voices["F1"].PrimaryUrl);
        expectedUrls.Add(manifest.Voices["F1"].FallbackUrl!);
        Assert.Equal(expectedUrls, handler.Requests.Select(static r => r.RequestUri!.ToString()).ToList());
        foreach (SupertonicModelArtifact artifact in manifest.CoreFiles)
        {
            Assert.Equal(
                manifest.ContentByRelativePath[artifact.RelativePath],
                File.ReadAllBytes(store.GetCorePath(artifact.RelativePath)));
        }

        Assert.Equal(
            manifest.ContentByRelativePath["voice_styles/F1.json"],
            File.ReadAllBytes(store.GetVoicePath("F1")));
        Assert.True(logger.HasEntry(LogLevel.Warning, "trying verified mirror"));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_falls_back_to_mirror_after_primary_hash_mismatch()
    {
        using var temp = new TempDirectory();
        byte[] content = MakePayload(512, 3);
        var artifact = new SupertonicModelArtifact(
            "onnx/model.onnx",
            "https://primary.test/onnx/model.onnx",
            "https://mirror.test/onnx/model.onnx",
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
        var store = new SupertonicModelStore(
            temp.Combine("supertonic-3"),
            client,
            null,
            [artifact],
            new Dictionary<string, SupertonicModelArtifact>());

        TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync();

        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.Equal(
            [artifact.PrimaryUrl, artifact.FallbackUrl!],
            handler.Requests.Select(static r => r.RequestUri!.ToString()).ToArray());
        Assert.Equal(content, File.ReadAllBytes(store.GetCorePath("onnx/model.onnx")));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_failure_without_mirror_throws_and_cleans_part()
    {
        using var temp = new TempDirectory();
        byte[] content = MakePayload(256, 1);
        var artifact = new SupertonicModelArtifact(
            "onnx/model.onnx",
            "https://primary.test/onnx/model.onnx",
            null,
            content.Length,
            Sha256Hex(content));
        string modelDir = temp.Combine("supertonic-3");
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var client = new HttpClient(handler);
        var store = new SupertonicModelStore(
            modelDir,
            client,
            null,
            [artifact],
            new Dictionary<string, SupertonicModelArtifact>());

        await Assert.ThrowsAsync<HttpRequestException>(() => store.EnsureCoreModelsAsync());

        Assert.Single(handler.Requests);
        Assert.False(File.Exists(store.GetCorePath("onnx/model.onnx")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        TtsEngineDownloadStatus status = store.GetStatus();
        Assert.Equal(TtsEngineDownloadState.Error, status.State);
        Assert.NotEqual("", status.ErrorMessage);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_retry_after_failure_recovers_and_clears_error()
    {
        using var temp = new TempDirectory();
        byte[] content = MakePayload(256, 1);
        var artifact = new SupertonicModelArtifact(
            "onnx/model.onnx",
            "https://primary.test/onnx/model.onnx",
            null,
            content.Length,
            Sha256Hex(content));
        string modelDir = temp.Combine("supertonic-3");
        bool healthy = false;
        var handler = new AsyncStubHttpMessageHandler((_, _) => Task.FromResult(
            healthy
                ? StubHttpMessageHandler.Bytes(content)
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var client = new HttpClient(handler);
        var store = new SupertonicModelStore(
            modelDir,
            client,
            null,
            [artifact],
            new Dictionary<string, SupertonicModelArtifact>());
        var recorder = new ProgressRecorder();

        await Assert.ThrowsAsync<HttpRequestException>(() => store.EnsureCoreModelsAsync());
        Assert.Equal(TtsEngineDownloadState.Error, store.GetStatus().State);

        healthy = true;
        TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync(recorder);

        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.Equal("", status.ErrorMessage);
        Assert.Equal(1.0, recorder.Snapshot()[^1]);
        List<double> values = recorder.Snapshot();
        for (int i = 1; i < values.Count; i++)
        {
            Assert.True(values[i] > values[i - 1], "Progress must be strictly monotonic.");
        }

        Assert.Equal(content, File.ReadAllBytes(store.GetCorePath("onnx/model.onnx")));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_size_mismatch_throws_and_cleans_part()
    {
        using var temp = new TempDirectory();
        byte[] expected = MakePayload(512, 2);
        byte[] shorter = MakePayload(256, 2);
        var artifact = new SupertonicModelArtifact(
            "onnx/model.onnx",
            "https://primary.test/onnx/model.onnx",
            null,
            expected.Length,
            Sha256Hex(expected));
        string modelDir = temp.Combine("supertonic-3");
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Bytes(shorter));
        using var client = new HttpClient(handler);
        var store = new SupertonicModelStore(
            modelDir,
            client,
            null,
            [artifact],
            new Dictionary<string, SupertonicModelArtifact>());

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(
            () => store.EnsureCoreModelsAsync());

        Assert.Contains("size mismatch", error.Message, StringComparison.Ordinal);
        Assert.Contains("expected 512 bytes, got 256", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(store.GetCorePath("onnx/model.onnx")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_cancellation_cleans_part_and_propagates()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "supertonic-3");
        var handler = new HangingDownloadHandler();
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);
        using var cts = new CancellationTokenSource();

        Task<TtsEngineDownloadStatus> download = store.EnsureCoreModelsAsync(ct: cts.Token);
        await handler.Started.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEmpty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        Assert.False(File.Exists(store.GetCorePath("onnx/model.onnx")));

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);

        Assert.False(File.Exists(store.GetCorePath("onnx/model.onnx")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        Assert.Equal(TtsEngineDownloadState.NotDownloaded, store.GetStatus().State);
    }

    [Fact]
    public async Task CancelActiveDownload_aborts_inflight_download_and_cleans_part()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "supertonic-3");
        var handler = new HangingDownloadHandler();
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);

        Task<TtsEngineDownloadStatus> download = store.EnsureCoreModelsAsync();
        await handler.Started.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEmpty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));

        store.CancelActiveDownload();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);

        Assert.False(File.Exists(store.GetCorePath("onnx/model.onnx")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        Assert.Equal(TtsEngineDownloadState.NotDownloaded, store.GetStatus().State);
    }

    [Fact]
    public async Task EnsureVoiceAsync_downloads_lazily_once_and_reports_installed_voices()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "supertonic-3");
        var handler = ContentHandler(manifest);
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);
        var recorder = new ProgressRecorder();

        string f1Path = await store.EnsureVoiceAsync(" f1 ", recorder);

        Assert.Equal(Path.Combine(store.VoiceStylesDirectory, "F1.json"), f1Path);
        Assert.Equal(manifest.ContentByRelativePath["voice_styles/F1.json"], File.ReadAllBytes(f1Path));
        Assert.Single(handler.Requests);
        Assert.Equal(manifest.Voices["F1"].PrimaryUrl, handler.Requests[0].RequestUri!.ToString());
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
        Assert.All(recorder.Snapshot(), value => Assert.InRange(value, 0.0, 1.0));
        Assert.Equal(1.0, recorder.Snapshot()[^1]);

        TtsEngineDownloadStatus status = store.GetStatus();
        Assert.Equal(TtsEngineDownloadState.NotDownloaded, status.State);
        Assert.False(status.CoreFilesPresent);
        Assert.Equal(["F1"], status.InstalledVoices.ToArray());
        foreach (SupertonicModelArtifact core in manifest.CoreFiles)
        {
            Assert.False(File.Exists(store.GetCorePath(core.RelativePath)));
        }

        string cachedPath = await store.EnsureVoiceAsync("F1");
        Assert.Equal(f1Path, cachedPath);
        Assert.Single(handler.Requests);

        string m1Path = await store.EnsureVoiceDownloadedAsync("  M1  ");
        Assert.Equal(Path.Combine(store.VoiceStylesDirectory, "M1.json"), m1Path);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(
            manifest.Voices["M1"].PrimaryUrl,
            handler.Requests[1].RequestUri!.ToString());
        Assert.Equal(["F1", "M1"], store.GetStatus().InstalledVoices.ToArray());
    }

    [Fact]
    public async Task EnsureVoiceAsync_unknown_voice_throws_without_http()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = CreateStore(temp.Combine("supertonic-3"), client, manifest);

        ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(
            () => store.EnsureVoiceAsync("M6"));

        Assert.Contains("Unknown Supertonic voice 'M6'", error.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.EnsureVoiceAsync("   "));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task EnsureVoiceAsync_falls_back_to_mirror_after_primary_failure()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        SupertonicModelArtifact f1 = manifest.Voices["F1"];
        byte[] f1Content = manifest.ContentByRelativePath[f1.RelativePath];
        var logger = new TestListLogger();
        var handler = new AsyncStubHttpMessageHandler((request, _) =>
        {
            string url = request.RequestUri!.ToString();
            if (url == f1.FallbackUrl)
            {
                return Task.FromResult(StubHttpMessageHandler.Bytes(f1Content));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
        });
        using var client = new HttpClient(handler);
        var store = CreateStore(temp.Combine("supertonic-3"), client, manifest, logger);

        string path = await store.EnsureVoiceAsync("F1");

        Assert.Equal(f1Content, File.ReadAllBytes(path));
        Assert.Equal([f1.PrimaryUrl, f1.FallbackUrl!], handler.Requests.Select(static r => r.RequestUri!.ToString()).ToArray());
        Assert.True(logger.HasEntry(LogLevel.Warning, "trying verified mirror"));
    }

    [Fact]
    public async Task EnsureCoreAndDefaultVoiceAsync_prefetches_f1_with_combined_progress()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "supertonic-3");
        var handler = ContentHandler(manifest);
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);
        var recorder = new ProgressRecorder();

        Assert.Equal("F1", store.DefaultVoiceId);

        TtsEngineDownloadStatus status = await store.EnsureCoreAndDefaultVoiceAsync(recorder);

        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.True(status.CoreFilesPresent);
        Assert.Equal(manifest.TotalCoreBytes, status.DownloadedBytes);
        Assert.Equal(["F1"], status.InstalledVoices.ToArray());
        Assert.False(File.Exists(store.GetVoicePath("M1")));
        Assert.True(File.Exists(store.GetVoicePath("F1")));
        Assert.Equal(store.LicensePath, store.GetLicensePath());
        Assert.True(File.Exists(store.GetLicensePath()));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));

        var expectedUrls = manifest.CoreFiles.Select(static artifact => artifact.PrimaryUrl).ToList();
        expectedUrls.Add(manifest.Voices["F1"].PrimaryUrl);
        Assert.Equal(expectedUrls, handler.Requests.Select(static r => r.RequestUri!.ToString()).ToList());

        List<double> values = recorder.Snapshot();
        Assert.True(values.Count >= 3, "Expected combined core plus default voice progress values.");
        Assert.All(values, value => Assert.InRange(value, 0.0, 1.0));
        for (int i = 1; i < values.Count; i++)
        {
            Assert.True(values[i] > values[i - 1], "Progress must be strictly monotonic.");
        }

        Assert.Contains(values, value => value > 0.8 && value < 1.0);
        Assert.Equal(1.0, values[^1]);
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_concurrent_calls_share_single_download()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "supertonic-3");
        var handler = new AsyncStubHttpMessageHandler(async (request, token) =>
        {
            await Task.Delay(50, token).ConfigureAwait(false);
            return StubHttpMessageHandler.Bytes(manifest.UrlContent[request.RequestUri!.ToString()]);
        });
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);

        TtsEngineDownloadStatus[] statuses = await Task.WhenAll(
            store.EnsureCoreModelsAsync(),
            store.EnsureCoreModelsAsync());

        Assert.All(statuses, static status => Assert.Equal(TtsEngineDownloadState.Ready, status.State));
        Assert.Equal(manifest.CoreFiles.Count + 1, handler.Requests.Count);
        Assert.Empty(Directory.GetFiles(modelDir, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EnsureCoreModelsAsync_sweeps_stale_part_files_and_keeps_recent_ones()
    {
        using var temp = new TempDirectory();
        SyntheticManifest manifest = BuildSyntheticManifest();
        string modelDir = temp.Combine("models", "supertonic-3");
        Directory.CreateDirectory(modelDir);
        string stale = Path.Combine(modelDir, $"model.onnx.stale.{Guid.NewGuid():N}.part");
        string recent = Path.Combine(modelDir, $"model.onnx.recent.{Guid.NewGuid():N}.part");
        File.WriteAllBytes(stale, [1, 2, 3]);
        File.WriteAllBytes(recent, [1, 2, 3]);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow - TimeSpan.FromMinutes(11));
        File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddMinutes(-1));
        var handler = ContentHandler(manifest);
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, manifest);

        TtsEngineDownloadStatus status = await store.EnsureCoreModelsAsync();

        Assert.Equal(TtsEngineDownloadState.Ready, status.State);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(recent));
    }

    private static string storePath(string modelDir, SupertonicModelArtifact artifact) =>
        Path.Combine(modelDir, artifact.RelativePath.Replace('/', Path.DirectorySeparatorChar));

    private static SupertonicModelStore CreateStore(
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

    private static SyntheticManifest BuildSyntheticManifest()
    {
        byte[] model = MakePayload(512, 1);
        byte[] ttsJson = MakePayload(64, 2);
        byte[] license = MakePayload(16, 3);
        byte[] f1 = MakePayload(128, 4);
        byte[] m1 = MakePayload(96, 5);

        SupertonicModelArtifact[] core =
        [
            Artifact("onnx/model.onnx", model),
            Artifact("onnx/tts.json", ttsJson),
            Artifact("LICENSE", license),
        ];

        var voices = new Dictionary<string, SupertonicModelArtifact>(StringComparer.Ordinal)
        {
            ["F1"] = Artifact("voice_styles/F1.json", f1),
            ["M1"] = Artifact("voice_styles/M1.json", m1),
        };

        var contentByRelativePath = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["onnx/model.onnx"] = model,
            ["onnx/tts.json"] = ttsJson,
            ["LICENSE"] = license,
            ["voice_styles/F1.json"] = f1,
            ["voice_styles/M1.json"] = m1,
        };

        var urlContent = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (SupertonicModelArtifact artifact in core.Concat(voices.Values))
        {
            byte[] content = contentByRelativePath[artifact.RelativePath];
            urlContent[artifact.PrimaryUrl] = content;
            if (artifact.FallbackUrl is not null)
            {
                urlContent[artifact.FallbackUrl] = content;
            }
        }

        return new SyntheticManifest(
            core,
            voices,
            contentByRelativePath,
            urlContent,
            core.Sum(static artifact => artifact.SizeBytes));
    }

    private static SupertonicModelArtifact Artifact(string relativePath, byte[] content) =>
        new(
            relativePath,
            "https://primary.test/" + relativePath,
            "https://mirror.test/" + relativePath,
            content.Length,
            Sha256Hex(content));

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
        IReadOnlyList<SupertonicModelArtifact> CoreFiles,
        IReadOnlyDictionary<string, SupertonicModelArtifact> Voices,
        IReadOnlyDictionary<string, byte[]> ContentByRelativePath,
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

public sealed class SupertonicCudaRuntimeBootstrapTests
{
    [Theory]
    [InlineData("cuda", "supertonic", false)]
    [InlineData(" CUDA ", "supertonic", false)]
    [InlineData("cuda", " SUPERTONIC ", false)]
    [InlineData("cuda", "kokoro", true)]
    [InlineData("cuda", "", true)]
    [InlineData("cuda", "unknown_engine", true)]
    [InlineData("cpu", "supertonic", false)]
    public void RequiresCudnn9_is_false_when_supertonic_is_active(
        string ttsDevice,
        string ttsEngine,
        bool expected)
    {
        Assert.Equal(expected, CudaRuntimeBootstrap.RequiresCudnn9(ttsDevice, ttsEngine));
    }

    [Theory]
    [InlineData("cpu", "cuda", "supertonic", false)]
    [InlineData("cpu", "cuda", " SUPERTONIC ", false)]
    [InlineData("cuda", "cuda", "supertonic", true)]
    [InlineData("cuda", "cpu", "supertonic", true)]
    [InlineData("cpu", "cuda", "kokoro", true)]
    [InlineData("cpu", "cpu", "kokoro", false)]
    [InlineData("cpu", "cuda", "", true)]
    public void RequiresCudaRuntime_ignores_tts_device_when_supertonic_is_active(
        string sttDevice,
        string ttsDevice,
        string ttsEngine,
        bool expected)
    {
        Assert.Equal(expected, CudaRuntimeBootstrap.RequiresCudaRuntime(sttDevice, ttsDevice, ttsEngine));
    }

    [Fact]
    public void SpeechPaths_supertonic_models_directory_is_local_app_data_models_supertonic_3()
    {
        Assert.EndsWith(
            Path.Combine("game-copilot", "models", "supertonic-3"),
            SpeechPaths.SupertonicModelsDirectory,
            StringComparison.OrdinalIgnoreCase);
    }
}
