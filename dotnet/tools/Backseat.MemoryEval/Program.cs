using System.Globalization;
using Backseat.MemoryEval;

namespace Backseat.MemoryEval;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (!TryParse(args, out EvalRunOptions? options, out bool help, out string? parseError))
        {
            Console.Error.WriteLine("Error: " + TextSanitizer.Clean(parseError));
            Console.Error.WriteLine();
            PrintUsage();
            return 2;
        }

        if (help)
        {
            PrintUsage();
            return 0;
        }

        EvalRunOptions effective = options!;
        string outDir = string.IsNullOrWhiteSpace(effective.OutDir)
            ? Path.Combine(
                Path.GetTempPath(),
                "backseat-memory-eval-report-"
                    + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture))
            : effective.OutDir;
        effective = new EvalRunOptions
        {
            Provider = effective.Provider,
            Model = effective.Model,
            BaseUrl = effective.BaseUrl,
            ApiKeyEnv = effective.ApiKeyEnv,
            Pack = effective.Pack,
            OutDir = outDir,
            MemCliPath = effective.MemCliPath,
            KeepArtifacts = effective.KeepArtifacts,
            DryRunBehavior = effective.DryRunBehavior,
            TurnTimeoutSeconds = effective.TurnTimeoutSeconds,
        };

        try
        {
            var runner = new EvalRunner();
            EvalRunReport report = await runner.RunAsync(effective, CancellationToken.None);
            string markdownPath = Path.Combine(outDir, ScorecardWriter.ScorecardFileName);
            string jsonPath = Path.Combine(outDir, ScorecardWriter.ReportFileName);
            PrintSummary(report, markdownPath, jsonPath);
            return EvalScorer.EvaluateExitCode(report.Metrics);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Backseat.MemoryEval failed: " + TextSanitizer.Clean(ex.Message));
            return 1;
        }
    }

    private static void PrintSummary(EvalRunReport report, string markdownPath, string jsonPath)
    {
        Console.WriteLine(
            "Backseat Living Memory v2 Stage 2 (provider="
            + report.Provider
            + ", model="
            + report.Model
            + ", pack="
            + report.PackScope
            + ")");
        Console.WriteLine(
            "Scenarios executed: "
            + report.ScenariosExecuted.ToString(CultureInfo.InvariantCulture)
            + "/"
            + report.ScenariosInScope.ToString(CultureInfo.InvariantCulture));
        Console.WriteLine(
            "Checks passed: "
            + report.Metrics.PassedChecks.ToString(CultureInfo.InvariantCulture)
            + "/"
            + report.Metrics.TotalChecks.ToString(CultureInfo.InvariantCulture));
        Console.WriteLine();
        Console.WriteLine("Stage 2 Metrics:");
        foreach (MetricScore metric in report.Metrics.Metrics)
        {
            Console.WriteLine(
                "  "
                + metric.StatusDisplay.PadRight(7)
                + " "
                + metric.ResultDisplay.PadLeft(6)
                + "  target "
                + metric.TargetDisplay.PadRight(7)
                + "  "
                + metric.Label
                + " ("
                + metric.ChecksDisplay
                + ")");
        }

        Console.WriteLine();
        Console.WriteLine("Claim-Gating Verdict:");
        int backed = report.Metrics.ClaimGates.Count(claim => claim.Verdict == ClaimVerdict.Backed);
        int blocked = report.Metrics.ClaimGates.Count - backed;
        Console.WriteLine(
            "  "
            + backed.ToString(CultureInfo.InvariantCulture)
            + " backed, "
            + blocked.ToString(CultureInfo.InvariantCulture)
            + " blocked");
        foreach (ClaimGateRow claim in report.Metrics.ClaimGates)
        {
            Console.WriteLine("  " + claim.VerdictDisplay.PadRight(7) + " " + claim.Id + ": " + claim.Reason);
        }

        Console.WriteLine();
        Console.WriteLine("Scorecard: " + markdownPath);
        Console.WriteLine("JSON report: " + jsonPath);
        if (report.Warnings.Count > 0)
        {
            Console.WriteLine("Warnings: " + report.Warnings.Count.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static bool TryParse(
        string[] args,
        out EvalRunOptions? options,
        out bool help,
        out string? error)
    {
        options = null;
        help = false;
        error = null;
        string provider = "dry-run";
        string model = "";
        string baseUrl = "";
        string apiKeyEnv = "";
        string pack = "all";
        string outDir = "";
        string memCli = "";
        bool keepArtifacts = false;
        DryRunBehavior behavior = DryRunBehavior.WellBehaved;
        int timeoutSeconds = 90;

        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index];
            if (arg is "--help" or "-h" or "/?")
            {
                help = true;
                return true;
            }

            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                error = $"Unexpected argument '{arg}'.";
                return false;
            }

            string name;
            string value;
            int equals = arg.IndexOf('=');
            if (equals >= 0)
            {
                name = arg[..equals];
                value = arg[(equals + 1)..];
            }
            else
            {
                name = arg;
                if (name == "--keep-artifacts")
                {
                    keepArtifacts = true;
                    continue;
                }

                if (index + 1 >= args.Length)
                {
                    error = $"Option '{name}' requires a value.";
                    return false;
                }

                value = args[++index];
            }

            switch (name)
            {
                case "--provider":
                    provider = value;
                    break;
                case "--model":
                    model = value;
                    break;
                case "--base-url":
                    baseUrl = value;
                    break;
                case "--api-key-env":
                    apiKeyEnv = value;
                    break;
                case "--pack":
                    pack = value;
                    break;
                case "--out-dir":
                    outDir = value;
                    break;
                case "--mem-cli":
                    memCli = value;
                    break;
                case "--timeout-seconds":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out timeoutSeconds)
                        || timeoutSeconds <= 0)
                    {
                        error = "--timeout-seconds must be a positive integer.";
                        return false;
                    }

                    break;
                case "--dry-run-behavior":
                    if (string.Equals(value, "well-behaved", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(value, "wellbehaved", StringComparison.OrdinalIgnoreCase))
                    {
                        behavior = DryRunBehavior.WellBehaved;
                    }
                    else if (string.Equals(value, "degraded", StringComparison.OrdinalIgnoreCase))
                    {
                        behavior = DryRunBehavior.Degraded;
                    }
                    else
                    {
                        error = "--dry-run-behavior must be 'well-behaved' or 'degraded'.";
                        return false;
                    }

                    break;
                case "--keep-artifacts":
                    keepArtifacts = true;
                    break;
                default:
                    error = $"Unknown option '{name}'.";
                    return false;
            }
        }

        string normalizedProvider = provider.Trim().ToLowerInvariant();
        if (normalizedProvider is not ("dry-run" or "codex" or "claude" or "agy" or "openai-compatible"))
        {
            error = "--provider must be one of: dry-run, codex, claude, agy, openai-compatible.";
            return false;
        }

        if (!ScenarioCatalog.IsValidPackSelection(pack))
        {
            error = "--pack must be one of: A, B, C, D, E, all.";
            return false;
        }

        options = new EvalRunOptions
        {
            Provider = normalizedProvider,
            Model = model,
            BaseUrl = baseUrl,
            ApiKeyEnv = apiKeyEnv,
            Pack = pack,
            OutDir = outDir,
            MemCliPath = string.IsNullOrWhiteSpace(memCli) ? null : memCli,
            KeepArtifacts = keepArtifacts,
            DryRunBehavior = behavior,
            TurnTimeoutSeconds = timeoutSeconds,
        };
        return true;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Backseat Living Memory v2 Stage 2 live benchmark runner");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  Backseat.MemoryEval --provider <dry-run|codex|claude|agy|openai-compatible> [options]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --provider <name>              dry-run (default, $0 deterministic fake), codex, claude, agy, openai-compatible");
        Console.WriteLine("  --model <model>                Optional model override for live providers");
        Console.WriteLine("  --base-url <url>               Optional https or loopback http base URL for openai-compatible");
        Console.WriteLine("  --api-key-env <ENV_VAR>        Environment variable holding the API key (default OPENAI_API_KEY)");
        Console.WriteLine("  --pack <A|B|C|D|E|all>         Run one pack or all 25 scenarios (default all)");
        Console.WriteLine("  --out-dir <dir>                Output directory for scorecard.md and report.json");
        Console.WriteLine("  --keep-artifacts               Keep the temp sandbox workspace under the OS temp directory");
        Console.WriteLine("  --dry-run-behavior <mode>      well-behaved (default) or degraded (verifies failing detection)");
        Console.WriteLine("  --timeout-seconds <n>          Per-turn timeout for live providers (default 90)");
        Console.WriteLine("  --mem-cli <path>               Optional path to the backseat-mem executable");
        Console.WriteLine("  --help                         Show this help");
        Console.WriteLine();
        Console.WriteLine("Exit codes: 0 all executed metrics PASS, 2 metric WARN present, 1 metric FAIL or runtime error.");
    }
}
