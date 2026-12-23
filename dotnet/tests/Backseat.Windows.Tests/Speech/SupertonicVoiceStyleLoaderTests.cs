using System.Globalization;
using System.Text;
using Backseat.Core.Contracts;
using Backseat.Speech;
using Backseat.Speech.Supertonic;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class SupertonicVoiceStyleLoaderTests
{
    [Fact]
    public void Parses_valid_voice_style_tensors_with_exact_shapes()
    {
        SupertonicVoiceStyle style = SupertonicVoiceStyleLoader.ParseJson(
            SupertonicTestData.SequentialStyleJson(),
            "f1");

        Assert.Equal("F1", style.VoiceId);
        Assert.Equal(12_800, style.Ttl.Length);
        Assert.Equal(128, style.Dp.Length);
        Assert.Equal([1, 50, 256], SupertonicVoiceStyle.TtlShape);
        Assert.Equal([1, 8, 16], SupertonicVoiceStyle.DpShape);

        Assert.Equal(0f, style.Ttl[0]);
        Assert.Equal(255f, style.Ttl[255]);
        Assert.Equal(256f, style.Ttl[256]);
        Assert.Equal(12_799f, style.Ttl[^1]);
        Assert.Equal(0f, style.Dp[0]);
        Assert.Equal(15f, style.Dp[15]);
        Assert.Equal(16f, style.Dp[16]);
        Assert.Equal(127f, style.Dp[^1]);
    }

    public static TheoryData<string, string> MalformedStyleCases => new()
    {
        { "invalid_json", "{" },
        { "root_array", "[]" },
        { "missing_style_ttl", SupertonicTestData.ConstantStyleJson().Replace("\"style_ttl\"", "\"style_missing\"", StringComparison.Ordinal) },
        { "missing_style_dp", SupertonicTestData.ConstantStyleJson().Replace("\"style_dp\"", "\"style_missing\"", StringComparison.Ordinal) },
        { "wrong_type", SupertonicTestData.ConstantStyleJson().Replace("\"type\":\"float32\"", "\"type\":\"float16\"", StringComparison.Ordinal) },
        { "wrong_ttl_dims", SupertonicTestData.ConstantStyleJson().Replace("[1,50,256]", "[1,50,128]", StringComparison.Ordinal) },
        { "wrong_dp_dims", SupertonicTestData.ConstantStyleJson().Replace("[1,8,16]", "[1,8,15]", StringComparison.Ordinal) },
        { "too_few_ttl_rows", SupertonicTestData.ConstantStyleJson().Replace("[1,50,256]", "[1,49,256]", StringComparison.Ordinal) },
        { "non_numeric_data", "{\"style_ttl\":{\"dims\":[1,50,256],\"type\":\"float32\",\"data\":[[[\"x\"]]]},\"style_dp\":{\"dims\":[1,8,16],\"type\":\"float32\",\"data\":[[[0.5]]]}}" },
        { "short_row", "{\"style_ttl\":{\"dims\":[1,50,256],\"type\":\"float32\",\"data\":[[[0.5]]]},\"style_dp\":{\"dims\":[1,8,16],\"type\":\"float32\",\"data\":[[[0.5]]]}}" },
        { "empty_object", "{}" },
    };

    [Theory]
    [MemberData(nameof(MalformedStyleCases))]
    public void Rejects_malformed_or_mismatched_style_files(string caseName, string json)
    {
        Assert.False(string.IsNullOrWhiteSpace(caseName));
        Assert.Throws<InvalidDataException>(() => SupertonicVoiceStyleLoader.ParseJson(json));
    }

    [Fact]
    public void LoadFile_caches_by_voice_and_file_write_time_and_reloads_after_change()
    {
        using var temp = new TempDirectory("backseat-supertonic-style");
        string path = temp.Combine("voice_styles", "F1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, SupertonicTestData.CustomStyleJson(0.25f, 0.5f));
        var loader = new SupertonicVoiceStyleLoader(new FakeSupertonicModelManager());

        SupertonicVoiceStyle first = loader.LoadFile(path, "F1");
        SupertonicVoiceStyle second = loader.LoadFile(path, "f1");

        Assert.Same(first, second);
        Assert.Equal("F1", first.VoiceId);
        Assert.Equal(0.25f, first.Ttl[0]);
        Assert.Equal(0.5f, first.Dp[0]);

        File.WriteAllText(path, SupertonicTestData.CustomStyleJson(0.75f, 0.125f));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(10));

        SupertonicVoiceStyle third = loader.LoadFile(path, "F1");

        Assert.NotSame(first, third);
        Assert.Equal(0.75f, third.Ttl[0]);
        Assert.Equal(0.125f, third.Dp[0]);
    }

    [Fact]
    public void TryLoadCached_and_Load_handle_missing_files_and_voice_normalization()
    {
        using var temp = new TempDirectory("backseat-supertonic-style");
        string directory = temp.Combine("voice_styles");
        Directory.CreateDirectory(directory);
        string m1Path = Path.Combine(directory, "M1.json");
        var manager = new FakeSupertonicModelManager
        {
            VoicePathResolver = voiceId => Path.Combine(directory, $"{voiceId}.json"),
        };
        var loader = new SupertonicVoiceStyleLoader(manager, manager.VoicePathResolver);

        Assert.Null(loader.TryLoadCached("m1"));
        Assert.Throws<FileNotFoundException>(() => loader.Load("m1"));
        Assert.Equal(m1Path, loader.GetVoicePath(" m1 "));

        File.WriteAllText(m1Path, SupertonicTestData.ConstantStyleJson());

        SupertonicVoiceStyle cached = Assert.IsType<SupertonicVoiceStyle>(loader.TryLoadCached(" m1 "));
        SupertonicVoiceStyle loaded = loader.Load("m1");

        Assert.Same(cached, loaded);
        Assert.Equal("M1", loaded.VoiceId);
        Assert.Equal(0.25f, loaded.Ttl[0]);
        Assert.Equal(0.5f, loaded.Dp[0]);
    }

    [Fact]
    public void Model_directory_and_voice_path_follow_supertonic_store_layout()
    {
        using var temp = new TempDirectory("backseat-supertonic-style");
        string modelDirectory = temp.Combine("models", "supertonic-3");
        var store = new SupertonicModelStore(modelDirectory);
        var loader = new SupertonicVoiceStyleLoader(store);

        Assert.Equal(modelDirectory, loader.ModelDirectory);
        Assert.Equal(
            Path.Combine(modelDirectory, "voice_styles", "F1.json"),
            loader.GetVoicePath("f1"));
        Assert.Equal(
            Path.Combine(modelDirectory, "voice_styles", "M1.json"),
            loader.GetVoicePath("m1"));
    }

    [Fact]
    public async Task EnsureAndLoadAsync_loads_cached_voice_without_download_and_downloads_missing_voice()
    {
        using var temp = new TempDirectory("backseat-supertonic-style");
        string directory = temp.Combine("voice_styles");
        Directory.CreateDirectory(directory);
        string f1Path = Path.Combine(directory, "F1.json");
        File.WriteAllText(f1Path, SupertonicTestData.CustomStyleJson(0.5f, 0.25f));

        var manager = new FakeSupertonicModelManager
        {
            VoicePathResolver = voiceId => Path.Combine(directory, $"{voiceId}.json"),
        };
        manager.EnsureVoiceBehavior = (voiceId, progress, ct) =>
        {
            string path = manager.VoicePathResolver(voiceId);
            File.WriteAllText(path, SupertonicTestData.CustomStyleJson(1.0f, 0.75f));
            progress?.Report(1.0);
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(path);
        };
        var loader = new SupertonicVoiceStyleLoader(manager, manager.VoicePathResolver);
        var progress = new ProgressRecorder();

        SupertonicVoiceStyle cached = await loader.EnsureAndLoadAsync("F1", progress, CancellationToken.None);

        Assert.Equal(0, manager.EnsureVoiceCalls);
        Assert.Empty(manager.RequestedVoices);
        Assert.Equal(0.5f, cached.Ttl[0]);
        Assert.Equal(0.25f, cached.Dp[0]);
        Assert.Empty(progress.Values);

        SupertonicVoiceStyle downloaded = await loader.EnsureAndLoadAsync("m1", progress, CancellationToken.None);

        Assert.Equal(1, manager.EnsureVoiceCalls);
        Assert.Equal(["M1"], manager.RequestedVoices);
        Assert.Same(progress, manager.LastVoiceProgress);
        Assert.Equal("M1", downloaded.VoiceId);
        Assert.Equal(1.0f, downloaded.Ttl[0]);
        Assert.Equal(0.75f, downloaded.Dp[0]);
    }

    [Fact]
    public async Task EnsureAndLoadAsync_propagates_voice_errors_and_honors_cancellation()
    {
        using var temp = new TempDirectory("backseat-supertonic-style");
        string directory = temp.Combine("voice_styles");
        var manager = new FakeSupertonicModelManager
        {
            VoicePathResolver = voiceId => Path.Combine(directory, $"{voiceId}.json"),
            VoiceException = new IOException("voice download failed"),
        };
        var loader = new SupertonicVoiceStyleLoader(manager, manager.VoicePathResolver);

        await Assert.ThrowsAsync<IOException>(
            () => loader.EnsureAndLoadAsync("M1", null, CancellationToken.None));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => loader.EnsureAndLoadAsync("M2", null, cts.Token));
        Assert.Equal(1, manager.EnsureVoiceCalls);
    }

    [Fact]
    public void LoadBytes_rejects_null_and_invalid_input()
    {
        Assert.Throws<ArgumentNullException>(() => SupertonicVoiceStyleLoader.LoadBytes(null!));
        Assert.Throws<InvalidDataException>(() => SupertonicVoiceStyleLoader.LoadBytes([]));
        Assert.Throws<ArgumentNullException>(() => SupertonicVoiceStyleLoader.ParseJson(null!));
    }

    [Fact]
    public void Catalog_exposes_ten_voices_f1_default_and_31_languages()
    {
        Assert.Equal("F1", TtsEngineCatalog.DefaultSupertonicVoice);
        Assert.Equal("F1", SupertonicVoiceCatalog.DefaultVoiceId);
        Assert.Equal("en", SupertonicVoiceCatalog.DefaultLanguage);
        Assert.Equal("F1", new SupertonicVoiceCatalog().DefaultVoice);

        Assert.Equal(10, SupertonicVoiceCatalog.Voices.Count);
        Assert.Equal(
            ["M1", "M2", "M3", "M4", "M5", "F1", "F2", "F3", "F4", "F5"],
            SupertonicVoiceCatalog.VoiceIds);
        Assert.Equal(10, SupertonicVoiceCatalog.Options.Count);
        Assert.Equal(SupertonicVoiceCatalog.VoiceIds, SupertonicVoiceCatalog.Options.Select(option => option.Id));
        Assert.Equal("F1 (Calm Steady Female, Default)", SupertonicVoiceCatalog.GetVoice("bad").Label);
        Assert.True(SupertonicVoiceCatalog.IsKnownVoice(" f3 "));
        Assert.False(SupertonicVoiceCatalog.IsKnownVoice("M6"));
        Assert.Equal("F1", SupertonicVoiceCatalog.NormalizeVoiceId("unknown"));
        Assert.Equal("M2", SupertonicVoiceCatalog.NormalizeVoiceId(" m2 "));

        IVoiceCatalog catalog = new SupertonicVoiceCatalog();
        Assert.Equal(10, catalog.ListVoices().Count);

        Assert.Equal(32, SupertonicVoiceCatalog.Languages.Count);
        Assert.Contains("en", SupertonicVoiceCatalog.Languages);
        Assert.Contains("ko", SupertonicVoiceCatalog.Languages);
        Assert.Contains("ja", SupertonicVoiceCatalog.Languages);
        Assert.Contains("na", SupertonicVoiceCatalog.Languages);
        Assert.True(SupertonicVoiceCatalog.IsKnownLanguage("EN"));
        Assert.True(SupertonicVoiceCatalog.IsKnownLanguage("na"));
        Assert.False(SupertonicVoiceCatalog.IsKnownLanguage("zz"));
        Assert.Equal("ko", SupertonicVoiceCatalog.NormalizeLanguage(" KO "));
        Assert.Equal("en", SupertonicVoiceCatalog.NormalizeLanguage("zz"));
        Assert.Equal("en", SupertonicVoiceCatalog.NormalizeLanguage(null));
    }
}

