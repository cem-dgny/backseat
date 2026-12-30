using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;

namespace Backseat.Core.Tests.Memory;

/// <summary>
/// Shared deterministic fixtures, temp-backed configuration builders, scripted
/// fake backend, and scorecard math for the Living Memory v2 Stage 1 eval
/// suite. Every fixture keeps all I/O inside the caller supplied temp root.
/// </summary>
internal static class LivingMemoryEvalFixtures
{
    public static readonly DateTimeOffset BaseNow =
        new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    public static string ProfilesDirectory(Infrastructure.TempDirectory temp) =>
        temp.Combine("profiles");

    public static AppConfig CreateConfig(
        Infrastructure.TempDirectory temp,
        IReadOnlyList<string> profileKeys,
        Func<string, string>? promptFactory = null,
        Action<AppConfig>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(temp);
        ArgumentNullException.ThrowIfNull(profileKeys);
        if (profileKeys.Count == 0)
        {
            throw new ArgumentException("At least one profile key is required.", nameof(profileKeys));
        }

        string profiles = temp.CreateDirectory("profiles");
        var map = new Dictionary<string, GameProfile>(StringComparer.Ordinal);
        foreach (string key in profileKeys)
        {
            string displayName = DisplayNameFor(key);
            string promptPath = Path.Combine(profiles, key + ".md");
            string prompt = promptFactory?.Invoke(key)
                ?? $"# {displayName}\nProfile notes for {displayName}.\n";
            File.WriteAllText(promptPath, prompt);
            map[key] = new GameProfile(key, displayName)
            {
                PromptFile = promptPath,
                GearFile = Path.Combine(profiles, key + "_gear.md"),
                CharacterFile = Path.Combine(profiles, key + "_character.json"),
                HandoffFile = Path.Combine(profiles, key + "_handoff.md"),
                MemorySchema = string.Equals(key, "poe2", StringComparison.Ordinal)
                    ? "poe2"
                    : "generic",
            };
        }

        var cfg = new AppConfig
        {
            Profiles = map,
            ActiveProfileKey = profileKeys[0],
        };
        cfg.Memory.Enabled = true;
        cfg.Memory.AutoCapture = true;
        cfg.Poe2.Enabled = false;
        cfg.Llm.AutoCompact = false;
        cfg.Llm.CompactIdleSeconds = 0;
        configure?.Invoke(cfg);
        return cfg;
    }

    public static string DisplayNameFor(string key) => key switch
    {
        "poe2" => "Path of Exile 2",
        "elden-ring" => "Elden Ring",
        "factorio" => "Factorio",
        _ => key,
    };

    public static MemoryService CreateMemoryService(
        AppConfig cfg,
        string profiles,
        DateTimeOffset? fixedNow = null)
    {
        DateTimeOffset now = fixedNow ?? BaseNow;
        return new MemoryService(
            cfg,
            acquireLock: false,
            profilesDirectory: profiles,
            utcNow: () => now);
    }

    public static CopilotOrchestrator CreateOrchestrator(
        AppConfig cfg,
        MemoryService memory,
        EvalLlm llm,
        SoulStore? soulStore = null,
        GameCoachingStore? coachingStore = null)
    {
        return new CopilotOrchestrator(
            cfg,
            new EvalStt(),
            new EvalTts(),
            llm,
            new EvalRecorder(),
            new EvalAudioPlayer(),
            new EvalScreenCapture(),
            new EvalClipboard(),
            staging: new StagingManager(cfg.Screen),
            memory: memory,
            soulStore: soulStore,
            coachingStore: coachingStore);
    }

    public static string BuildCompactionReply(
        IEnumerable<string>? currentGoal = null,
        IEnumerable<string>? recentDecisions = null,
        IEnumerable<string>? openQuestions = null,
        IEnumerable<string>? activeWarnings = null,
        IEnumerable<string>? memoryFacts = null,
        IEnumerable<string>? journalEntries = null)
    {
        static JsonArray Array(IEnumerable<string>? items)
        {
            var array = new JsonArray();
            if (items is not null)
            {
                foreach (string item in items)
                {
                    array.Add(item);
                }
            }

            return array;
        }

        var obj = new JsonObject
        {
            ["current_goal"] = Array(currentGoal ?? ["Reach maps"]),
            ["recent_decisions"] = Array(recentDecisions),
            ["open_questions"] = Array(openQuestions),
            ["active_warnings"] = Array(activeWarnings),
            ["memory_facts"] = Array(memoryFacts),
            ["journal_entries"] = Array(journalEntries),
        };
        return obj.ToJsonString();
    }

    public static string BuildSideChannelReply(string visibleAnswer, string payload) =>
        visibleAnswer + Environment.NewLine + "<backseat-mem>" + payload + "</backseat-mem>";

