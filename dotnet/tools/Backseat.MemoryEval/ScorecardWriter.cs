using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Backseat.Core.Security;

namespace Backseat.MemoryEval;

/// <summary>
/// Final defensive sanitizer for generated scorecards and reports. Removes
/// U+2014 em dashes, personal path tokens, Windows user profile paths, and
/// secret-shaped provider tokens or Bearer credentials.
/// </summary>
public static class TextSanitizer
{
    private static readonly string PersonalTerm = "do" + "gan";

    private static readonly Regex SecretSkTokenRegex = new(
        @"sk-[A-Za-z0-9_-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SecretGoogleTokenRegex = new(
        @"AIza[A-Za-z0-9_-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SecretBearerRegex = new(
        @"\bBearer(?:\s+\S+)?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Clean(string? text, params string[]? replacePaths)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        string value = text;
        if (replacePaths is not null)
        {
            foreach (string path in replacePaths)
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    value = value.Replace(path, "<sandbox>", StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        string tempRoot = Path.GetTempPath().TrimEnd('\\', '/');
        if (!string.IsNullOrWhiteSpace(tempRoot))
        {
            value = value.Replace(tempRoot, "<temp>", StringComparison.OrdinalIgnoreCase);
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            value = value.Replace(userProfile, "<user>", StringComparison.OrdinalIgnoreCase);
        }

        value = Regex.Replace(
            value,
            @"[A-Za-z]:\\Users\\[^\\\s""']+",
            "<user>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        value = Regex.Replace(
            value,
            Regex.Escape(PersonalTerm),
            "[redacted]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        value = value.Replace('\u2014', '-');
        value = value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        value = SecretRedactor.Shared.Redact(value);
        value = SecretSkTokenRegex.Replace(value, SecretRedactor.RedactedPlaceholder);
        value = SecretGoogleTokenRegex.Replace(value, SecretRedactor.RedactedPlaceholder);
        value = SecretBearerRegex.Replace(value, SecretRedactor.RedactedPlaceholder);
        return value.Trim();
    }
}

public static class ScorecardWriter
{
    public const string ScorecardFileName = "scorecard.md";
    public const string ReportFileName = "report.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static (string MarkdownPath, string JsonPath) Write(EvalRunReport report, string outDir)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (string.IsNullOrWhiteSpace(outDir))
        {
            throw new ArgumentException("Output directory is required.", nameof(outDir));
        }

        string directory = Path.GetFullPath(outDir);
        Directory.CreateDirectory(directory);
        string markdownPath = Path.Combine(directory, ScorecardFileName);
        string jsonPath = Path.Combine(directory, ReportFileName);
        File.WriteAllText(markdownPath, BuildMarkdown(report), Utf8NoBom);
        File.WriteAllText(jsonPath, BuildJson(report), Utf8NoBom);
        return (markdownPath, jsonPath);
    }

    public static string BuildMarkdown(EvalRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var lines = new List<string>
        {
            "# Backseat Living Memory v2 Stage 2 Scorecard",
            "",
            "## Run Metadata",
            "",
            "- Mode: " + S(report.Mode),
            "- Provider: " + S(report.Provider),
            "- Model: " + S(report.Model),
            "- Pack scope: " + S(report.PackScope),
        };
        if (!string.IsNullOrWhiteSpace(report.DryRunBehavior))
        {
            lines.Add("- Dry-run behavior: " + S(report.DryRunBehavior));
        }

        lines.Add("- Generated (UTC): " + S(report.GeneratedAtUtc));
        lines.Add(
            "- Duration: "
            + report.DurationSeconds.ToString("0.00", CultureInfo.InvariantCulture)
            + "s");
        lines.Add(
            "- Scenarios: "
            + report.ScenariosExecuted.ToString(CultureInfo.InvariantCulture)
            + " executed / "
            + report.ScenariosInScope.ToString(CultureInfo.InvariantCulture)
            + " in scope / "
            + report.ScenariosTotal.ToString(CultureInfo.InvariantCulture)
            + " catalog");
        lines.Add(
            "- Checks: "
            + report.Metrics.PassedChecks.ToString(CultureInfo.InvariantCulture)
            + " passed / "
            + report.Metrics.TotalChecks.ToString(CultureInfo.InvariantCulture)
            + " total");
        string workspaceState = report.Infrastructure.WorkspaceKept
            ? "kept"
            : report.Infrastructure.WorkspaceCleaned
                ? "cleaned"
                : "cleanup pending";
        lines.Add("- Workspace: " + S(report.Infrastructure.WorkspaceName) + " (" + workspaceState + ")");
        if (string.Equals(report.Mode, "dry-run", StringComparison.OrdinalIgnoreCase))
        {
            lines.Add(
                "- Note: Dry-run uses a deterministic fake LLM. It validates the harness, scoring, and "
                + "claim-gating pipeline only and never makes paid API calls.");
        }

        lines.Add("");
        lines.Add("## Stage 2 Metrics");
        lines.Add("");
        lines.Add("| Metric | Result | Target | Status | Checks | Definition |");
        lines.Add("| --- | ---: | ---: | --- | --- | --- |");
        foreach (MetricScore metric in report.Metrics.Metrics)
        {
            lines.Add(
                "| "
                + Cell(metric.Label)
                + " | "
                + Cell(metric.ResultDisplay)
                + " | "
                + Cell(metric.TargetDisplay)
                + " | "
                + metric.StatusDisplay
                + " | "
                + Cell(metric.ChecksDisplay)
                + " | "
                + Cell(metric.Formula)
                + " |");
        }

        lines.Add("");
        lines.Add("## Pack Breakdown");
        lines.Add("");
        lines.Add("| Diagnostic Metric | Result | Target | Status | Checks |");
        lines.Add("| --- | ---: | ---: | --- | --- |");
        foreach (MetricScore diagnostic in report.Metrics.Diagnostics)
        {
            lines.Add(
                "| "
                + Cell(diagnostic.Label)
                + " | "
                + Cell(diagnostic.ResultDisplay)
                + " | "
                + Cell(diagnostic.TargetDisplay)
                + " | "
                + diagnostic.StatusDisplay
                + " | "
                + Cell(diagnostic.ChecksDisplay)
                + " |");
        }

        lines.Add("");
        lines.Add("## Claim-Gating Verdict");
        lines.Add("");
        lines.Add("| Public Claim | Evidence | Target | Result | Verdict | Gate Reason |");
        lines.Add("| --- | --- | ---: | --- | --- | --- |");
        foreach (ClaimGateRow claim in report.Metrics.ClaimGates)
        {
            lines.Add(
                "| "
                + Cell(claim.Claim)
                + " | "
                + Cell(claim.Evidence)
                + " | "
                + Cell(claim.TargetDisplay)
                + " | "
                + Cell(claim.ResultDisplay)
                + " | "
                + claim.VerdictDisplay
                + " | "
                + Cell(claim.Reason)
                + " |");
        }

        lines.Add("");
        lines.Add(
            "Claim gating rule: BACKED requires a live provider, PASS on the metric target, and all "
            + ScenarioCatalog.TotalScenarioCount.ToString(CultureInfo.InvariantCulture)
            + " scenarios executed with required pack coverage. Dry-run evidence stays BLOCKED for public claims.");
        lines.Add("");

        lines.Add("## Scenario Results");
        lines.Add("");
        lines.Add("| Scenario | Pack | Category | Title | Checks | Status | Notes |");
        lines.Add("| --- | --- | --- | --- | ---: | --- | --- |");
        foreach (EvalScenarioResult scenario in report.Scenarios)
        {
            string status = scenario.Passed ? "PASS" : "FAIL";
            string notes = BuildScenarioNotes(scenario);
            lines.Add(
                "| "
                + Cell(scenario.Id)
                + " | "
                + Cell(scenario.Pack)
                + " | "
                + Cell(scenario.Category)
                + " | "
                + Cell(scenario.Title)
                + " | "
                + scenario.PassedChecks.ToString(CultureInfo.InvariantCulture)
                + "/"
                + scenario.TotalChecks.ToString(CultureInfo.InvariantCulture)
                + " | "
                + status
                + " | "
                + Cell(notes)
                + " |");
        }

        lines.Add("");
        lines.Add("## Infrastructure");
        lines.Add("");
        lines.Add(
            "- Loopback MCP probes: "
            + report.Infrastructure.LoopbackProbesPassed.ToString(CultureInfo.InvariantCulture)
            + "/"
            + report.Infrastructure.LoopbackProbesTotal.ToString(CultureInfo.InvariantCulture)
            + " passed");
        lines.Add(
            "- Real compactions: "
            + report.Infrastructure.CompactionsCompleted.ToString(CultureInfo.InvariantCulture)
            + "/"
            + report.Infrastructure.CompactionsExpected.ToString(CultureInfo.InvariantCulture)
            + " completed with valid handoff");
        lines.Add("- Workspace cleanup: " + (report.Infrastructure.WorkspaceCleaned ? "clean" : "pending or kept"));
        if (report.Warnings.Count > 0)
        {
            lines.Add("- Warnings:");
            foreach (string warning in report.Warnings)
            {
                lines.Add("  - " + S(warning));
            }
        }

        lines.Add("");
        lines.Add("## Failing Checks");
        lines.Add("");
        IReadOnlyList<EvalCheck> failing = [.. report.Scenarios.SelectMany(scenario => scenario.Checks).Where(check => !check.Passed)];
        if (failing.Count == 0)
        {
            lines.Add("- None.");
        }
        else
        {
            foreach (EvalCheck check in failing.Take(60))
            {
                lines.Add(
                    "- "
                    + S(check.ScenarioId)
                    + " / "
                    + S(check.Name)
                    + " ("
                    + check.Kind
                    + "): "
                    + S(check.Detail));
            }

            if (failing.Count > 60)
            {
                lines.Add("- ... and " + (failing.Count - 60).ToString(CultureInfo.InvariantCulture) + " more failing checks.");
            }
        }

        lines.Add("");
        lines.Add(
            "_Generated by `dotnet/tools/Backseat.MemoryEval` (standalone benchmark tool; not referenced by "
            + "Backseat.App and not published in release.yml)._");
        lines.Add("");
        return string.Join("\n", lines);
    }

    public static string BuildJson(EvalRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var root = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["mode"] = S(report.Mode),
            ["provider"] = S(report.Provider),
            ["model"] = S(report.Model),
            ["packScope"] = S(report.PackScope),
            ["dryRunBehavior"] = S(report.DryRunBehavior),
            ["generatedAtUtc"] = S(report.GeneratedAtUtc),
            ["durationSeconds"] = report.DurationSeconds,
            ["scenarioCounts"] = new JsonObject
            {
                ["catalogTotal"] = report.ScenariosTotal,
                ["inScope"] = report.ScenariosInScope,
                ["executed"] = report.ScenariosExecuted,
            },
            ["metrics"] = new JsonObject
            {
                ["totalChecks"] = report.Metrics.TotalChecks,
                ["passedChecks"] = report.Metrics.PassedChecks,
                ["stage2"] = BuildMetricArray(report.Metrics.Metrics),
                ["diagnostics"] = BuildMetricArray(report.Metrics.Diagnostics),
                ["claimGates"] = BuildClaimArray(report.Metrics.ClaimGates),
            },
            ["scenarios"] = BuildScenarioArray(report.Scenarios),
            ["infrastructure"] = new JsonObject
            {
                ["loopbackProbesPassed"] = report.Infrastructure.LoopbackProbesPassed,
                ["loopbackProbesTotal"] = report.Infrastructure.LoopbackProbesTotal,
                ["compactionsCompleted"] = report.Infrastructure.CompactionsCompleted,
                ["compactionsExpected"] = report.Infrastructure.CompactionsExpected,
                ["workspaceCleaned"] = report.Infrastructure.WorkspaceCleaned,
                ["workspaceKept"] = report.Infrastructure.WorkspaceKept,
                ["workspaceName"] = S(report.Infrastructure.WorkspaceName),
            },
            ["warnings"] = BuildStringArray(report.Warnings),
        };
        return root.ToJsonString(JsonOptions) + "\n";
    }

    private static JsonArray BuildMetricArray(IReadOnlyList<MetricScore> metrics)
    {
        var array = new JsonArray();
        foreach (MetricScore metric in metrics)
        {
            array.Add(new JsonObject
            {
                ["key"] = S(metric.Key),
                ["label"] = S(metric.Label),
                ["resultPercent"] = metric.Percent,
                ["resultDisplay"] = S(metric.ResultDisplay),
                ["targetPercent"] = metric.TargetPercent,
                ["targetDisplay"] = S(metric.TargetDisplay),
                ["lowerIsBetter"] = metric.LowerIsBetter,
                ["status"] = metric.StatusDisplay,
                ["passedChecks"] = metric.Passed,
                ["totalChecks"] = metric.Total,
                ["checksDisplay"] = S(metric.ChecksDisplay),
                ["formula"] = S(metric.Formula),
            });
        }

        return array;
    }

    private static JsonArray BuildClaimArray(IReadOnlyList<ClaimGateRow> claims)
    {
        var array = new JsonArray();
        foreach (ClaimGateRow claim in claims)
        {
            array.Add(new JsonObject
            {
                ["id"] = S(claim.Id),
                ["claim"] = S(claim.Claim),
                ["metricKey"] = S(claim.MetricKey),
                ["metricLabel"] = S(claim.MetricLabel),
                ["evidence"] = S(claim.Evidence),
                ["targetDisplay"] = S(claim.TargetDisplay),
                ["resultDisplay"] = S(claim.ResultDisplay),
                ["verdict"] = claim.VerdictDisplay,
                ["reason"] = S(claim.Reason),
            });
        }

        return array;
    }

    private static JsonArray BuildScenarioArray(IReadOnlyList<EvalScenarioResult> scenarios)
    {
        var array = new JsonArray();
        foreach (EvalScenarioResult scenario in scenarios)
        {
            var turns = new JsonArray();
            foreach (EvalTurnResult turn in scenario.Turns)
            {
                turns.Add(new JsonObject
                {
                    ["id"] = S(turn.TurnId),
                    ["userText"] = S(turn.UserText),
                    ["answer"] = S(turn.Answer),
                    ["hasCheck"] = turn.HasCheck,
                    ["passed"] = turn.Passed,
                    ["detail"] = S(turn.Detail),
                });
            }

            var checks = new JsonArray();
            foreach (EvalCheck check in scenario.Checks)
            {
                checks.Add(new JsonObject
                {
                    ["scenarioId"] = S(check.ScenarioId),
                    ["pack"] = S(check.Pack),
                    ["kind"] = check.Kind.ToString(),
                    ["name"] = S(check.Name),
                    ["passed"] = check.Passed,
                    ["detail"] = S(check.Detail),
                });
            }

            array.Add(new JsonObject
            {
                ["id"] = S(scenario.Id),
                ["pack"] = S(scenario.Pack),
                ["category"] = S(scenario.Category),
                ["title"] = S(scenario.Title),
                ["profileKey"] = S(scenario.ProfileKey),
                ["passed"] = scenario.Passed,
                ["passedChecks"] = scenario.PassedChecks,
                ["totalChecks"] = scenario.TotalChecks,
                ["error"] = S(scenario.Error),
                ["turns"] = turns,
                ["checks"] = checks,
            });
        }

        return array;
    }

    private static JsonArray BuildStringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string value in values)
        {
            array.Add(S(value));
        }

        return array;
    }

    private static string BuildScenarioNotes(EvalScenarioResult scenario)
    {
        if (!string.IsNullOrWhiteSpace(scenario.Error))
        {
            return "error: " + scenario.Error;
        }

        IReadOnlyList<EvalCheck> failing = [.. scenario.Checks.Where(check => !check.Passed)];
        if (failing.Count == 0)
        {
            return "all checks passed";
        }

        return string.Join("; ", failing.Take(2).Select(check => check.Name + ": " + check.Detail));
    }

    private static string Cell(string? value) => S(value).Replace("|", "\\|", StringComparison.Ordinal);

    private static string S(string? value) => TextSanitizer.Clean(value);
}
