using Backseat.Core.Contracts;
using Backseat.Speech;
using Backseat.Speech.PocketTts;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class PocketVoiceCatalogTests
{
    [Fact]
    public void Catalog_exposes_ten_curated_voices_aligned_with_engine_catalog()
    {
        var catalog = new PocketVoiceCatalog();

        Assert.Equal(10, PocketVoiceCatalog.Options.Count);
        Assert.Equal(10, PocketVoiceCatalog.Voices.Count);
        Assert.Equal(10, PocketVoiceCatalog.VoiceIds.Count);
        Assert.Equal("alba", PocketVoiceCatalog.DefaultVoiceId);
        Assert.Equal("alba", catalog.DefaultVoice);
        Assert.Equal(TtsEngineCatalog.DefaultPocketVoice, PocketVoiceCatalog.DefaultVoiceId);
        Assert.Equal(TtsEngineCatalog.PocketVoiceIds, PocketVoiceCatalog.VoiceIds);
        Assert.Equal(TtsEngineCatalog.PocketVoiceIds, PocketVoiceCatalog.Options.Select(o => o.Id).ToArray());

        for (int index = 0; index < TtsEngineCatalog.PocketVoices.Count; index++)
        {
            TtsVoiceDescriptor descriptor = TtsEngineCatalog.PocketVoices[index];
            VoiceOption option = PocketVoiceCatalog.Options[index];
            Assert.Equal(descriptor.Id, option.Id);
            Assert.Equal(descriptor.Label, option.Label);
            Assert.Equal(index == 0, descriptor.IsDefault);
        }

        Assert.Equal(PocketVoiceCatalog.Options, catalog.ListVoices());
        Assert.Equal(PocketVoiceCatalog.Options, catalog.ListVoices("marius"));
        Assert.Equal(PocketVoiceCatalog.Options, catalog.ListVoices("unknown"));
        Assert.True(PocketVoiceCatalog.IsKnownVoice("ALBA"));
        Assert.False(PocketVoiceCatalog.IsKnownVoice("cosette"));
        Assert.False(PocketVoiceCatalog.IsKnownVoice(null));
        Assert.Equal("marius", PocketVoiceCatalog.NormalizeVoiceId(" MARIUS "));
        Assert.Equal("alba", PocketVoiceCatalog.NormalizeVoiceId("cosette"));
        Assert.Equal("alba", PocketVoiceCatalog.NormalizeVoiceId(null));
        Assert.Equal("marius", PocketVoiceCatalog.GetVoice("marius").Id);
        Assert.Equal("alba", PocketVoiceCatalog.GetVoice("unknown").Id);
    }

    [Fact]
    public void Loader_loads_voice_safetensors_into_six_layers_and_restores_nan_padded_cache()
    {
        using var temp = new TempDirectory();
        string path = PocketVoiceTestData.WriteVoiceFile(
            temp.Combine("voices"),
            "alba",
            cacheLength: 3,
            offsetBase: 0);
        var manager = new FakePocketTtsModelManager
        {
            VoicePathResolver = _ => path,
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                ["alba", "marius"]),
        };
        var loader = new PocketVoiceStateLoader(manager, _ => path);

        Assert.Equal(10, loader.CuratedVoices.Count);
        Assert.Equal(PocketVoiceCatalog.Voices, loader.CuratedVoices);
        Assert.Equal(PocketVoiceCatalog.Options, loader.CuratedVoiceOptions);
        Assert.Equal(["alba", "marius"], loader.ListInstalledVoices());
        Assert.Equal(SpeechPaths.PocketTtsModelsDirectory, loader.ModelDirectory);

        PocketVoiceState state = loader.Load("alba");

        Assert.Equal("alba", state.VoiceId);
        Assert.Equal(3, state.CacheLength);
        Assert.Equal(6, state.LayerCaches.Count);
        Assert.Equal(6, state.LayerOffsets.Count);
        Assert.Equal(2 * 3 * 16 * 64, state.CacheElementsPerLayer);
        for (int layer = 0; layer < 6; layer++)
        {
            Assert.Equal(layer + 1, state.GetLayerOffset(layer));
            Assert.Equal(2 * 3 * 16 * 64, state.LayerCaches[layer].Length);
            for (int k = 0; k < 2; k++)
            {
                for (int position = 0; position < 3; position++)
                {
                    for (int inner = 0; inner < 16 * 64; inner++)
                    {
                        int index = ((k * 3 + position) * 16 * 64) + inner;
                        Assert.Equal(
                            PocketVoiceTestData.Value(layer, k, position, inner),
                            state.LayerCaches[layer][index]);
                    }
                }
            }
        }

        int targetLength = PocketVoiceState.TargetCacheLength;
        float[] target = new float[2 * targetLength * 16 * 64];
        state.RestoreLayerCache(2, target);
        for (int k = 0; k < 2; k++)
        {
            for (int position = 0; position < 3; position++)
            {
                for (int inner = 0; inner < 16 * 64; inner++)
                {
                    int targetIndex = ((k * targetLength + position) * 16 * 64) + inner;
                    Assert.Equal(
                        PocketVoiceTestData.Value(2, k, position, inner),
                        target[targetIndex]);
                }
            }

            Assert.True(float.IsNaN(target[((k * targetLength + 3) * 16 * 64)]));
            Assert.True(float.IsNaN(target[((k * targetLength + targetLength - 1) * 16 * 64)]));
        }

        target.AsSpan().Fill(5f);
        state.CopyLayerCachePrefix(4, target);
        Assert.Equal(PocketVoiceTestData.Value(4, 0, 0, 0), target[0]);
        Assert.Equal(PocketVoiceTestData.Value(4, 1, 2, 1023), target[((targetLength + 2) * 16 * 64) + 1023]);
        Assert.Equal(5f, target[(3 * 16 * 64)]);
        Assert.Equal(5f, target[((targetLength + 3) * 16 * 64)]);
    }

    [Fact]
    public async Task Loader_EnsureAndLoadAsync_normalizes_voice_and_uses_model_manager()
    {
        using var temp = new TempDirectory();
        string path = PocketVoiceTestData.WriteVoiceFile(temp.Combine("voices"), "default", 3);
        var manager = new FakePocketTtsModelManager { VoicePathResolver = _ => path };
        var loader = new PocketVoiceStateLoader(manager);

        PocketVoiceState first = await loader.EnsureAndLoadAsync(" MARIUS ");
        PocketVoiceState second = await loader.EnsureAndLoadAsync("cosette");

        Assert.Equal("marius", first.VoiceId);
        Assert.Equal("alba", second.VoiceId);
        Assert.Equal(["marius", "alba"], manager.RequestedVoices);
        Assert.Equal(2, manager.EnsureVoiceCalls);
        Assert.EndsWith(Path.Combine("voices", "alba.safetensors"), loader.GetVoicePath("cosette"));
    }

    [Fact]
    public void Loader_TryLoadCached_returns_null_when_missing_and_Load_throws()
    {
        using var temp = new TempDirectory();
        string missing = temp.Combine("voices", "alba.safetensors");
        var manager = new FakePocketTtsModelManager();
        var loader = new PocketVoiceStateLoader(manager, _ => missing);

        Assert.Null(loader.TryLoadCached("alba"));
        Assert.Throws<FileNotFoundException>(() => loader.Load("alba"));
    }

    [Fact]
    public void Loader_rejects_invalid_voice_safetensors()
    {
        using var temp = new TempDirectory();
        string missingLayers = temp.Combine("missing.safetensors");
        File.WriteAllBytes(
            missingLayers,
            SafetensorsTestBuilder.Build(
                new Dictionary<string, (string DType, long[] Shape, byte[] Data)>
                {
                    ["transformer.layers.0.self_attn/cache"] = (
                        "F32",
                        [2, 1, 1, 16, 64],
                        SafetensorsTestBuilder.Float32Bytes(new float[2 * 16 * 64])),
                }));
        Assert.Throws<InvalidDataException>(
            () => PocketVoiceStateLoader.LoadBytes(File.ReadAllBytes(missingLayers)));

        string wrongOffset = temp.Combine("wrong-offset.safetensors");
        var tensors = new Dictionary<string, (string DType, long[] Shape, byte[] Data)>();
        for (int layer = 0; layer < 6; layer++)
        {
            tensors[$"transformer.layers.{layer}.self_attn/cache"] = (
                "F32",
                [2, 1, 1, 16, 64],
                SafetensorsTestBuilder.Float32Bytes(new float[2 * 16 * 64]));
            tensors[$"transformer.layers.{layer}.self_attn/offset"] = (
                "I64",
                [1],
                SafetensorsTestBuilder.Int64Bytes(-1));
        }

        File.WriteAllBytes(wrongOffset, SafetensorsTestBuilder.Build(tensors));
        Assert.Throws<InvalidDataException>(
            () => PocketVoiceStateLoader.LoadBytes(File.ReadAllBytes(wrongOffset)));

        string wrongShape = temp.Combine("wrong-shape.safetensors");
        var wrongShapeTensors = new Dictionary<string, (string DType, long[] Shape, byte[] Data)>();
        for (int layer = 0; layer < 6; layer++)
        {
            wrongShapeTensors[$"transformer.layers.{layer}.self_attn/cache"] = (
                "F32",
                [2, 1, 1, 8, 64],
                SafetensorsTestBuilder.Float32Bytes(new float[2 * 8 * 64]));
            wrongShapeTensors[$"transformer.layers.{layer}.self_attn/offset"] = (
                "I64",
                [1],
                SafetensorsTestBuilder.Int64Bytes(0));
        }

        File.WriteAllBytes(wrongShape, SafetensorsTestBuilder.Build(wrongShapeTensors));
        Assert.Throws<InvalidDataException>(
            () => PocketVoiceStateLoader.LoadBytes(File.ReadAllBytes(wrongShape)));
    }

    [Fact]
    public void Loader_falls_back_to_default_voices_path_for_non_store_manager()
    {
        using var temp = new TempDirectory();
        string path = PocketVoiceTestData.WriteVoiceFile(temp.Combine("voices"), "alba", 1);
        var manager = new FakePocketTtsModelManager { VoicePathResolver = _ => path };
        var loader = new PocketVoiceStateLoader(manager);

        Assert.Equal(PocketVoiceCatalog.DefaultVoiceId, PocketVoiceCatalog.DefaultVoiceId);
        Assert.Equal(
            Path.Combine(
                SpeechPaths.PocketTtsModelsDirectory,
                "voices",
                "alba.safetensors"),
            loader.GetVoicePath("alba"));
        Assert.Equal("alba", loader.LoadFile(path, "alba").VoiceId);
    }

    [Fact]
    public void Loader_uses_store_paths_when_manager_is_model_store()
    {
        using var temp = new TempDirectory();
        var store = new PocketTtsModelStore(temp.Combine("pocket-tts"));
        string storePath = store.GetVoicePath("alba");
        string? voiceDirectory = Path.GetDirectoryName(storePath);
        Assert.NotNull(voiceDirectory);
        _ = PocketVoiceTestData.WriteVoiceFile(voiceDirectory!, "alba", 1);
        var loader = new PocketVoiceStateLoader(store);

        Assert.Equal(storePath, loader.GetVoicePath("alba"));
        Assert.Equal(store.ModelDirectory, loader.ModelDirectory);
        PocketVoiceState? cached = loader.TryLoadCached("alba");
        Assert.NotNull(cached);
        Assert.Equal("alba", cached!.VoiceId);
        Assert.Equal("alba", loader.Load("alba").VoiceId);
    }
}

