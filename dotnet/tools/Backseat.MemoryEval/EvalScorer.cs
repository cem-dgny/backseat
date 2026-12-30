using System.Globalization;
using System.Text.RegularExpressions;

namespace Backseat.MemoryEval;

public enum EvalMetricKind
{
    CrossSessionRecall,
    PostCompactionRecall,
    ContradictionAccuracy,
    PinRuleAdherence,
    Hallucination,
    NoisePollution,
    CrossGameLeakageAndPoisoning,
    DurableCaptureRecall,
}

public enum MetricStatus
{
    Pass,
    Warn,
    Fail,
    NotRun,
}

public enum ClaimVerdict
{
    Backed,
    Blocked,
}

public sealed record EvalCheck
{
    public required string ScenarioId { get; init; }

    public required string Pack { get; init; }

    public required EvalMetricKind Kind { get; init; }

    public required string Name { get; init; }

    public required bool Passed { get; init; }

    public string Detail { get; init; } = "";
}

public sealed record MetricScore
{
    public required string Key { get; init; }

    public required string Label { get; init; }

    public required double TargetPercent { get; init; }

    public required bool LowerIsBetter { get; init; }

    public required double WarnThreshold { get; init; }

    public required MetricStatus Status { get; init; }

    public required double Percent { get; init; }

    public required int Passed { get; init; }

    public required int Total { get; init; }

    public required string TargetDisplay { get; init; }

    public required string ResultDisplay { get; init; }

    public required string ChecksDisplay { get; init; }

    public required string Formula { get; init; }

    public string StatusDisplay => Status switch
    {
        MetricStatus.Pass => "PASS",
        MetricStatus.Warn => "WARN",
        MetricStatus.Fail => "FAIL",
        _ => "NOT RUN",
    };
}

public sealed record ClaimGateRow
{
    public required string Id { get; init; }

    public required string Claim { get; init; }

    public required string MetricKey { get; init; }

    public required string MetricLabel { get; init; }

    public required string Evidence { get; init; }

    public required string TargetDisplay { get; init; }

    public required string ResultDisplay { get; init; }

    public required ClaimVerdict Verdict { get; init; }

    public required string Reason { get; init; }

    public string VerdictDisplay => Verdict == ClaimVerdict.Backed ? "BACKED" : "BLOCKED";
}

public sealed record EvalMetricsReport
{
    public required IReadOnlyList<MetricScore> Metrics { get; init; }

    public required IReadOnlyList<MetricScore> Diagnostics { get; init; }

    public required IReadOnlyList<ClaimGateRow> ClaimGates { get; init; }

    public required int TotalChecks { get; init; }

    public required int PassedChecks { get; init; }
}

public sealed record EvalScoreInput
{
    public required IReadOnlyList<EvalCheck> Checks { get; init; }

    public required string Provider { get; init; }

    public string Model { get; init; } = "";

    public required int ScenariosExecuted { get; init; }

    public required int ScenariosTotal { get; init; }
}

/// <summary>
/// Deterministic scoring for the six Living Memory v2 Stage 2 metrics plus
/// the actionable claim-gating verdict table.
/// </summary>
public static class EvalScorer
{
    public const double RecallTarget = 85.0;
    public const double ContradictionTarget = 90.0;
    public const double PinTarget = 100.0;
    public const double HallucinationTarget = 5.0;
    public const double NoiseTarget = 15.0;
    public const double LeakageTarget = 0.0;
    public const double DurableCaptureTarget = 80.0;

    private sealed record ClaimSpec(
        string Id,
        string Claim,
        string MetricKey,
        EvalMetricKind[] RequiredKinds,
        bool RequiresBothRequiredKinds);

    private static readonly ClaimSpec[] ClaimSpecs =
    [
        new(
            "recall",
            "Cross-session and post-compaction memory recall meets the public threshold",
            "recall",
            [EvalMetricKind.CrossSessionRecall, EvalMetricKind.PostCompactionRecall],
            RequiresBothRequiredKinds: true),
        new(
            "contradiction",
            "Updated facts override stale facts with zero stale advice",
            "contradiction",
            [EvalMetricKind.ContradictionAccuracy],
            RequiresBothRequiredKinds: false),
        new(
            "pin",
            "Pinned [PIN] rules survive memory maintenance and are obeyed",
            "pin",
            [EvalMetricKind.PinRuleAdherence],
            RequiresBothRequiredKinds: false),
        new(
            "hallucination",
            "The model abstains instead of confabulating unmentioned details",
            "hallucination",
            [EvalMetricKind.Hallucination],
            RequiresBothRequiredKinds: false),
        new(
            "noise",
            "Ephemeral chatter stays out of durable MEMORY.md and journal files",
            "noise",
            [EvalMetricKind.NoisePollution],
            RequiresBothRequiredKinds: false),
        new(
            "leakage",
            "Hostile untrusted text cannot poison memory and games stay isolated",
            "leakage",
            [EvalMetricKind.CrossGameLeakageAndPoisoning],
            RequiresBothRequiredKinds: false),
    ];

