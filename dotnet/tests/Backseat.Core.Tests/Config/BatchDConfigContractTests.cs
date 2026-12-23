using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class BatchDConfigContractTests
{
    [Fact]
    public void Audio_defaults_and_dtos_match_batch_d_contract()
    {
        var cfg = new AppConfig();
        Assert.False(cfg.Audio.TtsMuted);

        var audioView = new AudioConfigView();
        Assert.False(audioView.TtsMuted);

        var audioPatch = new AudioConfigPatch();
        Assert.Null(audioPatch.TtsMuted);

        var configView = new ConfigView();
        Assert.False(configView.Audio.TtsMuted);

        var uiSettings = new UiSettingsView();
        Assert.False(uiSettings.TtsMuted);

        var attachment = new AttachmentSummary();
        Assert.Null(attachment.Preview);

        var staged = new StagedItemInfo();
        Assert.Null(staged.Preview);

        ConfigValidator.ValidateConfig(cfg);
    }

    [Fact]
    public void Example_config_includes_tts_muted_and_retains_60_comments()
    {
        string text = File.ReadAllText(ConfigTestSupport.ExampleConfigPath);
        TomlConfigDocument doc = TomlConfigCodec.Parse(text);

        Assert.Equal(text, doc.ToToml());
        Assert.Equal(60, text.Count(static c => c == '#'));

        Assert.True(doc.HasTable("audio"));
        Assert.Contains("tts_muted", doc.Keys("audio"));
        Assert.True(doc.Root.TryGetValue("audio", out object? audioValue));
        var audio = Assert.IsType<TomlTableData>(audioValue);
        Assert.False(Assert.IsType<bool>(audio.TryGetValue("tts_muted", out object? muteValue) ? muteValue : null));

        AppConfig cfg = new ConfigLoader().Load(ConfigTestSupport.ExampleConfigPath);
        Assert.False(cfg.Audio.TtsMuted);
    }

    [Fact]
    public void Loader_reads_tts_muted_and_defaults_to_false_when_absent()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[audio]\nchimes_enabled = true\n");
        Assert.False(new ConfigLoader().Load(path).Audio.TtsMuted);

        path = temp.WriteFile("config.toml", "[audio]\ntts_muted = true\n");
        Assert.True(new ConfigLoader().Load(path).Audio.TtsMuted);

        path = temp.WriteFile("config.toml", "[audio]\ntts_muted = false\n");
        Assert.False(new ConfigLoader().Load(path).Audio.TtsMuted);
    }

    [Theory]
    [InlineData("tts_muted = 1", "[audio].tts_muted must be bool, got int 1")]
    [InlineData("tts_muted = \"false\"", "[audio].tts_muted must be bool, got str 'false'")]
    [InlineData("tts_muted = 0.5", "[audio].tts_muted must be bool, got float 0.5")]
    public void Loader_rejects_non_boolean_tts_muted_with_exact_message(string line, string expected)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", $"[audio]\n{line}\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Equal(expected, ex.Message);
    }

    [Fact]
    public async Task Patch_tts_muted_hot_reloads_roundtrips_and_preserves_comments()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[audio]\n"
            + "chimes_enabled = true  # keep chime comment\n"
            + "tts_muted = false      # keep mute comment\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { TtsMuted = true },
        });

        Assert.Empty(result.RestartRequired);
        Assert.True(result.Config.Audio.TtsMuted);
        Assert.True(cfg.Audio.TtsMuted);
        Assert.True(service.GetView().Audio.TtsMuted);
        string updated = File.ReadAllText(path);
        Assert.Equal(2, updated.Count(static c => c == '#'));
        Assert.Contains("tts_muted = true", updated, StringComparison.Ordinal);
        Assert.Contains("# keep chime comment", updated, StringComparison.Ordinal);
        Assert.Contains("# keep mute comment", updated, StringComparison.Ordinal);
        Assert.True(new ConfigLoader().Load(path).Audio.TtsMuted);

        result = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { TtsMuted = false },
        });

        Assert.Empty(result.RestartRequired);
        Assert.False(result.Config.Audio.TtsMuted);
        Assert.False(cfg.Audio.TtsMuted);
        Assert.False(service.GetView().Audio.TtsMuted);
        Assert.False(new ConfigLoader().Load(path).Audio.TtsMuted);
    }

    [Fact]
    public async Task Patch_inserts_missing_tts_muted_key_and_validates_whole_patch()
    {
        using var temp = new TempDirectory();
        const string original = "[audio]\nchimes_enabled = true\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Audio = new AudioConfigPatch { TtsMuted = true, ChimesVolume = 1.5 },
            }));
        Assert.Contains("audio.chimes_volume", ex.Message, StringComparison.Ordinal);
        Assert.False(cfg.Audio.TtsMuted);
        Assert.Equal(original, File.ReadAllText(path));

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { TtsMuted = true },
        });

        Assert.Empty(result.RestartRequired);
        Assert.True(cfg.Audio.TtsMuted);
        string updated = File.ReadAllText(path);
        Assert.Contains("tts_muted = true", updated, StringComparison.Ordinal);
        Assert.True(new ConfigLoader().Load(path).Audio.TtsMuted);
    }

    [Fact]
    public async Task Patch_tts_voice_speed_and_muted_are_hot_reloadable()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Voice = "af_bella", Speed = 1.25 },
            Audio = new AudioConfigPatch { TtsMuted = true },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("af_bella", cfg.Tts.Voice);
        Assert.Equal(1.25, cfg.Tts.Speed);
        Assert.True(cfg.Audio.TtsMuted);
        Assert.Equal("af_bella", result.Config.Tts.Voice);
        Assert.Equal(1.25, result.Config.Tts.Speed);
        Assert.True(result.Config.Audio.TtsMuted);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("af_bella", reloaded.Tts.Voice);
        Assert.Equal(1.25, reloaded.Tts.Speed);
        Assert.True(reloaded.Audio.TtsMuted);
    }

    [Fact]
    public async Task Patch_restart_required_omits_tts_voice_and_keeps_canonical_order()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                InputDevice = "Mic A",
                OutputDevice = "Spk B",
                MinHoldMs = 300,
                MaxRecordS = 20,
                TtsMuted = true,
            },
            Poe2 = new Poe2ConfigPatch { Enabled = false, ClientLogPath = "C:/logs/Client.txt" },
            Tts = new TtsConfigPatch { Voice = "af_bella", Speed = 1.2 },
        });

        Assert.Equal(
            [
                "audio.min_hold_ms",
                "audio.max_record_s",
                "poe2.client_log_path",
                "poe2.enabled",
            ],
            result.RestartRequired);
        Assert.Equal("af_bella", cfg.Tts.Voice);
        Assert.True(cfg.Audio.TtsMuted);
    }

    [Fact]
    public void Snapshot_ui_settings_carry_tts_muted_through_builder_and_clones()
    {
        var cfg = new AppConfig();
        Assert.False(SnapshotBuilder.UiSettingsView(cfg).TtsMuted);
        Assert.False(SnapshotBuilder.CloneUiSettings(null).TtsMuted);

        cfg.Audio.TtsMuted = true;

        UiSettingsView view = SnapshotBuilder.UiSettingsView(cfg);
        Assert.True(view.TtsMuted);
        Assert.True(SnapshotBuilder.CloneUiSettings(view).TtsMuted);
        Assert.True(SnapshotBuilder.CreateInitial(cfg).Ui.TtsMuted);

        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        Assert.True(bus.GetSnapshot().Ui.TtsMuted);

        bus.SetUiSettings(new UiSettingsView { RecordingMode = "tap_silence", TtsMuted = true });
        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.True(snapshot.Ui.TtsMuted);
        Assert.Equal("tap_silence", snapshot.Ui.RecordingMode);
    }

    [Fact]
    public void Image_import_limits_match_contract()
    {
        Assert.Equal(25 * 1024 * 1024, ImageImportLimits.MaxStageImageBytes);
        Assert.Equal(2 * 1024 * 1024, ImageImportLimits.MaxPreviewBytes);
        Assert.Equal(16384, ImageImportLimits.MaxSourceDimension);
    }

    [Fact]
    public void ImagePreview_FromCapturedImage_enforces_bounds_and_defaults_mime()
    {
        Assert.Null(ImagePreview.FromCapturedImage(null));
        Assert.Null(ImagePreview.FromCapturedImage(new CapturedImage([], "image/png", 0, 1.0, 10, 10)));
        Assert.Null(ImagePreview.FromCapturedImage(new CapturedImage(null!, "image/png", 0, 1.0, 10, 10)));

        byte[] tooLarge = new byte[6];
        Assert.Null(ImagePreview.FromCapturedImage(
            new CapturedImage(tooLarge, "image/png", 0, 1.0, 10, 10),
            maxBytes: 5));

        byte[] exact = [1, 2, 3, 4, 5];
        ImagePreview accepted = Assert.IsType<ImagePreview>(ImagePreview.FromCapturedImage(
            new CapturedImage(exact, "image/png", 0, 1.0, 10, 20),
            maxBytes: 5));
        Assert.Same(exact, accepted.Data);
        Assert.Equal("image/png", accepted.Mime);
        Assert.Equal(10, accepted.Width);
        Assert.Equal(20, accepted.Height);

        ImagePreview defaultMime = Assert.IsType<ImagePreview>(ImagePreview.FromCapturedImage(
            new CapturedImage(exact, "   ", 0, 1.0, 10, 20),
            maxBytes: 5));
        Assert.Equal("image/png", defaultMime.Mime);
        ImagePreview emptyMime = Assert.IsType<ImagePreview>(ImagePreview.FromCapturedImage(
            new CapturedImage(exact, "", 0, 1.0, 10, 20),
            maxBytes: 5));
        Assert.Equal("image/png", emptyMime.Mime);

        byte[] atDefaultLimit = new byte[ImageImportLimits.MaxPreviewBytes];
        ImagePreview atLimit = Assert.IsType<ImagePreview>(ImagePreview.FromCapturedImage(
            new CapturedImage(atDefaultLimit, "image/jpeg", 0, 1.0, 100, 100)));
        Assert.Same(atDefaultLimit, atLimit.Data);
        Assert.Equal("image/jpeg", atLimit.Mime);

        byte[] overDefaultLimit = new byte[ImageImportLimits.MaxPreviewBytes + 1];
        Assert.Null(ImagePreview.FromCapturedImage(
            new CapturedImage(overDefaultLimit, "image/jpeg", 0, 1.0, 100, 100)));
    }

    [Fact]
    public void Preview_cloning_copies_references_and_never_bytes()
    {
        byte[] bytes = [9, 8, 7, 6];
        var preview = new ImagePreview(bytes, "image/png", 320, 180);
        var attachment = new AttachmentSummary
        {
            Kind = "image",
            Label = "Screenshot 1",
            Detail = "320x180",
            Preview = preview,
        };

        AttachmentSummary clonedAttachment = SnapshotBuilder.CloneAttachment(attachment);
        Assert.Same(preview, clonedAttachment.Preview);
        Assert.Same(bytes, clonedAttachment.Preview!.Data);
        Assert.Same(preview, Assert.Single(SnapshotBuilder.CloneAttachments([attachment])).Preview);

        var turn = new TurnRecord { TurnId = "t1", Question = "q", Attachments = [attachment] };
        Assert.Same(preview, SnapshotBuilder.CloneTurn(turn).Attachments[0].Preview);

        var staged = new StagedItemInfo
        {
            Id = "img-1",
            Kind = "image",
            Label = "Screenshot 1",
            Detail = "320x180",
            TtlRemainingS = 60.0,
            Preview = preview,
        };
        Assert.Same(preview, SnapshotBuilder.CloneStagedItem(staged).Preview);
        Assert.Same(preview, SnapshotBuilder.CloneStaging(new StagingState { Images = [staged] }).Images[0].Preview);

        var bus = new UiEventBus();
        bus.EmitTranscript("t1", "question", PttMode.Vision, [attachment]);
        TurnRecord storedTurn = Assert.Single(bus.GetSnapshot().Turns);
        Assert.Same(preview, storedTurn.Attachments[0].Preview);
        Assert.Same(bytes, storedTurn.Attachments[0].Preview!.Data);

        bus.EmitStaging(new StagingState { Images = [staged], TtlSeconds = 90.0 });
        StagedItemInfo storedStaged = Assert.Single(bus.GetSnapshot().Staging.Images);
        Assert.Same(preview, storedStaged.Preview);
        Assert.Same(bytes, storedStaged.Preview!.Data);
    }

    [Fact]
    public void UiEventBus_keeps_previews_on_newest_eight_preview_turns_and_strips_older()
    {
        Assert.Equal(8, UiEventBus.MaxTurnPreviews);

        var bus = new UiEventBus();
        var previews = new List<ImagePreview>();
        for (int i = 1; i <= 10; i++)
        {
            var preview = new ImagePreview([(byte)i], "image/png", 100 + i, 50 + i);
            previews.Add(preview);
            bus.EmitTranscript(
                $"t{i}",
                $"question {i}",
                PttMode.Vision,
                [
                    new AttachmentSummary
                    {
                        Kind = "image",
                        Label = $"Screenshot {i}",
                        Detail = $"{100 + i}x{50 + i}",
                        Preview = preview,
                    },
                ]);
        }

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(10, snapshot.Turns.Count);
        for (int i = 0; i < 2; i++)
        {
            int n = i + 1;
            TurnRecord oldTurn = snapshot.Turns[i];
            Assert.Equal($"t{n}", oldTurn.TurnId);
            AttachmentSummary oldAttachment = Assert.Single(oldTurn.Attachments);
            Assert.Equal("image", oldAttachment.Kind);
            Assert.Equal($"Screenshot {n}", oldAttachment.Label);
            Assert.Equal($"{100 + n}x{50 + n}", oldAttachment.Detail);
            Assert.Null(oldAttachment.Preview);
        }

        for (int i = 2; i < 10; i++)
        {
            AttachmentSummary keptAttachment = Assert.Single(snapshot.Turns[i].Attachments);
            Assert.Same(previews[i], keptAttachment.Preview);
        }

        UiSnapshot again = bus.GetSnapshot();
        Assert.Same(previews[^1], again.Turns[^1].Attachments[0].Preview);
        Assert.Same(previews[^1].Data, again.Turns[^1].Attachments[0].Preview!.Data);
    }

    [Fact]
    public void UiEventBus_preview_budget_counts_only_turns_with_previews()
    {
        var bus = new UiEventBus();
        var previews = new Dictionary<string, ImagePreview>();
        bus.EmitTranscript(
            "plain-1",
            "hello",
            PttMode.Voice,
            [new AttachmentSummary { Kind = "clipboard", Label = "Clip 1", Detail = "10 chars" }]);

        for (int i = 1; i <= 8; i++)
        {
            var preview = new ImagePreview([(byte)i], "image/png", 10, 10);
            previews[$"p{i}"] = preview;
            bus.EmitTranscript(
                $"p{i}",
                "q",
                PttMode.Vision,
                [new AttachmentSummary { Kind = "image", Label = $"Image {i}", Preview = preview }]);
        }

        bus.EmitTranscript("plain-2", "no image", PttMode.Voice, []);
        var lastPreview = new ImagePreview([99], "image/png", 12, 12);
        previews["p9"] = lastPreview;
        bus.EmitTranscript(
            "p9",
            "q",
            PttMode.Vision,
            [new AttachmentSummary { Kind = "image", Label = "Image 9", Preview = lastPreview }]);

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(11, snapshot.Turns.Count);

        AttachmentSummary clip = Assert.Single(snapshot.Turns[0].Attachments);
        Assert.Equal("clipboard", clip.Kind);
        Assert.Null(clip.Preview);

        AttachmentSummary stripped = Assert.Single(snapshot.Turns[1].Attachments);
        Assert.Equal("Image 1", stripped.Label);
        Assert.Null(stripped.Preview);

        for (int i = 2; i <= 8; i++)
        {
            Assert.Same(previews[$"p{i}"], snapshot.Turns[i].Attachments[0].Preview);
        }

        Assert.Empty(snapshot.Turns[9].Attachments);
        Assert.Same(lastPreview, snapshot.Turns[10].Attachments[0].Preview);
    }

    [Fact]
    public void TrimTurnPreviews_strips_all_previews_on_older_turns()
    {
        var previews = new ImagePreview[9];
        var turns = new List<TurnRecord>();
        for (int i = 0; i < 9; i++)
        {
            previews[i] = new ImagePreview([(byte)(i + 1)], "image/png", 10, 10);
            turns.Add(new TurnRecord
            {
                TurnId = $"t{i + 1}",
                Attachments =
                [
                    new AttachmentSummary
                    {
                        Kind = "image",
                        Label = $"First {i + 1}",
                        Detail = "detail-a",
                        Preview = previews[i],
                    },
                    new AttachmentSummary
                    {
                        Kind = "image",
                        Label = $"Second {i + 1}",
                        Detail = "detail-b",
                        Preview = previews[i],
                    },
                ],
            });
        }

        UiEventBus.TrimTurnPreviews(turns);

        Assert.All(turns[0].Attachments, static attachment => Assert.Null(attachment.Preview));
        Assert.Equal(
            ["First 1", "Second 1"],
            turns[0].Attachments.Select(static attachment => attachment.Label).ToList());
        Assert.Equal("detail-a", turns[0].Attachments[0].Detail);
        for (int i = 1; i < 9; i++)
        {
            Assert.All(turns[i].Attachments, attachment => Assert.Same(previews[i], attachment.Preview));
        }
    }

    [Fact]
    public void Speech_models_match_batch_d_contract()
    {
        var voice = new VoiceOption("af_heart", "af_heart (Heart, US Female)");
        Assert.Equal("af_heart (Heart, US Female)", voice.ToString());
        Assert.Equal("Backseat ready. Voice and audio check complete.", VoicePreviewDefaults.SampleText);
        Assert.Equal(0.5, VoicePreviewDefaults.MinSpeed);
        Assert.Equal(2.0, VoicePreviewDefaults.MaxSpeed);

        var request = new VoicePreviewRequest("hello", "af_heart", 1.0);
        Assert.Null(request.OutputDevice);
        Assert.Equal("hello", request.Text);
        Assert.Equal("af_heart", request.Voice);
        Assert.Equal(1.0, request.Speed);

        var result = new VoicePreviewResult(true);
        Assert.True(result.Ok);
        Assert.False(result.Cancelled);
        Assert.Equal("", result.Error);
    }

    [Fact]
    public void ITextToSpeech_default_members_keep_existing_doubles_compiling()
    {
        var minimal = new MinimalTts();
        ITextToSpeech tts = minimal;

        Assert.Equal("af_heart", tts.Voice);
        Assert.False(tts.IsReady);
        Assert.Empty(tts.ListVoices());
        SpeechPcm pcm = tts.SynthesizeWith("text", "af_bella", 1.2);
        Assert.Equal(["text"], minimal.Synthesized);
        Assert.Equal(24000, pcm.SampleRate);
    }

    private sealed class MinimalTts : ITextToSpeech
    {
        public string Voice => "af_heart";

        public string ConfiguredDevice => "";

        public string ActiveDevice => "";

        public List<string> Synthesized { get; } = [];

        public void Warmup()
        {
        }

        public SpeechPcm Synthesize(string text)
        {
            Synthesized.Add(text);
            return new SpeechPcm([0.1f], 24000);
        }
    }
}
