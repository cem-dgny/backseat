using System.Text;
using Backseat.Core.Contracts;

namespace Backseat.Core.Llm;

/// <summary>
/// Builds Codex CLI non-interactive exec commands. Subscription auth only;
/// never redirects <c>CODEX_HOME</c> and never edits user config.
/// </summary>
public static class CodexCliCommand
{
    public static List<string> Build(
        LlmConfig cfg,
        string prompt,
        IReadOnlyList<string> imagePaths,
        string? threadId,
        bool includeSystemInstructions,
        string? mcpEndpointUrl = null,
        string? mcpBearerToken = null,
        string? mcpSessionId = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        ArgumentNullException.ThrowIfNull(imagePaths);
        _ = includeSystemInstructions;

        string finalPrompt = prompt ?? string.Empty;
        string model = (cfg.Model ?? string.Empty).Trim();
        string? effort = MapEffort(cfg.Effort);
        string? trimmedThread = string.IsNullOrWhiteSpace(threadId) ? null : threadId.Trim();

        var command = new List<string> { "codex", "exec" };
        bool resume = trimmedThread is not null;
        if (resume)
        {
            command.Add("resume");
            command.Add(trimmedThread!);
        }

        command.Add("--json");
        command.Add("--skip-git-repo-check");
        if (resume)
        {
            // Codex CLI 0.180.0 rejects --sandbox on `codex exec resume`; pass the
            // same read-only policy through the supported -c override instead.
            command.Add("-c");
            command.Add("sandbox_mode=\"read-only\"");
        }
        else
        {
            command.Add("--sandbox");
            command.Add("read-only");
        }

        command.Add("--ignore-user-config");

        if (model.Length > 0)
        {
            command.Add("-m");
            command.Add(model);
        }

        if (effort is not null)
        {
            command.Add("-c");
            command.Add($"model_reasoning_effort=\"{effort}\"");
        }

        string trimmedMcpUrl = (mcpEndpointUrl ?? string.Empty).Trim();
        if (trimmedMcpUrl.Length > 0)
        {
            command.Add("-c");
            command.Add($"mcp_servers.backseat.url={TomlString(trimmedMcpUrl)}");
            if (!string.IsNullOrWhiteSpace(mcpBearerToken))
            {
                command.Add("-c");
                command.Add("mcp_servers.backseat.bearer_token_env_var=\"BACKSEAT_MEM_TOKEN\"");
            }

            if (!string.IsNullOrWhiteSpace(mcpSessionId))
            {
                command.Add("-c");
                command.Add(
                    "mcp_servers.backseat.env_http_headers={\"X-Backseat-Session-Id\"=\"BACKSEAT_SESSION_ID\"}");
            }
        }

        foreach (string path in imagePaths)
        {
            command.Add("-i");
            command.Add(path);
        }

        command.Add("--");
        command.Add(finalPrompt.Length > 0 && finalPrompt[0] == '-' ? " " + finalPrompt : finalPrompt);
        return command;
    }

    private static string TomlString(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\':
                    sb.Append("\\\\");
                    break;
                case '"':
                    sb.Append("\\\"");
                    break;
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\r':
                    sb.Append("\\r");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                default:
                    if (c < 0x20 || c == 0x7f)
                    {
                        sb.Append($"\\u{(int)c:X4}");
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        sb.Append('"');
        return sb.ToString();
    }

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
}
