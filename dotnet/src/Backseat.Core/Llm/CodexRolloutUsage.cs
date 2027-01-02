using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;

namespace Backseat.Core.Llm;

/// <summary>
/// Reads per-turn context occupancy from the active Codex thread rollout.
/// Codex writes token_count events with last_token_usage and model_context_window
/// under $CODEX_HOME/sessions/YYYY/MM/DD/rollout-...-&lt;threadId&gt;.jsonl. The
/// turn.completed stream event reports thread-cumulative usage instead.
/// </summary>
internal static class CodexRolloutUsage
{
    public static string ResolveCodexHome(string? codexHomeOverride = null)
    {
        string explicitHome = (codexHomeOverride ?? string.Empty).Trim();
        if (explicitHome.Length > 0)
        {
            return explicitHome;
        }

        string environmentHome = (Environment.GetEnvironmentVariable("CODEX_HOME") ?? string.Empty).Trim();
        if (environmentHome.Length > 0)
        {
            return environmentHome;
        }

        string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(userHome))
        {
            userHome = Environment.GetEnvironmentVariable("HOME") ?? Directory.GetCurrentDirectory();
        }

        return Path.Combine(userHome, ".codex");
    }

    public static CodexRolloutUsageSample? TryReadLatest(
        string? codexHome,
        string? threadId,
        string? fallbackModel)
    {
        string id = (threadId ?? string.Empty).Trim();
        if (id.Length == 0
            || id.IndexOfAny(['/', '\\']) >= 0
            || id.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            string? path = FindRollout(codexHome, id);
            return path is null ? null : ReadLatestTokenCount(path, fallbackModel);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            return null;
        }
    }

    private static string? FindRollout(string? codexHome, string threadId)
    {
        string sessionsDirectory = Path.Combine(ResolveCodexHome(codexHome), "sessions");
        if (!Directory.Exists(sessionsDirectory))
        {
            return null;
        }

        string suffix = string.Concat("-", threadId, ".jsonl");
        string exact = string.Concat(threadId, ".jsonl");
        string? newestPath = null;
        DateTime newestWrite = DateTime.MinValue;
        foreach (string candidate in Directory.EnumerateFiles(
            sessionsDirectory,
            "*.jsonl",
            SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(candidate);
            if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, exact, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            DateTime write = File.GetLastWriteTimeUtc(candidate);
            if (newestPath is null || write > newestWrite)
            {
                newestPath = candidate;
                newestWrite = write;
            }
        }

        return newestPath;
    }

    private static CodexRolloutUsageSample? ReadLatestTokenCount(string path, string? fallbackModel)
    {
        CodexRolloutUsageSample? latest = null;
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        while (reader.ReadLine() is { } line)
        {
            if (line.IndexOf("token_count", StringComparison.Ordinal) < 0)
            {
                continue;
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                continue;
            }

            using (document)
            {
                if (!TryGetTokenCountInfo(document.RootElement, out JsonElement info))
                {
                    continue;
                }

                ContextUsageInfo? context = CliContextUsage.FromCodexTokenCountInfo(
                    info,
                    fallbackModel ?? string.Empty,
                    out IReadOnlyDictionary<string, long>? usage);
                if (context is not null)
                {
                    latest = new CodexRolloutUsageSample(context, usage);
                }
            }
        }

        return latest;
    }

    private static bool TryGetTokenCountInfo(JsonElement root, out JsonElement info)
    {
        info = default;
        if (root.ValueKind != JsonValueKind.Object
            || !HasString(root, "type", "event_msg")
            || !root.TryGetProperty("payload", out JsonElement payload)
            || payload.ValueKind != JsonValueKind.Object
            || !HasString(payload, "type", "token_count")
            || !payload.TryGetProperty("info", out info)
            || info.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        return true;
    }

    private static bool HasString(JsonElement element, string property, string expected)
        => element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
            && string.Equals(value.GetString(), expected, StringComparison.Ordinal);

    private static bool IsRecoverable(Exception ex) =>
        ex is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException
            or JsonException
            or InvalidDataException
            or NotSupportedException
            or ArgumentException
            or InvalidOperationException;
}

internal sealed record CodexRolloutUsageSample(
    ContextUsageInfo Context,
    IReadOnlyDictionary<string, long>? Usage);
