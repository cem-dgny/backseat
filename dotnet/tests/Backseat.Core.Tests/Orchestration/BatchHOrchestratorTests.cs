using System.Runtime.CompilerServices;
using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Core.Llm;
using Backseat.Core.Orchestration;
using Backseat.Core.Poe2;
using Backseat.Core.Tests.Llm;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class BatchHOrchestratorTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AutoStage_stages_valid_poe2_item_chimes_and_emits_staging_state()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(eventSink: sink);
        try
        {
            int count = await h.Orch.AutoStageClipboardTextAsync(MakeItem("Storm Song"));

            Assert.Equal(1, count);
            StagingState state = h.Orch.GetStagingState();
            StagedItemInfo clip = Assert.Single(state.Clips);
            Assert.Contains("Storm Song", clip.ItemText, StringComparison.Ordinal);
            Assert.Equal(["snap:1"], h.Chimes.Cues);
            StagingState emitted = Assert.Single(sink.Stagings);
            Assert.Single(emitted.Clips);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task AutoStage_rejects_non_item_text_prompt_markers_cancel_and_closed()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(eventSink: sink);
        try
        {
            Assert.Equal(-1, await h.Orch.AutoStageClipboardTextAsync("just chat text"));
            Assert.Equal(-1, await h.Orch.AutoStageClipboardTextAsync(""));
            Assert.Equal(-1, await h.Orch.AutoStageClipboardTextAsync(MakeItem("Storm Song") + "\n[SYSTEM INSTRUCTIONS]"));
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Equal(-1, await h.Orch.AutoStageClipboardTextAsync(MakeItem("Storm Song"), cts.Token));

            Assert.Empty(h.Orch.GetStagingState().Clips);
            Assert.Empty(h.Chimes.Cues);
            Assert.Empty(sink.Stagings);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }

        var closed = new OrchestratorHarness();
        await closed.Orch.CloseAsync();
        Assert.Equal(-1, await closed.Orch.AutoStageClipboardTextAsync(MakeItem("Storm Song")));
    }

    [Fact]
    public async Task AutoStage_cap_evicts_oldest_clip_fifo_and_logs_one_debug_line_on_eviction()
    {
        var cfg = new AppConfig();
        cfg.Screen.MaxStagedClips = 2;
        var logger = new ListLogger();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink, logger: logger);
        try
        {
            Assert.Equal(1, await h.Orch.AutoStageClipboardTextAsync(MakeItem("Item A")));
            Assert.Equal(2, await h.Orch.AutoStageClipboardTextAsync(MakeItem("Item B")));
            Assert.Equal(2, await h.Orch.AutoStageClipboardTextAsync(MakeItem("Item C")));

            StagingState state = h.Orch.GetStagingState();
            Assert.Equal(2, state.Clips.Count);
            Assert.Equal("Item B", state.Clips[0].Label);
            Assert.Equal("Item C", state.Clips[1].Label);
            Assert.Equal("2-item limit reached; dropped oldest item (Item A).", state.EvictionNotice);
            Assert.Equal(3, sink.Stagings.Count);
            Assert.Equal(state.EvictionNotice, sink.Stagings[^1].EvictionNotice);
            Assert.Equal(
                1,
                logger.Messages.Count(message =>
                    message.Contains("Auto-staged PoE2 item at cap (2); oldest clip evicted", StringComparison.Ordinal)));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task AutoStage_chime_respects_chimes_enabled_tts_muted_and_conversation_mode()
    {
        var mutedCfg = new AppConfig();
        mutedCfg.Audio.TtsMuted = true;
        var muted = new OrchestratorHarness(cfg: mutedCfg);
        try
        {
            Assert.Equal(1, await muted.Orch.AutoStageClipboardTextAsync(MakeItem("Muted Item")));
            Assert.Empty(muted.Chimes.Cues);
        }
        finally
        {
            await muted.Orch.CloseAsync();
        }

        var noChimesCfg = new AppConfig();
        noChimesCfg.Audio.ChimesEnabled = false;
        var noChimes = new OrchestratorHarness(cfg: noChimesCfg);
        try
        {
            Assert.Equal(1, await noChimes.Orch.AutoStageClipboardTextAsync(MakeItem("Quiet Item")));
            Assert.Empty(noChimes.Chimes.Cues);
        }
        finally
        {
            await noChimes.Orch.CloseAsync();
        }

        var conversationCfg = new AppConfig();
        conversationCfg.Audio.RecordingMode = "hold";
        conversationCfg.Audio.SilenceDetector = "rms";
        var conversation = new OrchestratorHarness(cfg: conversationCfg);
        try
        {
            conversation.Orch.MarkReady();
            await conversation.Orch.ToggleConversationAsync();
            Assert.True(conversation.Orch.ConversationActive);
            conversation.Chimes.Clear();

            Assert.Equal(1, await conversation.Orch.AutoStageClipboardTextAsync(MakeItem("Conversation Item")));

            Assert.Empty(conversation.Chimes.Cues);
            Assert.Single(conversation.Orch.GetStagingState().Clips);
        }
        finally
        {
            await conversation.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task NotifyPob2BuildChanged_coalesces_latest_snapshot_and_injects_once()
    {
        var llm = new FakeLlm();
        var clock = new FixedClock();
        var h = new OrchestratorHarness(llm: llm, clock: clock);
        try
        {
            h.Orch.MarkReady();
            h.Orch.NotifyPob2BuildChanged(MakeSnapshot("first.xml"));
            h.Orch.NotifyPob2BuildChanged(MakeSnapshot("second.xml"));

            Assert.True(await h.Orch.SubmitTextTurnAsync("what should I upgrade?", false));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Single(llm.Requests);
            string extra = llm.Requests[0].ExtraContext;
            Assert.Contains("[POB2 BUILD SNAPSHOT]", extra, StringComparison.Ordinal);
            Assert.Contains("Source: second.xml", extra, StringComparison.Ordinal);
            Assert.DoesNotContain("first.xml", extra, StringComparison.Ordinal);

            Assert.True(await h.Orch.SubmitTextTurnAsync("and now?", false));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(2, llm.Requests.Count);
            Assert.DoesNotContain("[POB2 BUILD SNAPSHOT]", llm.Requests[1].ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task NotifyPob2BuildChanged_null_injects_cleared_notice()
    {
        var llm = new FakeLlm();
        var h = new OrchestratorHarness(llm: llm, clock: new FixedClock());
        try
        {
            h.Orch.MarkReady();
            h.Orch.NotifyPob2BuildChanged(MakeSnapshot("deadeye.xml"));
            h.Orch.NotifyPob2BuildChanged(null);

            Assert.True(await h.Orch.SubmitTextTurnAsync("what now?", false));
            await h.Orch.WaitForTurnIdleAsync();

            string extra = Assert.Single(llm.Requests).ExtraContext;
            Assert.Contains("[POB2 BUILD SNAPSHOT CLEARED]", extra, StringComparison.Ordinal);
            Assert.Contains("Do not assume prior PoB2 stats or gear.", extra, StringComparison.Ordinal);
            Assert.DoesNotContain("Source:", extra, StringComparison.Ordinal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task NotifyPob2BuildChanged_ignores_generic_profiles_and_clears_on_profile_switch()
    {
        var llm = new FakeLlm();
        var cfg = new AppConfig();
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, clock: new FixedClock());
        try
        {
            h.Orch.MarkReady();
            h.Orch.NotifyPob2BuildChanged(MakeSnapshot("poe2-build.xml"));
            await h.Orch.SwitchProfileToAsync("general");

            h.Orch.NotifyPob2BuildChanged(MakeSnapshot("ignored.xml"));
            Assert.True(await h.Orch.SubmitTextTurnAsync("general question", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.DoesNotContain("[POB2 BUILD", llm.Requests[0].ExtraContext, StringComparison.Ordinal);

            await h.Orch.SwitchProfileToAsync("poe2");
            Assert.True(await h.Orch.SubmitTextTurnAsync("poe2 question", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.DoesNotContain("[POB2 BUILD", llm.Requests[1].ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task NotifyPob2BuildChanged_pending_context_clears_on_reset()
    {
        var llm = new FakeLlm();
        var h = new OrchestratorHarness(llm: llm, clock: new FixedClock());
        try
        {
            h.Orch.MarkReady();
            h.Orch.NotifyPob2BuildChanged(MakeSnapshot("reset.xml"));

            await h.Orch.ResetSessionAsync();

            Assert.True(await h.Orch.SubmitTextTurnAsync("after reset", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.DoesNotContain("[POB2 BUILD", Assert.Single(llm.Requests).ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task NotifyPob2BuildChanged_pending_context_clears_on_compaction()
    {
        var h = new CompactionHarness();
        try
        {
            await h.TwoTurnsAsync();
            h.Orch.NotifyPob2BuildChanged(MakeSnapshot("compact.xml"));

            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.WaitCompactionIdleAsync();

            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("after compaction", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.DoesNotContain(
                "[POB2 BUILD",
                h.Llm.Requests[^1].ExtraContext,
                StringComparison.Ordinal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task NotifyPob2BuildChanged_restores_pending_context_after_failed_turn_when_unchanged()
    {
        var llm = new FailThenSucceedLlm();
        var h = new OrchestratorHarness(llm: llm);
        try
        {
            h.Orch.MarkReady();
            h.Orch.NotifyPob2BuildChanged(MakeSnapshot("restore.xml"));

            await h.RunPttAsync(PttMode.Voice, 0.0, 1.0);
            Assert.Single(llm.Requests);
            Assert.Contains("restore.xml", llm.Requests[0].ExtraContext, StringComparison.Ordinal);

            await h.RunPttAsync(PttMode.Voice, 2.0, 3.0);
            Assert.Equal(2, llm.Requests.Count);
            Assert.Contains("restore.xml", llm.Requests[1].ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task NotifyPob2BuildChanged_does_not_overwrite_newer_context_after_failed_turn()
    {
        var llm = new FailThenSucceedLlm();
        var h = new OrchestratorHarness(llm: llm);
        try
        {
            h.Orch.MarkReady();
            llm.OnFirstFailure = () => h.Orch.NotifyPob2BuildChanged(MakeSnapshot("newer.xml"));
            h.Orch.NotifyPob2BuildChanged(MakeSnapshot("older.xml"));

            await h.RunPttAsync(PttMode.Voice, 0.0, 1.0);
            await h.RunPttAsync(PttMode.Voice, 2.0, 3.0);

            Assert.Equal(2, llm.Requests.Count);
            Assert.Contains("newer.xml", llm.Requests[1].ExtraContext, StringComparison.Ordinal);
            Assert.DoesNotContain("older.xml", llm.Requests[1].ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public void BackseatAgySetup_appends_pob2_block_only_for_poe2_profiles_before_tools_index()
    {
        var memory = new FakeMemoryService();
        var seenProfiles = new List<string>();
        var setup = new BackseatAgySetup(
            memory,
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "token",
            memoryConfig: new MemoryConfig(),
            memCliPath: "unused",
            liveCharacter: () => "Witchy",
            pob2ContextProvider: profile =>
            {
                seenProfiles.Add(profile.Key);
                return "[POB2 BUILD SNAPSHOT]\nSource: deadeye.xml";
            });
        GameProfile poe2 = new("poe2", "Path of Exile 2") { MemorySchema = "poe2" };
        GameProfile general = new("general", "General Gaming") { MemorySchema = "generic" };

        IReadOnlyList<string> poe2Parts = setup.SystemPromptParts(poe2);
        IReadOnlyList<string> generalParts = setup.SystemPromptParts(general);

        Assert.Equal(FakeMemoryServiceDefaultParts, poe2Parts.Take(3));
        Assert.Equal("[POB2 BUILD SNAPSHOT]\nSource: deadeye.xml", poe2Parts[3]);
        Assert.StartsWith("[BACKSEAT MEMORY]", poe2Parts[^1], StringComparison.Ordinal);
        Assert.Single(generalParts);
        Assert.StartsWith("[INPUT CHANNELS]", generalParts[0], StringComparison.Ordinal);
        Assert.Contains("on-demand screenshots", generalParts[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            generalParts,
            part => part.Contains("[BACKSEAT MEMORY]", StringComparison.Ordinal)
                || part.Contains("[DURABLE MEMORY", StringComparison.Ordinal)
                || part.Contains("[CHARACTER MEMORY", StringComparison.Ordinal));
        Assert.DoesNotContain(generalParts, part => part.Contains("[POB2 BUILD SNAPSHOT]", StringComparison.Ordinal));
        Assert.Equal(["poe2"], seenProfiles);
    }

    [Fact]
    public void BackseatAgySetup_omits_pob2_block_for_empty_throwing_or_disabled_provider()
    {
        GameProfile poe2 = new("poe2", "Path of Exile 2") { MemorySchema = "poe2" };
        var empty = new BackseatAgySetup(
            new FakeMemoryService(),
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "token",
            memoryConfig: new MemoryConfig(),
            memCliPath: "unused",
            pob2ContextProvider: _ => "   ");
        Assert.DoesNotContain(
            empty.SystemPromptParts(poe2),
            part => part.Contains("[POB2 BUILD SNAPSHOT]", StringComparison.Ordinal));

        var throwing = new BackseatAgySetup(
            new FakeMemoryService(),
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "token",
            memoryConfig: new MemoryConfig(),
            memCliPath: "unused",
            pob2ContextProvider: _ => throw new InvalidOperationException("provider failed"));
        IReadOnlyList<string> throwingParts = throwing.SystemPromptParts(poe2);
        Assert.Equal(4, throwingParts.Count);
        Assert.StartsWith("[BACKSEAT MEMORY]", throwingParts[^1], StringComparison.Ordinal);

        var disabledMemory = new BackseatAgySetup(
            new FakeMemoryService(),
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "token",
            memoryConfig: new MemoryConfig { Enabled = false },
            memCliPath: "unused",
            pob2ContextProvider: _ => "[POB2 BUILD SNAPSHOT]\nSource: disabled.xml");
        Assert.Empty(disabledMemory.SystemPromptParts(poe2));
    }

    [Fact]
    public void CliSessionSetup_forwards_pob2_provider_to_inner_setup_for_all_cli_providers()
    {
        var setup = new CliSessionSetup(
            new FakeMemoryService(),
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "token",
            memoryConfig: new MemoryConfig(),
            memCliPath: "unused",
            liveCharacter: () => "Witchy",
            pob2ContextProvider: profile => profile.MemorySchema.Equals("poe2", StringComparison.OrdinalIgnoreCase)
                ? "[POB2 BUILD SNAPSHOT]\nSource: cli-build.xml"
                : "");
        GameProfile poe2 = new("poe2", "Path of Exile 2") { MemorySchema = "poe2" };
        GameProfile customPoe2 = new("hc", "Hardcore") { MemorySchema = "POE2" };
        GameProfile general = new("general", "General Gaming") { MemorySchema = "generic" };

        IReadOnlyList<string> poe2Parts = setup.SystemPromptParts(poe2);
        IReadOnlyList<string> customParts = setup.SystemPromptParts(customPoe2);
        IReadOnlyList<string> generalParts = setup.SystemPromptParts(general);

        Assert.Equal(6, poe2Parts.Count);
        Assert.Equal("[POB2 BUILD SNAPSHOT]\nSource: cli-build.xml", poe2Parts[3]);
        Assert.StartsWith("[BACKSEAT MEMORY]", poe2Parts[4], StringComparison.Ordinal);
        Assert.Contains("Memory tool shim invocation", poe2Parts[5], StringComparison.Ordinal);
        Assert.Contains("[POB2 BUILD SNAPSHOT]", customParts[3], StringComparison.Ordinal);
        Assert.DoesNotContain(
            generalParts,
            part => part.Contains("[POB2 BUILD SNAPSHOT]", StringComparison.Ordinal));
    }

    private static readonly string[] FakeMemoryServiceDefaultParts =
    [
        "[CHARACTER MEMORY rev 3, updated 2026-12-15 21:04]",
        "Character: Witch, Lich, level 42",
        "[/CHARACTER MEMORY]",
    ];

    private static string MakeItem(string name, string itemClass = "Bows") =>
        $"Item Class: {itemClass}\r\nRarity: Rare\r\n{name}\r\nDualstring Bow\r\n--------\r\nBody";

    private static Pob2BuildSnapshot MakeSnapshot(string sourceLabel) => new()
    {
        SchemaVersion = 1,
        ProfileKey = "poe2",
        SourceKind = "xml_file",
        SourcePath = $@"C:\Builds\{sourceLabel}",
        SourceLabel = sourceLabel,
        SyncedAtUtc = BaseTime,
        ContentSha256 = "sha",
        Build = new Pob2BuildInfo
        {
            Level = 88,
            ClassName = "Ranger",
            AscendClassName = "Deadeye",
            MainSocketGroup = 1,
            TargetVersion = "0_2",
            Stats = new Pob2BuildStats
            {
                Life = 1950,
                EnergyShield = 2100,
                FireResist = 75,
                ColdResist = 75,
                LightningResist = 75,
                ChaosResist = 42,
                CombinedDps = 142500,
            },
        },
        Tree = new Pob2TreeSection
        {
            ActiveSpecIndex = 1,
            ActiveSpecTitle = "Endgame",
            TreeVersion = "0_2",
            AllocatedNodeCount = 96,
            JewelSocketCount = 3,
        },
    };

    private sealed class FixedClock : IClock
    {
        public double MonotonicSeconds => 100.0;

        public double UnixSeconds => 100.0;

        public DateTimeOffset UtcNow => new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class ListLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }

    private sealed class FailThenSucceedLlm : FakeLlm
    {
        private int _failuresRemaining = 1;

        public Action? OnFirstFailure { get; set; }

        public override async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            await Task.Yield();
            if (_failuresRemaining > 0)
            {
                _failuresRemaining--;
                OnFirstFailure?.Invoke();
                throw new InvalidOperationException("simulated turn failure");
            }

            yield return "Recovered answer.";
        }
    }
}
