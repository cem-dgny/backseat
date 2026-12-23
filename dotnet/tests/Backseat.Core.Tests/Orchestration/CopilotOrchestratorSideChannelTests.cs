using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;
using Backseat.Core.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class CopilotOrchestratorSideChannelTests
{
    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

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
            lock (Entries)
            {
                Entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }

    private sealed class SideChannelHarness : IAsyncDisposable
    {
        public SideChannelHarness(
            TempDirectory temp,
            string[] deltas,
            bool memoryEnabled = true,
            bool confirmMassChanges = true,
            Action<MemoryService>? seed = null)
        {
            string profiles = temp.CreateDirectory("profiles");
            string prompt = temp.WriteFile(
                "profiles/poe2.md",
                "# Build Guide\nTarget build: Chaos Dot Witch\n");
            var poe2 = new GameProfile("poe2", "Path of Exile 2")
            {
                PromptFile = prompt,
                GearFile = Path.Combine(profiles, "poe2_gear.md"),
                CharacterFile = Path.Combine(profiles, "poe2_character.json"),
                HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
                MemorySchema = "poe2",
            };
            Cfg = new AppConfig
            {
                Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
                {
                    ["poe2"] = poe2,
                },
                ActiveProfileKey = "poe2",
            };
            Cfg.Memory.Enabled = memoryEnabled;
            Cfg.Memory.ConfirmMassChanges = confirmMassChanges;
            Cfg.Llm.CompactIdleSeconds = 0;
            ProfilesDirectory = profiles;
            CharacterPath = poe2.CharacterFile;
            MemoryIndexPath = Path.Combine(profiles, "memory", "poe2", "MEMORY.md");

            Memory = new MemoryService(Cfg, acquireLock: false, profilesDirectory: profiles);
            seed?.Invoke(Memory);

            Llm = new FakeLlm { Deltas = deltas };
            Orch = new CopilotOrchestrator(
                Cfg,
                Stt,
                Tts,
                Llm,
                Recorder,
                Player,
                Screen,
                Clipboard,
                chimes: Chimes.Player,
                staging: new StagingManager(Cfg.Screen),
                memory: Memory,
                eventSink: Sink,
                logger: Logger);
            Orch.MarkReady();
        }

        public AppConfig Cfg { get; }

        public string ProfilesDirectory { get; }

        public string CharacterPath { get; }

        public string MemoryIndexPath { get; }

        public MemoryService Memory { get; }

        public FakeLlm Llm { get; }

        public FakeStt Stt { get; } = new();

        public FakeTts Tts { get; } = new();

        public FakeAudioPlayer Player { get; } = new();

        public FakeRecorder Recorder { get; } = new();

        public FakeScreenCapture Screen { get; } = new();

        public FakeClipboard Clipboard { get; } = new();

        public FakeChimes Chimes { get; } = new();

        public FakeSink Sink { get; } = new();

        public RecordingLogger Logger { get; } = new();

        public CopilotOrchestrator Orch { get; }

        public async Task RunTurnAsync(string text = "tell me")
        {
            Assert.True(await Orch.SubmitTextTurnAsync(text, speakReply: true));
            await Orch.WaitForTurnIdleAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await Orch.CloseAsync();
            Memory.Dispose();
        }
    }

    private static void SeedSkills(MemoryService service, params (string Name, int Level)[] skills)
    {
        var array = new JsonArray();
        foreach ((string name, int level) in skills)
        {
            array.Add(new JsonObject
            {
                ["name"] = name,
                ["level"] = level,
            });
        }

        service.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    new JsonObject
                    {
                        ["op"] = "skills.set",
                        ["skills"] = array,
                    },
                ],
                Reason = "seed",
            },
            MemoryOrigin.Ui);
    }

    private static string[] SplitIntoChunks(string text, int size)
    {
        var chunks = new List<string>();
        for (int i = 0; i < text.Length; i += size)
        {
            chunks.Add(text.Substring(i, Math.Min(size, text.Length - i)));
        }

        return [.. chunks];
    }

    [Fact]
    public async Task Streamed_side_channel_is_stripped_and_applied_with_undo_and_no_self_reload()
    {
        using var temp = new TempDirectory();
        const string visible = "Got it, Spark is level 4 now.";
        const string payload =
            """{"reason":"Upgraded Spark","ops":[{"op":"skills.upsert","skills":[{"name":"Spark","level":4}]}]}""";
        string full = visible + "\n<backseat-mem>" + payload + "</backseat-mem>";

        await using var h = new SideChannelHarness(
            temp,
            SplitIntoChunks(full, 2),
            seed: memory => SeedSkills(memory, ("Spark", 3), ("Contagion", 2)));
        var events = new List<MemoryEvent>();
        h.Memory.AddListener(events.Add);
        int historyBefore = h.Memory.History("poe2").Count;

        await h.RunTurnAsync("I upgraded Spark to level 4.");

        Assert.Equal(1, h.Orch.TurnCount);
        Assert.Empty(h.Sink.Errors);
        Assert.NotEmpty(h.Sink.Tokens);
        string tokens = string.Concat(h.Sink.Tokens.Select(token => token.Text));
        Assert.Equal(visible, tokens);
        Assert.DoesNotContain("<backseat-mem>", tokens, StringComparison.Ordinal);
        Assert.DoesNotContain(payload, tokens, StringComparison.Ordinal);
        Assert.All(
            h.Tts.Synthesized,
            sentence =>
            {
                Assert.DoesNotContain("<backseat-mem>", sentence, StringComparison.Ordinal);
                Assert.DoesNotContain(payload, sentence, StringComparison.Ordinal);
            });
        Assert.NotEmpty(h.Tts.Synthesized);

        (string turnId, string answer, _, _, _, _) = Assert.Single(h.Sink.TurnDone);
        Assert.Equal(visible, answer);
        Assert.DoesNotContain("<backseat-mem>", answer, StringComparison.Ordinal);

        MemoryView view = h.Memory.View("poe2");
        Assert.Equal(4, view.Skills.Single(skill => skill.Name == "Spark").Level);
        Assert.Equal(historyBefore + 1, h.Memory.History("poe2").Count);
        MemoryHistoryEntry latest = h.Memory.History("poe2")[0];
        Assert.Equal(MemoryOrigin.Agent, latest.Origin);

        MemoryEvent applied = Assert.Single(events);
        Assert.Equal(MemoryOrigin.Agent, applied.Origin);
        Assert.Equal(turnId, applied.TurnId);
        Assert.Equal(view.Rev, applied.Rev);
        Assert.Contains(ChangeKind.Skills, applied.Kinds);
        Assert.NotEmpty(h.Sink.MemoryUpdates);
        Assert.Equal(turnId, h.Sink.MemoryUpdates[^1].TurnId);
        Assert.Empty(h.Orch.PendingContextUpdates);

        Assert.Contains(
            h.Logger.Entries,
            entry => entry.Level == LogLevel.Information
                && entry.Message.Contains("side_channel_blocks=1", StringComparison.Ordinal)
                && entry.Message.Contains(
                    $"side_channel_ops={applied.Changes.Count}",
                    StringComparison.Ordinal)
                && entry.Message.Contains("side_channel_status=applied", StringComparison.Ordinal)
                && entry.Message.Contains($"side_channel_rev={view.Rev}", StringComparison.Ordinal));

        h.Llm.Deltas = ["Next answer."];
        await h.RunTurnAsync("next");
        Assert.Equal(2, h.Llm.Requests.Count);
        Assert.Equal("", h.Llm.Requests[1].ExtraContext);
        Assert.Empty(h.Orch.PendingContextUpdates);

        ApplyResult undone = h.Memory.Undo("poe2");
        Assert.Equal(applied.Rev, undone.Changes[0].Undoes);
        Assert.Equal(3, h.Memory.View("poe2").Skills.Single(skill => skill.Name == "Spark").Level);
    }

    [Fact]
    public async Task Mass_removal_holds_for_confirmation_and_queues_context_note()
    {
        using var temp = new TempDirectory();
        const string payload =
            """{"reason":"wipe build","ops":[{"op":"skills.remove","names":["Spark","Contagion","Flame Wall"]}]}""";
        string full = "I held that change for confirmation.\n<backseat-mem>" + payload + "</backseat-mem>";

        await using var h = new SideChannelHarness(
            temp,
            SplitIntoChunks(full, 5),
            confirmMassChanges: true,
            seed: memory => SeedSkills(
                memory,
                ("Spark", 3),
                ("Contagion", 2),
                ("Flame Wall", 2),
                ("Frost Bomb", 2)));
        string beforeText = File.ReadAllText(h.CharacterPath);
        int revBefore = h.Memory.View("poe2").Rev;
        int historyBefore = h.Memory.History("poe2").Count;

        await h.RunTurnAsync("Remove those skills.");

        Assert.Equal(1, h.Orch.TurnCount);
        Assert.Empty(h.Sink.Errors);
        Assert.Single(h.Sink.TurnDone);
        string tokens = string.Concat(h.Sink.Tokens.Select(token => token.Text));
        Assert.DoesNotContain("<backseat-mem>", tokens, StringComparison.Ordinal);
        Assert.Equal(beforeText, File.ReadAllText(h.CharacterPath));
        Assert.Equal(revBefore, h.Memory.View("poe2").Rev);
        Assert.Equal(historyBefore, h.Memory.History("poe2").Count);
        Assert.Equal(4, h.Memory.View("poe2").Skills.Count);

        string note = Assert.Single(h.Orch.PendingContextUpdates);
        Assert.StartsWith("[BACKSEAT MEMORY HELD: ", note, StringComparison.Ordinal);
        Assert.Contains("ask the player to confirm before retrying", note, StringComparison.Ordinal);
        Assert.Contains(
            h.Logger.Entries,
            entry => entry.Level == LogLevel.Warning
                && entry.Message.Contains("held for confirmation", StringComparison.Ordinal));
        Assert.Contains(
            h.Logger.Entries,
            entry => entry.Message.Contains(
                "side_channel_status=needs_confirmation",
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task Secret_payload_is_rejected_without_disk_change_or_secret_log()
    {
        using var temp = new TempDirectory();
        const string secret = "sk-proj-1234567890abcdef12345678";
        const string payload =
            """{"reason":"save","ops":[{"op":"memory.add","fact":"My API key is sk-proj-1234567890abcdef12345678"}]}""";
        string full = "I did not save that key.\n<backseat-mem>" + payload + "</backseat-mem>";

        await using var h = new SideChannelHarness(temp, SplitIntoChunks(full, 3));

        await h.RunTurnAsync("Remember my API key.");

        Assert.Equal(1, h.Orch.TurnCount);
        Assert.Empty(h.Sink.Errors);
        (_, string answer, _, _, _, _) = Assert.Single(h.Sink.TurnDone);
        Assert.Equal("I did not save that key.", answer);
        string tokens = string.Concat(h.Sink.Tokens.Select(token => token.Text));
        Assert.Equal("I did not save that key.", tokens);
        Assert.DoesNotContain(secret, tokens, StringComparison.Ordinal);
        Assert.All(
            h.Tts.Synthesized,
            sentence => Assert.DoesNotContain(secret, sentence, StringComparison.Ordinal));
        Assert.Empty(h.Memory.History("poe2"));
        Assert.False(File.Exists(h.CharacterPath));
        Assert.False(File.Exists(h.MemoryIndexPath));
        Assert.DoesNotContain(
            h.Logger.Entries,
            entry => entry.Message.Contains(secret, StringComparison.Ordinal));
        Assert.DoesNotContain(
            h.Logger.Entries,
            entry => entry.Message.Contains("sk-proj", StringComparison.Ordinal));
        Assert.Contains(
            h.Logger.Entries,
            entry => entry.Level == LogLevel.Warning
                && entry.Message.Contains("not applied", StringComparison.Ordinal));
        Assert.Contains(
            h.Logger.Entries,
            entry => entry.Message.Contains("side_channel_status=rejected", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Plain_qa_with_less_than_comparison_passes_through_unchanged()
    {
        using var temp = new TempDirectory();
        const string raw = "If your energy shield is < 200, avoid that pack.";
        await using var h = new SideChannelHarness(temp, SplitIntoChunks(raw, 3));
        var events = new List<MemoryEvent>();
        h.Memory.AddListener(events.Add);

        await h.RunTurnAsync("How much ES do I need?");

        Assert.Equal(1, h.Orch.TurnCount);
        Assert.Empty(h.Sink.Errors);
        string tokens = string.Concat(h.Sink.Tokens.Select(token => token.Text));
        Assert.Equal(raw, tokens);
        (_, string answer, _, _, _, _) = Assert.Single(h.Sink.TurnDone);
        Assert.Equal(raw, answer);
        Assert.Contains(
            h.Tts.Synthesized,
            sentence => sentence.Contains("< 200", StringComparison.Ordinal));
        Assert.Empty(events);
        Assert.Empty(h.Memory.History("poe2"));
        Assert.False(File.Exists(h.CharacterPath));
        Assert.False(File.Exists(h.MemoryIndexPath));
        Assert.Empty(h.Orch.PendingContextUpdates);
        Assert.Contains(
            h.Logger.Entries,
            entry => entry.Message.Contains("side_channel_status=none", StringComparison.Ordinal)
                && entry.Message.Contains("side_channel_blocks=0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unclosed_side_channel_tag_at_eof_never_leaks_and_warns()
    {
        using var temp = new TempDirectory();
        const string visible = "Here is the answer.";
        string full = visible + "\n<backseat-mem>{\"reason\":\"incomplete\",\"ops\":[";
        await using var h = new SideChannelHarness(temp, SplitIntoChunks(full, 2));

        await h.RunTurnAsync("question");

        Assert.Equal(1, h.Orch.TurnCount);
        Assert.Empty(h.Sink.Errors);
        string tokens = string.Concat(h.Sink.Tokens.Select(token => token.Text));
        Assert.Equal(visible, tokens);
        Assert.DoesNotContain("<backseat-mem>", tokens, StringComparison.Ordinal);
        Assert.DoesNotContain("incomplete", tokens, StringComparison.Ordinal);
        (_, string answer, _, _, _, _) = Assert.Single(h.Sink.TurnDone);
        Assert.Equal(visible, answer);
        Assert.All(
            h.Tts.Synthesized,
            sentence =>
            {
                Assert.DoesNotContain("<backseat-mem>", sentence, StringComparison.Ordinal);
                Assert.DoesNotContain("incomplete", sentence, StringComparison.Ordinal);
            });
        Assert.Empty(h.Memory.History("poe2"));
        Assert.Contains(
            h.Logger.Entries,
            entry => entry.Level == LogLevel.Warning
                && entry.Message.Contains("unclosed_tag=True", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Memory_disabled_still_filters_tags_and_skips_applier()
    {
        using var temp = new TempDirectory();
        const string visible = "Memory saving is off.";
        const string payload =
            """{"reason":"Upgraded Spark","ops":[{"op":"skills.upsert","skills":[{"name":"Spark","level":4}]}]}""";
        string full = visible + "\n<backseat-mem>" + payload + "</backseat-mem>";

        await using var h = new SideChannelHarness(
            temp,
            SplitIntoChunks(full, 4),
            memoryEnabled: false);

        await h.RunTurnAsync("save that");

        Assert.Equal(1, h.Orch.TurnCount);
        Assert.Empty(h.Sink.Errors);
        string tokens = string.Concat(h.Sink.Tokens.Select(token => token.Text));
        Assert.Equal(visible, tokens);
        Assert.DoesNotContain("<backseat-mem>", tokens, StringComparison.Ordinal);
        (_, string answer, _, _, _, _) = Assert.Single(h.Sink.TurnDone);
        Assert.Equal(visible, answer);
        Assert.All(
            h.Tts.Synthesized,
            sentence => Assert.DoesNotContain("<backseat-mem>", sentence, StringComparison.Ordinal));
        Assert.Empty(h.Memory.History("poe2"));
        Assert.False(File.Exists(h.CharacterPath));
        Assert.False(File.Exists(h.MemoryIndexPath));
        Assert.Empty(h.Sink.MemoryUpdates);
        Assert.Contains(
            h.Logger.Entries,
            entry => entry.Message.Contains("side_channel_status=none", StringComparison.Ordinal)
                && entry.Message.Contains("side_channel_blocks=1", StringComparison.Ordinal)
                && entry.Message.Contains("side_channel_ops=0", StringComparison.Ordinal));
    }
}
