using Backseat.Core.Contracts;

namespace Backseat.Core.Llm;

public enum AgyShell
{
    PowerShell,
    Cmd,
}

public sealed record AgySpawnPlan(
    string SessionId,
    IReadOnlyList<string> ExtraArgs,
    IReadOnlyDictionary<string, string> ExtraEnv);

/// <summary>
/// Per-spawn staging surface implemented by BackseatAgySetup and faked in tests.
/// </summary>
public interface IAgySessionSetup
{
    AgySpawnPlan PrepareSpawn(string workdir, GameProfile profile);

    IReadOnlyList<string> SystemPromptParts(GameProfile profile);

    void OnSessionClosed(string sessionId);
}

public static class AgyProtocol
{
    public const string CompactPrewarmPrompt =
        "[BACKSEAT SESSION SEED]\n"
        + "Do not call any tools. Do not address the player. Reply with exactly: OK\n"
        + "[/BACKSEAT SESSION SEED]";

    public const string CompactionRequestStartMarker = "<!-- backseat:compaction-request:start -->";

    public const string CompactionRequestEndMarker = "<!-- backseat:compaction-request:end -->";

    public const int DefaultStreamLimit = 8 * 1024 * 1024;
}