internal static class PocketVoiceTestData
{
    public const int HeadCount = 16;
    public const int HeadDim = 64;
    public const int InnerLength = HeadCount * HeadDim;

    public static float Value(int layer, int k, int position, int inner) =>
        (layer * 1_000_000) + (k * 500_000) + (position * 2_000) + inner;

    public static string WriteVoiceFile(
        string directory,
        string voiceId,
        int cacheLength = 3,
        long offsetBase = 0)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"{voiceId}.safetensors");
        var tensors = new Dictionary<string, (string DType, long[] Shape, byte[] Data)>();
        for (int layer = 0; layer < PocketVoiceState.LayerCount; layer++)
        {
            float[] cache = new float[2 * cacheLength * InnerLength];
            for (int k = 0; k < 2; k++)
            {
                for (int position = 0; position < cacheLength; position++)
                {
                    for (int inner = 0; inner < InnerLength; inner++)
                    {
                        int index = ((k * cacheLength + position) * InnerLength) + inner;
                        cache[index] = Value(layer, k, position, inner);
                    }
                }
            }

            tensors[$"transformer.layers.{layer}.self_attn/cache"] = (
                "F32",
                [2, 1, cacheLength, HeadCount, HeadDim],
                SafetensorsTestBuilder.Float32Bytes(cache));
            tensors[$"transformer.layers.{layer}.self_attn/offset"] = (
                "I64",
                [1],
                SafetensorsTestBuilder.Int64Bytes(offsetBase + layer + 1));
        }

        File.WriteAllBytes(path, SafetensorsTestBuilder.Build(tensors));
        return path;
    }
}

