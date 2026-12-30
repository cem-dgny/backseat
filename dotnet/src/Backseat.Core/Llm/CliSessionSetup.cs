using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Llm;

/// <summary>
/// Shared session-memory shim and temp-directory staging for non-agy CLIs.
/// Wraps <see cref="BackseatAgySetup"/> with the cmd shell so the memory shim is
/// callable from external CLIs without touching any global user tool directory.
/// </summary>
public sealed class CliSessionSetup : IAgySessionSetup
{
    private readonly BackseatAgySetup _inner;
    private readonly Func<string> _rpcUrl;
    private readonly string _memToken;
    private readonly ILogger _logger;
    private string _shimPath = string.Empty;
    private string _inboxDir = string.Empty;

    public CliSessionSetup(
        IMemoryService memory,
        Func<string> rpcUrl,
        string memToken,
        MemoryConfig memoryConfig,
        string memCliPath,
        IEnumerable<string>? denyWritePaths = null,
        Func<string>? liveCharacter = null,
        ILogger? logger = null,
        Func<GameProfile, string>? pob2ContextProvider = null,
        SoulStore? soulStore = null,
        TrustedResourceLinksStore? resourceLinksStore = null,
        GameCoachingStore? coachingStore = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(rpcUrl);
        ArgumentNullException.ThrowIfNull(memoryConfig);
        _rpcUrl = rpcUrl;
        _memToken = memToken ?? string.Empty;
        _logger = logger ?? NullLogger.Instance;
        _inner = new BackseatAgySetup(
            memory,
            rpcUrl,
            _memToken,
            memoryConfig,
            memCliPath,
            shell: AgyShell.Cmd,
            denyWritePaths: denyWritePaths,
            liveCharacter: liveCharacter,
            logger: logger,
            pob2ContextProvider: pob2ContextProvider,
            soulStore: soulStore,
            resourceLinksStore: resourceLinksStore,
            coachingStore: coachingStore);
    }

    public IReadOnlyDictionary<string, string> Environment { get; private set; }
        = new Dictionary<string, string>(StringComparer.Ordinal);

    public string? McpConfigPath { get; private set; }

    public string? McpEndpointUrl { get; private set; }

    public string? McpBearerToken { get; private set; }

    public string? McpSessionId { get; private set; }

    public AgySpawnPlan PrepareSpawn(string workdir, GameProfile profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workdir);
        ArgumentNullException.ThrowIfNull(profile);

        AgySpawnPlan plan = _inner.PrepareSpawn(workdir, profile);
        string resolvedWorkdir = Path.GetFullPath(workdir);
        string shimPath = Path.GetFullPath(
            Path.Combine(resolvedWorkdir, ".backseat", "bin", $"backseat-mem-{plan.SessionId}.cmd"));
        string inboxDir = Path.GetFullPath(Path.Combine(resolvedWorkdir, ".backseat", "inbox"));

        bool supportsMemory = ProfilePolicies.SupportsMemory(profile.Key);
        _shimPath = shimPath;
        _inboxDir = inboxDir;
        McpConfigPath = supportsMemory ? _inner.McpConfigPath : null;
        McpEndpointUrl = supportsMemory ? _inner.McpEndpointUrl : null;
        McpBearerToken = supportsMemory ? _inner.McpBearerToken : null;
        McpSessionId = supportsMemory ? _inner.McpSessionId : null;

        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> entry in plan.ExtraEnv)
        {
            environment[entry.Key] = entry.Value;
        }

        if (!supportsMemory)
        {
            Environment = environment;
            return plan;
        }

        environment["BACKSEAT_MEM_URL"] = _rpcUrl();
        environment["BACKSEAT_MEM_TOKEN"] = _memToken;
        environment["BACKSEAT_SESSION_ID"] = plan.SessionId;
        environment["BACKSEAT_PROFILE"] = profile.Key;
        environment["BACKSEAT_INBOX"] = inboxDir;
        environment["BACKSEAT_MEM_SHIM"] = shimPath;
        environment["BACKSEAT_MEM_SHELL_HINT"] =
            $"cmd.exe /c \"{shimPath}\" apply \"<inbox-op.json>\"";
        Environment = environment;
        return plan;
    }

    public IReadOnlyList<string> SystemPromptParts(GameProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        IReadOnlyList<string> innerParts = _inner.SystemPromptParts(profile);
        if (ProfilePolicies.IsStateless(profile.Key) || innerParts.Count == 0)
        {
            return innerParts;
        }

        var parts = new List<string>(innerParts.Count + 1);
        parts.AddRange(innerParts);

        string shimPath = _shimPath.Length > 0
            ? _shimPath
            : "<shim>";
        string opPath = _inboxDir.Length > 0
            ? Path.Combine(_inboxDir, "op.json")
            : "<inbox>\\op.json";
        parts.Add(
            $"Memory tool shim invocation on Windows: cmd.exe /c \"{shimPath}\" apply \"{opPath}\" "
            + "(read_only memory tools; never edit user config).");
        return parts;
    }

    public void OnSessionClosed(string sessionId)
    {
        try
        {
            _inner.OnSessionClosed(sessionId);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "on_session_closed failed for {SessionId}", sessionId);
        }
    }
}