internal static class SupertonicTestData
{
    private static readonly Lazy<string> ConstantJson = new(
        () => BuildStyleJson(static _ => 0.25f, static _ => 0.5f));

    private static readonly Lazy<string> SequentialJson = new(
        () => BuildStyleJson(static index => index, static index => index));

    public static string ConstantStyleJson() => ConstantJson.Value;

    public static string SequentialStyleJson() => SequentialJson.Value;

    public static string CustomStyleJson(float ttlValue, float dpValue) =>
        BuildStyleJson(_ => ttlValue, _ => dpValue);

    public static long[] BuildIndexer(int length = SupertonicTextProcessor.DefaultIndexerLength)
    {
        long[] indexer = new long[length];
        Array.Fill(indexer, -1L);
        void Set(char character, long value)
        {
            int codeUnit = character;
            if (codeUnit < length)
            {
                indexer[codeUnit] = value;
            }
        }

        Set(' ', 2);
        Set('.', 15);
        Set(',', 16);
        Set('!', 17);
        Set('?', 18);
        Set('\'', 19);
        Set('"', 20);
        Set('-', 21);
        Set('/', 22);
        Set(';', 23);
        Set(':', 24);
        Set('<', 29);
        Set('>', 31);
        for (int c = 'A'; c <= 'Z'; c++)
        {
            Set((char)c, 33 + (c - 'A'));
        }

        for (int c = 'a'; c <= 'z'; c++)
        {
            Set((char)c, 60 + (c - 'a'));
        }

        for (int c = '0'; c <= '9'; c++)
        {
            Set((char)c, 100 + (c - '0'));
        }

        return indexer;
    }