internal sealed class FakePocketTtsModelManager : IPocketTtsModelManager
{
    public PocketTtsModelStatus Status { get; set; } = new(
        PocketTtsDownloadState.Ready,
        true,
        0,
        0,
        1.0,
        []);

    public Func<string, string>? VoicePathResolver { get; set; }

    public string? VoicePath { get; set; }

    public Exception? CoreException { get; set; }

    public Exception? VoiceException { get; set; }

    public int EnsureCoreCalls { get; private set; }

    public int EnsureVoiceCalls { get; private set; }

    public IProgress<double>? LastCoreProgress { get; private set; }

    public IProgress<double>? LastVoiceProgress { get; private set; }

    public List<string> RequestedVoices { get; } = [];

    public PocketTtsModelStatus GetStatus() => Status;

    public Task<PocketTtsModelStatus> EnsureCoreModelsAsync(
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        EnsureCoreCalls++;
        LastCoreProgress = progress;
        if (CoreException is not null)
        {
            return Task.FromException<PocketTtsModelStatus>(CoreException);
        }

        ct.ThrowIfCancellationRequested();
        progress?.Report(1.0);
        return Task.FromResult(Status with
        {
            State = PocketTtsDownloadState.Ready,
            CoreFilesPresent = true,
            ProgressFraction = 1.0,
        });
    }

    public Task<string> EnsureVoiceAsync(
        string voiceId,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        EnsureVoiceCalls++;
        LastVoiceProgress = progress;
        RequestedVoices.Add(voiceId);
        if (VoiceException is not null)
        {
            return Task.FromException<string>(VoiceException);
        }

        ct.ThrowIfCancellationRequested();
        string? path = VoicePathResolver?.Invoke(voiceId) ?? VoicePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return Task.FromException<string>(
                new FileNotFoundException($"Voice '{voiceId}' is not downloaded.", voiceId));
        }

        progress?.Report(1.0);
        return Task.FromResult(path);
    }

    public void CancelActiveDownload()
    {
    }
}
