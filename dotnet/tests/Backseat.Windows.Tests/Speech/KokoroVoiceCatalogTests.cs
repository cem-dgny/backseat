using Backseat.Core.Contracts;
using Backseat.Speech.Kokoro;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class KokoroVoiceCatalogTests
{
    private static readonly Dictionary<string, string> ExpectedCuratedLabels = new(StringComparer.Ordinal)
    {
        ["af_heart"] = "Heart, US Female",
        ["af_bella"] = "Bella, US Female",
        ["af_nicole"] = "Nicole, US Female",
        ["af_sarah"] = "Sarah, US Female",
        ["af_sky"] = "Sky, US Female",
        ["am_adam"] = "Adam, US Male",
        ["am_michael"] = "Michael, US Male",
        ["bf_emma"] = "Emma, UK Female",
        ["bf_isabella"] = "Isabella, UK Female",
        ["bm_george"] = "George, UK Male",
        ["bm_lewis"] = "Lewis, UK Male",
    };

    [Fact]
    public void ListInstalledVoiceIds_scans_installed_npy_files_sorted_and_top_level_only()
    {
        using var temp = new TempDirectory();
        string voicesDir = temp.Combine("kokoro", "voices");
        Directory.CreateDirectory(voicesDir);
        File.WriteAllBytes(Path.Combine(voicesDir, "bm_george.npy"), []);
        File.WriteAllBytes(Path.Combine(voicesDir, "af_heart.npy"), []);
        File.WriteAllBytes(Path.Combine(voicesDir, "custom_z.npy"), []);
        File.WriteAllText(Path.Combine(voicesDir, "README.md"), "ignore");
        Directory.CreateDirectory(Path.Combine(voicesDir, "nested"));
        File.WriteAllBytes(Path.Combine(voicesDir, "nested", "nested_voice.npy"), []);

        using var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(
            temp.Combine("kokoro"),
            client,
            bundledVoicesDirectory: temp.Combine("bundled"));

        IReadOnlyList<string> ids = store.ListInstalledVoiceIds();

        Assert.Equal(["af_heart", "bm_george", "custom_z"], ids);
        Assert.Equal(ids, KokoroModelStore.ListVoiceIds(voicesDir));
        Assert.Empty(handler.Requests);
        Assert.False(File.Exists(store.VoicesArchivePath));
    }

    [Fact]
    public void ListInstalledVoiceIds_falls_back_to_bundled_without_creating_directories_or_downloading()
    {
        using var temp = new TempDirectory();
        string bundledDir = temp.Combine("bundled");
        string modelDir = temp.Combine("missing-kokoro");
        Directory.CreateDirectory(bundledDir);
        File.WriteAllBytes(Path.Combine(bundledDir, "am_adam.npy"), []);
        File.WriteAllBytes(Path.Combine(bundledDir, "af_bella.npy"), []);
        using var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: bundledDir);

        IReadOnlyList<string> ids = store.ListInstalledVoiceIds();

        Assert.Equal(["af_bella", "am_adam"], ids);
        Assert.False(Directory.Exists(modelDir));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void ListInstalledVoiceIds_prefers_installed_voices_over_bundled()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("kokoro");
        string voicesDir = Path.Combine(modelDir, "voices");
        string bundledDir = temp.Combine("bundled");
        Directory.CreateDirectory(voicesDir);
        Directory.CreateDirectory(bundledDir);
        File.WriteAllBytes(Path.Combine(voicesDir, "af_heart.npy"), []);
        File.WriteAllBytes(Path.Combine(bundledDir, "bm_lewis.npy"), []);
        using var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: bundledDir);

        Assert.Equal(["af_heart"], store.ListInstalledVoiceIds());
    }

    [Fact]
    public void ListInstalledVoiceIds_returns_empty_when_no_voices_or_directory_exists()
    {
        using var temp = new TempDirectory();
        using var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(
            temp.Combine("missing-kokoro"),
            client,
            bundledVoicesDirectory: temp.Combine("missing-bundled"));

        Assert.Empty(store.ListInstalledVoiceIds());
        Assert.Empty(KokoroModelStore.ListVoiceIds(temp.Combine("missing-dir")));
        Assert.Empty(KokoroModelStore.ListVoiceIds(" "));
        Assert.Empty(KokoroModelStore.ListVoiceIds(null));
    }

    [Fact]
    public void ListVoices_formats_all_curated_labels_and_leaves_unknown_ids_plain()
    {
        using var temp = new TempDirectory();
        string voicesDir = temp.Combine("kokoro", "voices");
        Directory.CreateDirectory(voicesDir);
        foreach (string id in ExpectedCuratedLabels.Keys)
        {
            File.WriteAllBytes(Path.Combine(voicesDir, $"{id}.npy"), []);
        }

        File.WriteAllBytes(Path.Combine(voicesDir, "zz_custom.npy"), []);
        using var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(
            temp.Combine("kokoro"),
            client,
            bundledVoicesDirectory: temp.Combine("bundled"));
        var catalog = new KokoroVoiceCatalog(store);

        IReadOnlyList<VoiceOption> options = catalog.ListVoices();

        Assert.Equal(ExpectedCuratedLabels.Count + 1, options.Count);
        foreach (VoiceOption option in options)
        {
            if (ExpectedCuratedLabels.TryGetValue(option.Id, out string? friendly))
            {
                Assert.Equal($"{option.Id} ({friendly})", option.Label);
            }
            else
            {
                Assert.Equal("zz_custom", option.Id);
                Assert.Equal("zz_custom", option.Label);
            }

            Assert.Equal(option.Label, option.ToString());
        }
    }

    [Fact]
    public void ListVoices_appends_configured_custom_voice_and_never_duplicates_known_ids()
    {
        using var temp = new TempDirectory();
        string voicesDir = temp.Combine("kokoro", "voices");
        Directory.CreateDirectory(voicesDir);
        File.WriteAllBytes(Path.Combine(voicesDir, "af_heart.npy"), []);
        using var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(
            temp.Combine("kokoro"),
            client,
            bundledVoicesDirectory: temp.Combine("bundled"));
        var catalog = new KokoroVoiceCatalog(store);

        IReadOnlyList<VoiceOption> custom = catalog.ListVoices("my_custom_voice");
        Assert.Equal(["af_heart", "my_custom_voice"], custom.Select(option => option.Id));
        Assert.Equal("my_custom_voice", custom[^1].Label);

        IReadOnlyList<VoiceOption> curatedFallback = catalog.ListVoices("bf_emma");
        Assert.Equal("bf_emma (Emma, UK Female)", curatedFallback[^1].Label);

        IReadOnlyList<VoiceOption> existing = catalog.ListVoices("af_heart");
        Assert.Single(existing);
        Assert.Equal("af_heart (Heart, US Female)", existing[0].Label);

        IReadOnlyList<VoiceOption> blank = catalog.ListVoices("   ");
        Assert.Single(blank);
        Assert.Equal(["af_heart"], catalog.ListVoices(null).Select(option => option.Id));
    }

    [Fact]
    public void ListVoices_labels_all_kokoro_prefixes_derives_multiword_names_and_keeps_unknown_ids_plain()
    {
        using var temp = new TempDirectory();
        string voicesDir = temp.Combine("kokoro", "voices");
        Directory.CreateDirectory(voicesDir);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["af_alloy"] = "Alloy, US Female",
            ["am_fenrir"] = "Fenrir, US Male",
            ["bf_lily"] = "Lily, UK Female",
            ["bm_fable"] = "Fable, UK Male",
            ["ef_dora"] = "Dora, Spanish Female",
            ["em_alex"] = "Alex, Spanish Male",
            ["ff_siwis"] = "Siwis, French Female",
            ["hf_alpha"] = "Alpha, Hindi Female",
            ["hm_omega"] = "Omega, Hindi Male",
            ["if_sara"] = "Sara, Italian Female",
            ["im_nicola"] = "Nicola, Italian Male",
            ["jf_gongitsune"] = "Gongitsune, Japanese Female",
            ["jm_kumo"] = "Kumo, Japanese Male",
            ["pf_dora"] = "Dora, Portuguese Female",
            ["pm_alex"] = "Alex, Portuguese Male",
            ["zf_xiaobei"] = "Xiaobei, Chinese Female",
            ["zm_yunjian"] = "Yunjian, Chinese Male",
            ["af_multi_word"] = "Multi Word, US Female",
            ["bf_xiao-wei"] = "Xiao-Wei, UK Female",
        };
        foreach (string id in expected.Keys)
        {
            File.WriteAllBytes(Path.Combine(voicesDir, $"{id}.npy"), []);
        }

        File.WriteAllBytes(Path.Combine(voicesDir, "zz_custom.npy"), []);
        using var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(
            temp.Combine("kokoro"),
            client,
            bundledVoicesDirectory: temp.Combine("bundled"));
        var catalog = new KokoroVoiceCatalog(store);

        IReadOnlyList<VoiceOption> options = catalog.ListVoices();

        foreach ((string id, string friendly) in expected)
        {
            VoiceOption option = Assert.Single(options, entry => entry.Id == id);
            Assert.Equal($"{id} ({friendly})", option.Label);
        }

        VoiceOption unknown = Assert.Single(options, entry => entry.Id == "zz_custom");
        Assert.Equal("zz_custom", unknown.Label);
    }

    [Fact]
    public void ListVoices_returns_fresh_lists_so_newly_installed_voices_show_up()
    {
        using var temp = new TempDirectory();
        string voicesDir = temp.Combine("kokoro", "voices");
        Directory.CreateDirectory(voicesDir);
        File.WriteAllBytes(Path.Combine(voicesDir, "af_heart.npy"), []);
        using var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(
            temp.Combine("kokoro"),
            client,
            bundledVoicesDirectory: temp.Combine("bundled"));
        var catalog = new KokoroVoiceCatalog(store);

        IReadOnlyList<VoiceOption> first = catalog.ListVoices();
        File.WriteAllBytes(Path.Combine(voicesDir, "af_sky.npy"), []);
        IReadOnlyList<VoiceOption> second = catalog.ListVoices();

        Assert.Single(first);
        Assert.Equal(["af_heart", "af_sky"], second.Select(option => option.Id));
        Assert.NotSame(first, second);
    }

    [Fact]
    public void ListVoices_custom_friendly_labels_are_case_sensitive()
    {
        using var temp = new TempDirectory();
        string voicesDir = temp.Combine("kokoro", "voices");
        Directory.CreateDirectory(voicesDir);
        File.WriteAllBytes(Path.Combine(voicesDir, "af_heart.npy"), []);
        File.WriteAllBytes(Path.Combine(voicesDir, "af_sky.npy"), []);
        File.WriteAllBytes(Path.Combine(voicesDir, "AF_HEART.npy"), []);
        using var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(
            temp.Combine("kokoro"),
            client,
            bundledVoicesDirectory: temp.Combine("bundled"));
        var labels = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["af_heart"] = "Custom Label",
        };
        var catalog = new KokoroVoiceCatalog(store, labels);

        IReadOnlyList<VoiceOption> options = catalog.ListVoices();

        Assert.Contains(options, option => option.Id == "af_heart" && option.Label == "af_heart (Custom Label)");
        Assert.Contains(options, option => option.Id == "af_sky" && option.Label == "af_sky");
    }
}
