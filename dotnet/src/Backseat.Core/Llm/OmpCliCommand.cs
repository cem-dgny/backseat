using Backseat.Core.Contracts;

namespace Backseat.Core.Llm;

/// <summary>
/// Builds the verified omp (Oh My Pi) print-mode JSON command line. Session
/// files live under the caller-provided <c>sessionDir</c> (never under
/// <c>~/.omp</c>) and extension/skill/rule discovery is disabled.
/// </summary>
public static class OmpCliCommand
{
    public static List<string> Build(
        LlmConfig cfg,
        string prompt,
        IReadOnlyList<string> imagePaths,
        string sessionId,
        string sessionDir,
        bool resume,
        string systemPrompt,
        bool mcpEnabled = false)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        ArgumentNullException.ThrowIfNull(imagePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionDir);

        var command = new List<string>
        {
            "omp",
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
        command.Add("--no-rules");
        command.Add("--no-context-files");
        command.Add("--no-lsp");
        if (mcpEnabled)
        {
            command.Add("--only-mcp=backseat");
        }
        else
        {
            command.Add("--no-tools");
        }

        command.Add("--tools");
        command.Add("read,bash,grep,glob,web_search");
        command.Add("--auto-approve");
        command.Add("--session-dir");
        command.Add(sessionDir);
        if (resume)
        {
            command.Add("-r");
            command.Add(sessionId);
        }
        else
        {
            command.Add("--session-id");
            command.Add(sessionId);
        }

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
