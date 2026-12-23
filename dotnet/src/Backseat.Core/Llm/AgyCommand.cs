using System.Text.Encodings.Web;
using System.Text.Json;
using Backseat.Core.Contracts;

namespace Backseat.Core.Llm;

public static class AgyCommand
{
    public const string CompactPrewarmPrompt = AgyProtocol.CompactPrewarmPrompt;

    private static readonly string[] EffortSuffixes =
    [
        "-none",
        "-low",
        "-medium",
        "-high",
        "-xhigh",
        "-max",
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Builds the verified agy 1.5.30 stream-json command line.
    /// </summary>
    public static List<string> Build(LlmConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        var command = new List<string>
        {
            cfg.AgyBinary,
            "--input-format",
            "stream-json",
            "--output-format",
            "stream-json",
            "--disable-slash-commands",
            "--dangerously-skip-permissions",
        };
        if (!string.IsNullOrEmpty(cfg.Model))
        {
            command.Add("--model");
            command.Add(cfg.Model);
        }

        if (!string.IsNullOrEmpty(cfg.Effort) && !HasEffortSuffix(cfg.Model))
        {
            command.Add("--effort");
            command.Add(cfg.Effort);
        }

        return command;
    }

    /// <summary>
    /// Returns true when a curated model ID already ends with an agy effort
    /// suffix. Passing <c>--effort</c> alongside such a model makes agy reject
    /// the command line.
    /// </summary>
    public static bool HasEffortSuffix(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return false;
        }

        string trimmed = model.Trim();
        foreach (string suffix in EffortSuffixes)
        {
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static string BuildUserPayload(string content)
    {
        var payload = new Dictionary<string, object?>
        {
            ["event"] = "user",
            ["message"] = new Dictionary<string, object?>
            {
                ["content"] = content,
            },
        };
        return JsonSerializer.Serialize(payload, JsonOptions) + "\n";
    }

    public static string ExtractCompactionRequest(string skillText)
    {
        ArgumentNullException.ThrowIfNull(skillText);
        int start = skillText.IndexOf(
            AgyProtocol.CompactionRequestStartMarker,
            StringComparison.Ordinal);
        if (start < 0)
        {
            throw new InvalidOperationException(
                "session-compact/SKILL.md is missing the compaction request start marker");
        }

        int contentStart = start + AgyProtocol.CompactionRequestStartMarker.Length;
        int end = skillText.IndexOf(
            AgyProtocol.CompactionRequestEndMarker,
            contentStart,
            StringComparison.Ordinal);
        if (end < 0)
        {
            throw new InvalidOperationException(
                "session-compact/SKILL.md is missing the compaction request end marker");
        }

        return skillText[contentStart..end].Trim();
    }

    public static string LoadCompactionRequest()
        => ExtractCompactionRequest(EmbeddedSkills.ReadText(EmbeddedSkills.SessionCompact));
}
