using Xunit;
using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;

namespace Backseat.Core.Tests.Llm;

[CollectionDefinition("AgyBackend", DisableParallelization = true)]
public sealed class AgyBackendCollection
{
}

internal static class AgyTestSupport
{
    public const string SystemPrompt = "SYSTEM PROMPT";

    public static string RepoRoot { get; } = FindRepoRoot();

    public static string FakeAgyScript { get; } = Path.Combine(
        RepoRoot,
        "dotnet",
        "tests",
        "Backseat.Core.Tests",
        "Fixtures",
        "Agy",
        "fake_agy.ps1");

    public static string FakeMemCliScript { get; } = Path.Combine(
        RepoRoot,
        "dotnet",
        "tests",
        "Backseat.Core.Tests",
        "Fixtures",
        "Agy",
        "fake_mem_cli.ps1");

    public static GameProfile TestProfile(string key = "test")
        => new(key, "Test Game")
        {
            SystemPrompt = SystemPrompt,
            WhisperPrompt = "test whisper",
        };

    public static string[] FakeAgyCommand(string mode, string logPath)
    {
        return
        [
            "powershell.exe",
            "-NoProfile",
            "-NonInteractive",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            FakeAgyScript,
            "-Mode",
            mode,
            "-LogPath",
            logPath,
        ];
    }

    public static List<JsonElement> ReadLog(string logPath)
    {
        var entries = new List<JsonElement>();
        if (!File.Exists(logPath))
        {
            return entries;
        }

        using var stream = new FileStream(
            logPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                entries.Add(doc.RootElement.Clone());
            }
            catch (JsonException)
            {
                // Ignore torn lines from a killed fake process.
            }
        }

        return entries;
    }

    public static async Task<JsonElement> WaitForLogAsync(
        string logPath,
        Func<JsonElement, bool> predicate,
        int timeoutMs = 15000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            foreach (JsonElement entry in ReadLog(logPath))
            {
                if (predicate(entry))
                {
                    return entry;
                }
            }

            await Task.Delay(25).ConfigureAwait(false);
        }

        throw new InvalidOperationException("Timed out waiting for fake agy log entry");
    }

    public static async Task<string> AskAsync(
        AgyBackend backend,
        CopilotRequest request,
        CancellationToken ct = default)
    {
        var builder = new StringBuilder();
        await foreach (string token in backend.AskStreamAsync(request, ct).ConfigureAwait(false))
        {
            builder.Append(token);
        }

        return builder.ToString();
    }

    public static CopilotRequest Voice(string transcript)
        => new(transcript, PttMode.Voice, [], [], string.Empty);

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "dotnet", "Backseat.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root from test base directory");
    }
}

internal sealed class FakeClock : IClock
{
    public double MonotonicSeconds { get; set; }

    public double UnixSeconds => MonotonicSeconds;

    public DateTimeOffset UtcNow => DateTimeOffset.UnixEpoch.AddSeconds(MonotonicSeconds);

    public void Advance(double seconds) => MonotonicSeconds += seconds;
}

internal sealed class FakeMemoryService : IMemoryService
{
    public List<(string SessionId, string ProfileKey)> Bound { get; } = [];

    public List<(string ProfileKey, string LiveCharacter)> RenderCalls { get; } = [];

    public List<string> PromptParts { get; set; } =
    [
        "[CHARACTER MEMORY rev 3, updated 2026-12-15 21:04]",
        "Character: Witch, Lich, level 42",
        "[/CHARACTER MEMORY]",
    ];

    public Exception? RenderError { get; set; }

    public MemoryView View(string profileKey) => new();

    public IReadOnlyList<GearSlotInfo> GearSlots(string profileKey) => [];

    public ApplyResult Apply(
        string profileKey,
        OpsRequest request,
        MemoryOrigin origin,
        string? sessionId = null) => new();

    public ApplyResult Undo(
        string profileKey,
        int? rev = null,
        MemoryOrigin origin = MemoryOrigin.Undo) => new();

    public IReadOnlyList<MemoryHistoryEntry> History(string profileKey, int limit = 20) => [];

    public HandoffInfo? GetHandoff(string profileKey) => null;

    public ApplyResult WriteHandoff(
        string profileKey,
        Handoff handoff,
        MemoryOrigin origin = MemoryOrigin.Compaction) => new();

    public ApplyResult? ClearHandoff(string profileKey, MemoryOrigin origin) => null;

    public IReadOnlyList<string> RenderPromptParts(string profileKey, string liveCharacter = "")
    {
        RenderCalls.Add((profileKey, liveCharacter));
        if (RenderError is not null)
        {
            throw RenderError;
        }

        return [.. PromptParts];
    }

    public string RenderUpdateContext(string profileKey, IReadOnlySet<ChangeKind> kinds) => string.Empty;

    public void BeginTurn(TurnContext ctx)
    {
    }

    public void EndTurn(string turnId)
    {
    }

    public void BindSession(string sessionId, string profileKey)
        => Bound.Add((sessionId, profileKey));

    public string? SessionProfile(string sessionId)
        => Bound.FirstOrDefault(item => item.SessionId == sessionId).ProfileKey;

    public MemoryEvent? Reconcile(string profileKey) => null;

    public void AddListener(Action<MemoryEvent> listener)
    {
    }

    public void Close()
    {
    }

    public void Dispose()
    {
    }
}

internal sealed class FakeSessionSetup : IAgySessionSetup
{
    public List<string> Parts { get; set; } = [];

    public string SessionId { get; set; } = "s-abc123def456";

    public Queue<string> SessionIds { get; } = new();

    public List<string> ExtraArgs { get; set; } = [];

    public Dictionary<string, string> ExtraEnv { get; set; } = new(StringComparer.Ordinal);

    public Exception? Fail { get; set; }

    public List<(string Workdir, string ProfileKey)> Spawns { get; } = [];

    public int PromptCalls { get; private set; }

    public List<string> Closed { get; } = [];

    public AgySpawnPlan PrepareSpawn(string workdir, GameProfile profile)
    {
        Spawns.Add((workdir, profile.Key));
        if (Fail is not null)
        {
            throw Fail;
        }

        string sid = SessionIds.Count > 0 ? SessionIds.Dequeue() : SessionId;
        return new AgySpawnPlan(
            sid,
            [.. ExtraArgs],
            new Dictionary<string, string>(ExtraEnv, StringComparer.Ordinal));
    }

    public IReadOnlyList<string> SystemPromptParts(GameProfile profile)
    {
        PromptCalls++;
        return [.. Parts];
    }

    public void OnSessionClosed(string sessionId) => Closed.Add(sessionId);
}