    public static int CountOccurrences(string text, string needle)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(needle))
        {
            return 0;
        }

        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    public static double Percentile(IReadOnlyList<double> values, double percentile)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return 0.0;
        }

        var sorted = new List<double>(values);
        sorted.Sort();
        double clamped = Math.Clamp(percentile, 0.0, 1.0);
        int index = (int)Math.Ceiling(clamped * sorted.Count) - 1;
        index = Math.Clamp(index, 0, sorted.Count - 1);
        return sorted[index];
    }

    public static string FormatRatio(int achieved, int total)
    {
        if (total <= 0)
        {
            return "0/0 (0.0%)";
        }

        double percent = achieved * 100.0 / total;
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}/{1} ({2:0.0}%)",
            achieved,
            total,
            percent);
    }

}

/// <summary>
/// Deterministic scripted fake LLM backend. No network, no subprocess, no live
/// model calls. Replies and compaction payloads are pure functions of turn
/// index so every eval run is repeatable.
/// </summary>
internal sealed class EvalLlm : ILlmBackend
{
    private readonly object _gate = new();
    private readonly List<CopilotRequest> _requests = [];
    private readonly List<GameProfile> _resets = [];
    private int _askCount;
    private int _compactCount;

    public IReadOnlyList<CopilotRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    public IReadOnlyList<GameProfile> Resets
    {
        get
        {
            lock (_gate)
            {
                return [.. _resets];
            }
        }
    }

    public int AskCount
    {
        get
        {
            lock (_gate)
            {
                return _askCount;
            }
        }
    }

    public int CompactCalls
    {
        get
        {
            lock (_gate)
            {
                return _compactCount;
            }
        }
    }

    public Func<int, CopilotRequest, string> ReplyFactory { get; set; } =
        (_, _) => "Deterministic eval answer.";

    public Func<int, string> CompactionReplyFactory { get; set; } =
        _ => LivingMemoryEvalFixtures.BuildCompactionReply();

    public bool SupportsCompaction { get; set; } = true;

    public ContextUsageInfo? LastContextUsage => null;

    public Task StartAsync(GameProfile profile, CancellationToken ct = default) =>
        Task.CompletedTask;

    public async IAsyncEnumerable<string> AskStreamAsync(
        CopilotRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        int turn;
        lock (_gate)
        {
            _requests.Add(request);
            turn = ++_askCount;
        }

        string reply = ReplyFactory(turn, request);
        await Task.Yield();
        if (ct.IsCancellationRequested)
        {
            yield break;
        }

        yield return reply;
    }

    public Task ResetAsync(GameProfile profile, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _resets.Add(profile);
        }

        return Task.CompletedTask;
    }

    public Task<CompactResult> CompactAsync(
        string requestText,
        Func<string, ApplyResult> accept,
        CancellationToken ct,
        double timeoutSeconds)
    {
        int call;
        lock (_gate)
        {
            call = ++_compactCount;
        }

        if (ct.IsCancellationRequested)
        {
            return Task.FromResult(new CompactResult(CompactOutcomes.Cancelled));
        }

        string reply = CompactionReplyFactory(call);
        accept(reply);
        return Task.FromResult(new CompactResult(CompactOutcomes.Done));
    }

    public Task CloseAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class EvalStt : ISpeechToText
{
    public string ModelName => "eval-stt";

    public string ConfiguredDevice => "cpu";

    public string ActiveDevice => "cpu";

    public void Warmup()
    {
    }

    public string Transcribe(float[] audio16kMono, string initialPrompt) => "what should I do next?";
}

internal sealed class EvalTts : ITextToSpeech
{
    public string Voice => "eval-voice";

    public string ConfiguredDevice => "cpu";

    public string ActiveDevice => "cpu";

    public void Warmup()
    {
    }

    public SpeechPcm Synthesize(string text) => new([0.1f, 0.2f], 24000);
}

internal sealed class EvalRecorder : IAudioRecorder
{
    public event Action<double, double>? LevelChanged
    {
        add { }
        remove { }
    }

    public void StartStream()
    {
    }

    public void BeginRecording()
    {
    }

    public float[] EndRecording() => [];

    public void Dispose()
    {
    }
}

internal sealed class EvalAudioPlayer : IAudioPlayer
{
    public void Start()
    {
    }

    public void Enqueue(SpeechPcm pcm)
    {
    }

    public void Cancel()
    {
    }

    public Task<bool> WaitUntilDoneAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
        Task.FromResult(true);

    public void Close()
    {
    }

    public void Dispose()
    {
    }
}

internal sealed class EvalScreenCapture : IScreenCapture
{
    public CapturedImage? Capture(ScreenConfig cfg) => null;
}

internal sealed class EvalClipboard : IClipboard
{
    public string? ReadText(int maxChars = 12000) => null;

    public void WriteText(string text)
    {
    }
}
