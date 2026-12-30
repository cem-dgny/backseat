using Backseat.Core.Contracts;

namespace Backseat.Core.Llm;

/// <summary>
/// Builds the verified pi print-mode JSON command line. Session files live
/// under the caller-provided <c>sessionDir</c> (never under <c>~/.pi</c>) and
/// extension, skill, prompt-template, theme, and context-file discovery is
/// disabled. Project MCP is isolated to Backseat's server through
/// <c>-e builtin:mcp --approve</c> and an explicit tool allowlist.
/// </summary>
public static class PiCliCommand
{
    public const string ShellTools = "read,bash,powershell,grep,find,ls";
    public const string McpToolAllowlist = ShellTools + ",mcp__backseat__*";

    public static List<string> Build(
        LlmConfig cfg,
        string prompt,
        IReadOnlyList<string> imagePaths,
        string sessionId,
        string sessionDir,
        string systemPrompt,
        bool mcpEnabled = false,
        bool toolsEnabled = true)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        ArgumentNullException.ThrowIfNull(imagePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionDir);

        var command = new List<string>
        {
            "pi",
            "-p",
            "--mode",
            "json",
        };

        string model = (cfg.Model ?? string.Empty).Trim();
        if (model.Length > 0)
        {
            command.Add("--model");
            command.Add(model);
        }

        string? thinking = MapThinking(cfg.Effort);
        if (thinking is not null)
        {
            command.Add("--thinking");
            command.Add(thinking);
        }

        command.Add("--system-prompt");
        command.Add(systemPrompt ?? string.Empty);
        command.Add("--no-extensions");
        command.Add("--no-skills");
        command.Add("--no-prompt-templates");
        command.Add("--no-themes");
        command.Add("--no-context-files");
        if (mcpEnabled)
        {
            command.Add("-e");
            command.Add("builtin:mcp");
            command.Add("--approve");
        }
        else
        {
            command.Add("--no-mcp");
        }

        if (!toolsEnabled)
        {
            command.Add("--no-tools");
        }
        else
        {
            command.Add("--tools");
            command.Add(mcpEnabled ? McpToolAllowlist : ShellTools);
        }

        command.Add("--session-dir");
        command.Add(sessionDir);
        command.Add("--session-id");
        command.Add(sessionId);
        command.Add("--");

        foreach (string imagePath in imagePaths)
        {
            command.Add("@" + imagePath);
        }

        string finalPrompt = prompt ?? string.Empty;
        if (finalPrompt.StartsWith("-", StringComparison.Ordinal))
        {
            finalPrompt = "\n" + finalPrompt;
        }

        command.Add(finalPrompt);
        return command;
    }

    public static string? MapThinking(string? effort)
    {
        string normalized = (effort ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "" => null,
            "none" => "off",
            "low" or "medium" or "high" or "xhigh" or "max" => normalized,
            _ => null,
        };
    }

    public static string NewSessionId() => Guid.NewGuid().ToString("D").ToLowerInvariant();
}