    private static string BuildStyleJson(Func<int, float> ttl, Func<int, float> dp)
    {
        var builder = new StringBuilder(70_000);
        builder.Append("{\"style_ttl\":{\"dims\":[1,50,256],\"type\":\"float32\",\"data\":[");
        AppendTensor(builder, 50, 256, ttl);
        builder.Append("]},\"style_dp\":{\"dims\":[1,8,16],\"type\":\"float32\",\"data\":[");
        AppendTensor(builder, 8, 16, dp);
        builder.Append("]}}");
        return builder.ToString();
    }

    private static void AppendTensor(
        StringBuilder builder,
        int rows,
        int columns,
        Func<int, float> value)
    {
        int flatIndex = 0;
        builder.Append('[');
        for (int row = 0; row < rows; row++)
        {
            if (row > 0)
            {
                builder.Append(',');
            }

            builder.Append('[');
            for (int column = 0; column < columns; column++)
            {
                if (column > 0)
                {
                    builder.Append(',');
                }

                builder.Append(value(flatIndex++).ToString("R", CultureInfo.InvariantCulture));
            }

            builder.Append(']');
        }

        builder.Append(']');
    }
}

internal sealed class FakeSupertonicModelManager : ISupertonicModelManager
{
    public string EngineKey => TtsEngineCatalog.Supertonic;

