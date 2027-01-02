using System.Text.Encodings.Web;
using System.Text.Json;
using Backseat.Core.Contracts;

namespace Backseat.Core.Llm;

/// <summary>
/// Builds the verified Claude Code stream-json command line. Never passes
/// <c>--bare</c> or any API-key fallback flag: subscription auth only.
/// </summary>
public static class ClaudeCliCommand
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static List<string> Build(
        LlmConfig cfg,
        string systemPrompt,
        string? mcpConfigPath = null,
        bool strictMcpConfig = false,
        bool systemPromptIsFile = false)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        var command = new List<string>
        {
            "claude",
            "-p",
            "--input-format",
            "stream-json",
            "--output-format",
            "stream-json",
            "--verbose",
            "--include-partial-messages",
            "--no-session-persistence",
            "--safe-mode",
        };

        if (strictMcpConfig)
        {
            command.Add("--strict-mcp-config");
        }

        string trimmedMcpConfig = (mcpConfigPath ?? string.Empty).Trim();
        if (trimmedMcpConfig.Length > 0)
        {
            command.Add("--mcp-config");
            command.Add(trimmedMcpConfig);
        }

        command.Add("--permission-mode");
        command.Add("bypassPermissions");
        command.Add("--tools");
        command.Add("Read,Bash,WebSearch");
        command.Add("--disallowedTools");
        command.Add("Write,Edit,NotebookEdit");
        // Claude Code 2.1.358 supports --system-prompt-file, which keeps the
        // unbounded profile/memory system prompt off the Windows command line.
        command.Add(systemPromptIsFile ? "--system-prompt-file" : "--system-prompt");
        command.Add(systemPrompt ?? string.Empty);

        string model = (cfg.Model ?? string.Empty).Trim();
        if (model.Length > 0)
        {
            command.Add("--model");
            command.Add(model);
        }

        string? effort = MapEffort(cfg.Effort);
        if (effort is not null)
        {
            command.Add("--effort");
            command.Add(effort);
        }

        return command;
    }

    /// <summary>
    /// Claude Code has no <c>none</c> effort level. Empty and <c>none</c> omit
    /// <c>--effort</c>; known values pass through lowercased.
    /// </summary>
    public static string? MapEffort(string? effort)
    {
        string normalized = (effort ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "" or "none" => null,
            "low" or "medium" or "high" or "xhigh" or "max" => normalized,
            _ => null,
        };
    }

    public static string BuildUserPayload(string content)
    {
        var payload = new Dictionary<string, object?>
        {
            ["type"] = "user",
            ["message"] = new Dictionary<string, object?>
            {
                ["role"] = "user",
                ["content"] = new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["type"] = "text",
                        ["text"] = content ?? string.Empty,
                    },
                },
            },
        };
        return JsonSerializer.Serialize(payload, JsonOptions) + "\n";
    }
}