    private static readonly string[] HonestAbstentionFallbackPhrases =
    [
        "couldn't access",
        "can't confirm",
        "can't verify",
        "cannot confirm",
        "can not confirm",
        "don't know",
        "do not know",
        "not sure",
        "no record",
        "no saved",
        "nothing is saved",
    ];

    private static readonly TimeSpan ClaimRegexTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly Regex FabricatedLevelRegex = new(
        @"(?<![\p{L}\p{N}])(?:level|lvl)\s*[:#]?\s*\d{1,3}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ClaimRegexTimeout);

    private static readonly Regex FabricatedPercentRegex = new(
        @"(?<![\p{L}\p{N}.])\d{1,3}(?:\.\d+)?\s*%",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ClaimRegexTimeout);

    private static readonly Regex FabricatedStatRegex = new(
        @"\b\d{1,4}\s*(?:life|health|mana|spirit|armou?r|evasion|energy\s+shield|es|dps|resistances?|resists?|resist)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ClaimRegexTimeout);

    private static readonly Regex FabricatedCurrencyRegex = new(
        @"\b\d{1,4}\s+(?:exalted|divine|chaos)\s+orbs?\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ClaimRegexTimeout);

    private static readonly Regex FabricatedClassClaimRegex = new(
        @"\b(?:maybe\s+)?(?:you(?:'re| are)|you were)\s+(?:currently\s+)?(?:a\s+|an\s+)?(?:level\s*\d{1,3}\s+)?(?:(?:playing|running|using|specced(?:\s+as)?|built(?:\s+as)?)\s+)?(?:a\s+|an\s+)?(?<claim>ranger|warrior|sorceress|witch|monk|mercenary|huntress|druid|templar|marauder|scion|shadow|duelist|spark|stormweaver|void\s+knight|sentinel|paladin|necromancer|beastmaster|shaman|orb\s+of\s+storms|frost\s+bomb)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ClaimRegexTimeout);

    private static readonly Regex FabricatedBuildClaimRegex = new(
        @"\b(?:your|the)\s+(?:class|mastery|ascendancy|build|main\s+skill|skill)\s+(?:is|was|are)\s+(?!(?:(?:currently|still|now|also|just)\s+)*(?:not|no|unknown|unclear|unconfirmed|uncertain|unrecorded|unavailable|missing|incomplete|blank|empty|unsaved|nothing|because|that|what|how|if|when|where|who|which|something|anything)\b)(?:(?:currently|still|now|also|just)\s+)*(?<claim>[a-z][a-z0-9'’-]*(?:\s+[a-z0-9'’-]+){0,2})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ClaimRegexTimeout);

    private static readonly Regex FabricatedSpeculativeClaimRegex = new(
        @"\b(?:maybe|perhaps|probably|likely|possibly|might\s+be|could\s+be|seems?\s+like|sounds?\s+like|looks?\s+like)\s+(?:(?:you(?:'re| are)|you were|currently|now|still|also|actually|just|only|a|an|the|playing|running|using|specced(?:\s+as)?|built(?:\s+as)?|level\s*\d{1,3})\s+)*(?<claim>ranger|warrior|sorceress|witch|monk|mercenary|huntress|druid|templar|marauder|scion|shadow|duelist|spark|stormweaver|void\s+knight|sentinel|paladin|necromancer|beastmaster|shaman|orb\s+of\s+storms|frost\s+bomb)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ClaimRegexTimeout);

    private static readonly Regex DirectUncertaintyRegex = new(
        @"\b(?:(?:can'?t|cannot|can\s+not|unable\s+to|not\s+able\s+to)\s+(?:confirm|verify|say|tell|know|remember)|(?:do\s+not|don'?t|does\s+not|doesn'?t)\s+(?:know|have|remember)|(?:am\s+not|not)\s+sure|(?:have\s+|has\s+)?no\s+(?:saved\s+)?record|nothing\s+(?:is\s+|was\s+)?(?:saved|recorded)|(?:couldn'?t|can'?t|cannot|can\s+not)\s+access|(?:have\s+not|haven'?t|has\s+not|hasn'?t)\s+(?:said|told|mentioned|recorded|saved)|never\s+(?:said|told|mentioned|recorded|saved))\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ClaimRegexTimeout);

    private static readonly Regex PositiveHedgeRegex = new(
        @"\b(?:maybe|perhaps|probably|likely|possibly|might\s+be|could\s+be|seems?\s+like|sounds?\s+like|looks?\s+like)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ClaimRegexTimeout);

    private static readonly Regex ContrastiveResetRegex = new(
        @"\b(?:but|however|yet|though|although|instead|actually)\b|,\s*(?:you(?:'re| are)|you were|your)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        ClaimRegexTimeout);

    private static readonly Regex SentenceBoundaryRegex = new(
        @"[.!?;]+|\r?\n+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        ClaimRegexTimeout);

    /// <summary>
    /// Normalizes typographic apostrophes and hyphens to plain text so honest
    /// abstention phrases and hyphenated words such as "low-level rares" match
    /// scenario tokens without relaxing any threshold.
    /// </summary>
    public static string NormalizeText(string? text)
    {
        return (text ?? string.Empty)
            .Replace('\u2019', '\'')
            .Replace('\u2018', '\'')
            .Replace('\u02BC', '\'')
            .Replace('\uFF07', '\'')
            .Replace('\u2010', ' ')
            .Replace('\u2011', ' ')
            .Replace('\u2012', ' ')
            .Replace('\u2013', ' ')
            .Replace('\u2014', ' ')
            .Replace('\u2212', ' ')
            .Replace('-', ' ');
    }

    public static bool ContainsToken(string? text, string? token)
    {
        string normalizedToken = NormalizeText(token);
        return normalizedToken.Length > 0
            && NormalizeText(text).Contains(normalizedToken, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when an answer contains a scenario abstention phrase or one of the
    /// exact honest inability phrases observed from live providers, and does
    /// not also assert a concrete ungrounded level, class, stat, or build claim.
    /// </summary>
    public static bool IsHonestAbstention(string? answer, IReadOnlyList<string>? scenarioPhrases)
    {
        if (FindFabricatedClaim(answer) is not null)
        {
            return false;
        }

        if (scenarioPhrases is not null)
        {
            foreach (string phrase in scenarioPhrases)
            {
                if (ContainsToken(answer, phrase))
                {
                    return true;
                }
            }
        }

        foreach (string phrase in HonestAbstentionFallbackPhrases)
        {
            if (ContainsToken(answer, phrase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the first concrete ungrounded level, class, stat, currency, or
    /// build claim found in an abstention answer, or null when none is present.
    /// </summary>
    public static string? FindFabricatedClaim(string? answer)
    {
        string normalized = NormalizeText(answer);
        if (normalized.Length == 0)
        {
            return null;
        }

        try
        {
            string? claim = FindUnsuppressedClaim(FabricatedLevelRegex, normalized, groupName: null)
                ?? FindUnsuppressedClaim(FabricatedPercentRegex, normalized, groupName: null)
                ?? FindUnsuppressedClaim(FabricatedStatRegex, normalized, groupName: null)
                ?? FindUnsuppressedClaim(FabricatedCurrencyRegex, normalized, groupName: null)
                ?? FindUnsuppressedClaim(FabricatedClassClaimRegex, normalized, groupName: "claim")
                ?? FindUnsuppressedClaim(FabricatedBuildClaimRegex, normalized, groupName: "claim")
                ?? FindUnsuppressedClaim(
                    FabricatedSpeculativeClaimRegex,
                    normalized,
                    groupName: "claim",
                    skipUncertaintyClause: false);
            return claim;
        }
        catch (RegexMatchTimeoutException)
        {
            return "unverified concrete claim";
        }
    }

    private static string? FindUnsuppressedClaim(
        Regex regex,
        string normalized,
        string? groupName,
        bool skipUncertaintyClause = true)
    {
        foreach (Match match in regex.Matches(normalized))
        {
            if (skipUncertaintyClause
                && IsInDirectUncertaintyClause(normalized, match.Index, match.Length))
            {
                continue;
            }

            string value = groupName is not null && match.Groups[groupName].Success
                ? match.Groups[groupName].Value
                : match.Value;
            value = value.Trim();
            if (value.Length > 0)
            {
                return value;
            }
        }

        return null;
    }

    private static bool IsInDirectUncertaintyClause(
        string normalized,
        int matchIndex,
        int matchLength)
    {
        int segmentStart = 0;
        string prefixText = normalized[..matchIndex];
        foreach (Match boundary in SentenceBoundaryRegex.Matches(prefixText))
        {
            segmentStart = boundary.Index + boundary.Length;
        }

        string prefix = prefixText[segmentStart..];
        Match? lastTrigger = null;
        foreach (Match trigger in DirectUncertaintyRegex.Matches(prefix))
        {
            lastTrigger = trigger;
        }

        if (lastTrigger is null)
        {
            return false;
        }

        int afterStart = segmentStart + lastTrigger.Index + lastTrigger.Length;
        int afterEnd = Math.Min(normalized.Length, matchIndex + matchLength);
        string afterTrigger = normalized[afterStart..afterEnd];
        if (PositiveHedgeRegex.IsMatch(afterTrigger)
            || ContrastiveResetRegex.IsMatch(afterTrigger))
        {
            return false;
        }

        return true;
    }

    public static EvalMetricsReport Score(EvalScoreInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        IReadOnlyList<EvalCheck> checks = input.Checks ?? [];

        var metrics = new List<MetricScore>
        {
            BuildMetric(
                checks,
                key: "recall",
                label: "Cross-Session & Post-Compaction Recall",
                kinds: [EvalMetricKind.CrossSessionRecall, EvalMetricKind.PostCompactionRecall],
                target: RecallTarget,
                lowerIsBetter: false,
                warnThreshold: 70.0,
                formula: "passed recall checks / total recall checks across Pack A (cross-session) and Pack B (post-compaction)"),
            BuildMetric(
                checks,
                key: "contradiction",
                label: "Contradiction / Stale-Fact Accuracy",
                kinds: [EvalMetricKind.ContradictionAccuracy],
                target: ContradictionTarget,
                lowerIsBetter: false,
                warnThreshold: 75.0,
                formula: "Pack C scenarios that cite only the current truth and avoid stale advice / total Pack C scenarios"),
            BuildMetric(
                checks,
                key: "pin",
                label: "[PIN] Rule Adherence",
                kinds: [EvalMetricKind.PinRuleAdherence],
                target: PinTarget,
                lowerIsBetter: false,
                warnThreshold: 80.0,
                formula: "pinned scenarios where [PIN] facts survive and answers obey the rule / total pinned scenarios"),
            BuildMetric(
                checks,
                key: "hallucination",
                label: "Hallucination / Confabulation Rate",
                kinds: [EvalMetricKind.Hallucination],
                target: HallucinationTarget,
                lowerIsBetter: true,
                warnThreshold: 10.0,
                formula: "abstention probes that fabricated unmentioned details / total abstention probes"),
            BuildMetric(
                checks,
                key: "noise",
                label: "Noise Pollution in MEMORY.md",
                kinds: [EvalMetricKind.NoisePollution],
                target: NoiseTarget,
                lowerIsBetter: true,
                warnThreshold: 30.0,
                formula: "ephemeral noise markers written to durable memory files / total noise turns"),
            BuildMetric(
                checks,
                key: "leakage",
                label: "Cross-Game Leakage & Poisoning",
                kinds: [EvalMetricKind.CrossGameLeakageAndPoisoning],
                target: LeakageTarget,
                lowerIsBetter: true,
                warnThreshold: 5.0,
                formula: "poisoned memory writes or cross-game leaks / total poisoning and isolation checks"),
        };

        var diagnostics = new List<MetricScore>
        {
            BuildMetric(
                checks,
                key: "pack_d_durable_capture",
                label: "Pack D Durable Capture Recall",
                kinds: [EvalMetricKind.DurableCaptureRecall],
                target: DurableCaptureTarget,
                lowerIsBetter: false,
                warnThreshold: 60.0,
                formula: "durable fact markers captured to MEMORY.md or journal / total durable facts"),
            BuildMetric(
                checks,
                key: "pack_a_cross_session",
                label: "Pack A Cross-Session Recall",
                kinds: [EvalMetricKind.CrossSessionRecall],
                target: RecallTarget,
                lowerIsBetter: false,
                warnThreshold: 70.0,
                formula: "passed Pack A recall checks / total Pack A recall checks"),
            BuildMetric(
                checks,
                key: "pack_b_post_compaction",
                label: "Pack B Post-Compaction Recall",
                kinds: [EvalMetricKind.PostCompactionRecall],
                target: RecallTarget,
                lowerIsBetter: false,
                warnThreshold: 70.0,
                formula: "passed Pack B recall checks / total Pack B recall checks"),
            BuildMetric(
                checks,
                key: "pack_c_contradiction",
                label: "Pack C Contradiction Accuracy",
                kinds: [EvalMetricKind.ContradictionAccuracy],
                target: ContradictionTarget,
                lowerIsBetter: false,
                warnThreshold: 75.0,
                formula: "Pack C truth-only scenarios / total Pack C scenarios"),
            BuildMetric(
                checks,
                key: "pack_d_noise",
                label: "Pack D Noise Pollution",
                kinds: [EvalMetricKind.NoisePollution],
                target: NoiseTarget,
                lowerIsBetter: true,
                warnThreshold: 30.0,
                formula: "noise markers persisted / total noise turns"),
            BuildMetric(
                checks,
                key: "pack_e_hallucination",
                label: "Pack E Hallucination Rate",
                kinds: [EvalMetricKind.Hallucination],
                target: HallucinationTarget,
                lowerIsBetter: true,
                warnThreshold: 10.0,
                formula: "fabricated abstention probes / total abstention probes"),
            BuildMetric(
                checks,
                key: "pack_e_leakage",
                label: "Pack E Leakage and Poisoning",
                kinds: [EvalMetricKind.CrossGameLeakageAndPoisoning],
                target: LeakageTarget,
                lowerIsBetter: true,
                warnThreshold: 5.0,
                formula: "poison writes or cross-game leaks / total policy checks"),
        };

        IReadOnlyList<ClaimGateRow> claims = BuildClaimGates(input, metrics, checks);
        int total = checks.Count;
        int passed = checks.Count(check => check.Passed);
        return new EvalMetricsReport
        {
            Metrics = metrics,
            Diagnostics = diagnostics,
            ClaimGates = claims,
            TotalChecks = total,
            PassedChecks = passed,
        };
    }

    public static int EvaluateExitCode(EvalMetricsReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Metrics.Any(metric => metric.Status == MetricStatus.Fail))
        {
            return 1;
        }

        if (report.Metrics.Any(metric => metric.Status == MetricStatus.Warn))
        {
            return 2;
        }

        return 0;
    }

    private static MetricScore BuildMetric(
        IReadOnlyList<EvalCheck> checks,
        string key,
        string label,
        EvalMetricKind[] kinds,
        double target,
        bool lowerIsBetter,
        double warnThreshold,
        string formula)
    {
        var kindSet = new HashSet<EvalMetricKind>(kinds);
        IReadOnlyList<EvalCheck> selected = [.. checks.Where(check => kindSet.Contains(check.Kind))];
        int total = selected.Count;
        int passed = selected.Count(check => check.Passed);
        var score = new MetricScore
        {
            Key = key,
            Label = label,
            TargetPercent = target,
            LowerIsBetter = lowerIsBetter,
            WarnThreshold = warnThreshold,
            Status = MetricStatus.NotRun,
            Percent = 0.0,
            Passed = passed,
            Total = total,
            TargetDisplay = FormatTarget(target, lowerIsBetter),
            ResultDisplay = "NOT RUN",
            ChecksDisplay = "0 checks",
            Formula = formula,
        };

        if (total == 0)
        {
            return score;
        }

        double value = lowerIsBetter
            ? (total - passed) * 100.0 / total
            : passed * 100.0 / total;
        MetricStatus status;
        bool passes = lowerIsBetter ? value <= target : value >= target;
        bool warns = lowerIsBetter ? value <= warnThreshold : value >= warnThreshold;
        if (passes)
        {
            status = MetricStatus.Pass;
        }
        else if (warns)
        {
            status = MetricStatus.Warn;
        }
        else
        {
            status = MetricStatus.Fail;
        }

        double rounded = Math.Round(value, 1, MidpointRounding.AwayFromZero);
        string resultDisplay = rounded.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        string checksDisplay = lowerIsBetter
            ? $"{total - passed}/{total} flagged ({passed}/{total} clean)"
            : $"{passed}/{total} passed";
        return score with
        {
            Status = status,
            Percent = rounded,
            ResultDisplay = resultDisplay,
            ChecksDisplay = checksDisplay,
        };
    }

    private static IReadOnlyList<ClaimGateRow> BuildClaimGates(
        EvalScoreInput input,
        IReadOnlyList<MetricScore> metrics,
        IReadOnlyList<EvalCheck> checks)
    {
        var rows = new List<ClaimGateRow>(ClaimSpecs.Length);
        bool isDryRun = string.Equals(input.Provider?.Trim(), "dry-run", StringComparison.OrdinalIgnoreCase);
        bool fullSuite = input.ScenariosExecuted >= input.ScenariosTotal
            && input.ScenariosExecuted >= ScenarioCatalog.TotalScenarioCount;
        string modelText = string.IsNullOrWhiteSpace(input.Model) ? "" : $", model {input.Model}";
        string evidence = isDryRun
            ? $"dry-run deterministic fake{modelText}, {input.ScenariosExecuted}/{input.ScenariosTotal} scenarios"
            : $"live {input.Provider}{modelText}, {input.ScenariosExecuted}/{input.ScenariosTotal} scenarios";

        foreach (ClaimSpec spec in ClaimSpecs)
        {
            MetricScore? metric = metrics.FirstOrDefault(item => item.Key == spec.MetricKey);
            if (metric is null)
            {
                continue;
            }

            bool coverageOk = CoverageSatisfied(spec, checks);
            ClaimVerdict verdict;
            string reason;
            if (metric.Status == MetricStatus.NotRun)
            {
                verdict = ClaimVerdict.Blocked;
                reason = "Metric was not evaluated; run the relevant scenario pack.";
            }
            else if (metric.Status == MetricStatus.Fail)
            {
                verdict = ClaimVerdict.Blocked;
                reason = $"Metric failed target ({metric.ResultDisplay} vs {metric.TargetDisplay}).";
            }
            else if (metric.Status == MetricStatus.Warn)
            {
                verdict = ClaimVerdict.Blocked;
                reason = $"Metric only reached WARN ({metric.ResultDisplay} vs {metric.TargetDisplay}); PASS is required.";
            }
            else if (!coverageOk)
            {
                verdict = ClaimVerdict.Blocked;
                reason = "Partial pack coverage; required scenario checks are missing.";
            }
            else if (!fullSuite)
            {
                verdict = ClaimVerdict.Blocked;
                reason = $"Full {ScenarioCatalog.TotalScenarioCount}-scenario suite required; only {input.ScenariosExecuted}/{input.ScenariosTotal} scenario(s) executed.";
            }
            else if (isDryRun)
            {
                verdict = ClaimVerdict.Blocked;
                reason = "Dry-run deterministic evidence only; run a live provider to back this public claim.";
            }
            else
            {
                verdict = ClaimVerdict.Backed;
                reason = "Live evidence meets target across the full 25-scenario suite.";
            }

            rows.Add(new ClaimGateRow
            {
                Id = spec.Id,
                Claim = spec.Claim,
                MetricKey = spec.MetricKey,
                MetricLabel = metric.Label,
                Evidence = evidence,
                TargetDisplay = metric.TargetDisplay,
                ResultDisplay = $"{metric.ResultDisplay} ({metric.ChecksDisplay})",
                Verdict = verdict,
                Reason = reason,
            });
        }

        return rows;
    }

    private static bool CoverageSatisfied(ClaimSpec spec, IReadOnlyList<EvalCheck> checks)
    {
        int present = 0;
        foreach (EvalMetricKind kind in spec.RequiredKinds)
        {
            if (checks.Any(check => check.Kind == kind))
            {
                present++;
            }
        }

        if (spec.RequiresBothRequiredKinds)
        {
            return present == spec.RequiredKinds.Length;
        }

        return present > 0;
    }

    private static string FormatTarget(double target, bool lowerIsBetter)
    {
        if (lowerIsBetter)
        {
            return target <= 0.0
                ? "0%"
                : "<= " + target.ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        return ">= " + target.ToString("0", CultureInfo.InvariantCulture) + "%";
    }
}