    public TtsEngineDownloadStatus Status { get; set; } = new(
        TtsEngineDownloadState.Ready,
        true,
        0,
        0,
        1.0,
        ["F1"]);

    public Func<string, string>? VoicePathResolver { get; set; }

    public Func<string, IProgress<double>?, CancellationToken, Task<string>>? EnsureVoiceBehavior { get; set; }

    public Exception? CoreException { get; set; }

    public Exception? VoiceException { get; set; }

    public TtsEngineDownloadStatus? CoreStatusResult { get; set; }

    public int EnsureCoreCalls { get; private set; }

    public int EnsureVoiceCalls { get; private set; }

    public IProgress<double>? LastCoreProgress { get; private set; }

    public IProgress<double>? LastVoiceProgress { get; private set; }

    public List<string> RequestedVoices { get; } = [];

    public TtsEngineDownloadStatus GetStatus() => Status;

    public Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        EnsureCoreCalls++;
        LastCoreProgress = progress;
        if (CoreException is not null)
        {
            return Task.FromException<TtsEngineDownloadStatus>(CoreException);
        }

        ct.ThrowIfCancellationRequested();
        if (CoreStatusResult is not null)
        {
            return Task.FromResult(CoreStatusResult);
        }

        progress?.Report(1.0);
        return Task.FromResult(Status with
        {
            State = TtsEngineDownloadState.Ready,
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
        if (EnsureVoiceBehavior is not null)
        {
            return EnsureVoiceBehavior(voiceId, progress, ct);
        }

        string? path = VoicePathResolver?.Invoke(voiceId);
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
