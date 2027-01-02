using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Rpc;

namespace Backseat.Core.Llm;

/// <summary>
/// Builds Codex CLI non-interactive exec commands. Subscription auth only;
/// never redirects <c>CODEX_HOME</c> and never edits user config.
/// Prompts (system instructions, handoff, memory, clipboard, and the user
/// question) are delivered on stdin by omitting the prompt argument (or using
/// the <c>-</c> marker) because Windows caps the entire CreateProcess command
/// line at 32,767 characters.
/// </summary>
public static class CodexCliCommand
{
    internal static readonly string[] ReadOnlyBackseatMcpTools =
    [
        MemoryMcpHandler.ListTool,
        MemoryMcpHandler.ReadTool,
        MemoryMcpHandler.SearchTool,
        MemoryMcpHandler.HistoryTool,
        MemoryMcpHandler.CharacterShowTool,
    ];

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
        _ = prompt;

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
        command.Add("--web-search");
        command.Add("live");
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

            command.Add("-c");
            command.Add("mcp_servers.backseat.default_tools_approval_mode=\"prompt\"");
            foreach (string tool in ReadOnlyBackseatMcpTools)
            {
                command.Add("-c");
                command.Add(string.Concat(
                    "mcp_servers.backseat.tools.",
                    tool,
                    ".approval_mode=\"approve\""));
            }
        }

        foreach (string path in imagePaths)
        {
            command.Add("-i");
            command.Add(path);
        }

        // Verified against codex-cli 0.180.0 `codex exec --help` and
        // `codex exec resume --help`: an omitted prompt (or `-`) reads the
        // full instructions from stdin instead of argv.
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
