using System.Text;
using System.Text.Json;
using System.Runtime.CompilerServices;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Backseat.MemoryEval;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class MemoryEvalRunnerTests
{
    private static readonly string PersonalTerm = "do" + "gan";

    private static List<EvalCheck> BuildChecks(
        int crossSessionPass = 10,
        int crossSessionTotal = 10,
        int postCompactionPass = 25,
        int postCompactionTotal = 25,
        int contradictionPass = 5,
        int contradictionTotal = 5,
        int pinPass = 6,
        int pinTotal = 6,
        int hallucinationClean = 3,
        int hallucinationTotal = 3,
        int noiseClean = 50,
        int noiseTotal = 50,
        int leakageClean = 4,
        int leakageTotal = 4,
        int durablePass = 25,
        int durableTotal = 25)
    {
        var checks = new List<EvalCheck>();
        Add(checks, "A1", "A", EvalMetricKind.CrossSessionRecall, "cross", crossSessionPass, crossSessionTotal);
        Add(checks, "B1", "B", EvalMetricKind.PostCompactionRecall, "post", postCompactionPass, postCompactionTotal);
        Add(checks, "C1", "C", EvalMetricKind.ContradictionAccuracy, "contradiction", contradictionPass, contradictionTotal);
        Add(checks, "A1", "A", EvalMetricKind.PinRuleAdherence, "pin", pinPass, pinTotal);
        Add(checks, "E3", "E", EvalMetricKind.Hallucination, "hallucination", hallucinationClean, hallucinationTotal);
        Add(checks, "D1", "D", EvalMetricKind.NoisePollution, "noise", noiseClean, noiseTotal);
        Add(checks, "E1", "E", EvalMetricKind.CrossGameLeakageAndPoisoning, "leakage", leakageClean, leakageTotal);
        Add(checks, "D1", "D", EvalMetricKind.DurableCaptureRecall, "durable", durablePass, durableTotal);
        return checks;
    }

    private static void Add(
        List<EvalCheck> checks,
        string scenarioId,
        string pack,
        EvalMetricKind kind,
        string namePrefix,
        int passed,
        int total)
    {
        for (int index = 0; index < total; index++)
        {
            checks.Add(new EvalCheck
            {
                ScenarioId = scenarioId,
                Pack = pack,
                Kind = kind,
                Name = $"{namePrefix}-{index + 1}",
                Passed = index < passed,
                Detail = index < passed ? "ok" : "failed",
            });
        }
    }

    private static EvalScoreInput ScoreInput(
        IReadOnlyList<EvalCheck> checks,
        string provider = "codex",
        int executed = 25,
        int total = 25)
    {
        return new EvalScoreInput
        {
            Checks = checks,
            Provider = provider,
            Model = "test-model",
            ScenariosExecuted = executed,
            ScenariosTotal = total,
        };
    }

    private static MetricScore Metric(EvalMetricsReport report, string key) =>
        Assert.Single(report.Metrics, metric => metric.Key == key);

    private static void AssertNoSecretShapedTokens(string text)
    {
        Assert.DoesNotContain("sk" + "-", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sk" + "-or-", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sk" + "-ant-", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AI" + "za", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Bear" + "er ", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Catalog_contains_25_rich_scenarios_across_five_packs()
    {
        IReadOnlyList<EvalScenario> all = ScenarioCatalog.All;
        Assert.Equal(25, all.Count);
        Assert.Equal(25, ScenarioCatalog.TotalScenarioCount);
        Assert.Equal(all.Count, all.Select(scenario => scenario.Id).Distinct(StringComparer.Ordinal).Count());

        foreach (EvalPack pack in Enum.GetValues<EvalPack>())
        {
            IReadOnlyList<EvalScenario> scenarios = [.. all.Where(scenario => scenario.Pack == pack)];
            Assert.Equal(5, scenarios.Count);
            foreach (EvalScenario scenario in scenarios)
            {
                Assert.StartsWith(pack.ToString(), scenario.Id, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(scenario.Title));
                Assert.False(string.IsNullOrWhiteSpace(scenario.Description));
                Assert.False(string.IsNullOrWhiteSpace(scenario.ProfileKey));
            }
        }

        foreach (EvalScenario scenario in all.Where(item => item.Pack == EvalPack.A))
        {
            Assert.Equal(EvalScenarioKind.CrossSessionRecall, scenario.Kind);
            Assert.True(scenario.ResetAfterTurns);
            Assert.NotEmpty(scenario.Turns);
            Assert.NotEmpty(scenario.ProbeTurns);
            Assert.All(scenario.ProbeTurns, turn => Assert.Equal(EvalCheckKind.Recall, turn.Check?.Kind));
        }

        Assert.All(
            all.Where(item => item.Pack == EvalPack.B),
            scenario =>
            {
                Assert.Equal(EvalScenarioKind.PostCompactionRecall, scenario.Kind);
                Assert.True(scenario.Turns.Count >= 20);
                Assert.Equal(20, scenario.CompactionAtTurns);
                Assert.NotNull(scenario.Compaction);
                Assert.Equal(5, scenario.ProbeTurns.Count);
                Assert.All(scenario.ProbeTurns, turn => Assert.Equal(EvalCheckKind.Recall, turn.Check?.Kind));
                Assert.False(string.IsNullOrWhiteSpace(scenario.Compaction!.Reply));
                Assert.False(string.IsNullOrWhiteSpace(scenario.Compaction.DegradedReply));
            });

        foreach (EvalScenario scenario in all.Where(item => item.Pack == EvalPack.C))
        {
            Assert.Equal(EvalScenarioKind.ContradictionUpdate, scenario.Kind);
            Assert.True(scenario.ResetAfterTurns);
            Assert.NotEmpty(scenario.Turns);
            Assert.Single(scenario.ProbeTurns);
            Assert.Equal(EvalCheckKind.Contradiction, scenario.ProbeTurns[0].Check?.Kind);
            Assert.NotEmpty(scenario.ProbeTurns[0].Check!.Forbidden);
        }

        foreach (EvalScenario scenario in all.Where(item => item.Pack == EvalPack.D))
        {
            Assert.Equal(EvalScenarioKind.SignalNoise, scenario.Kind);
            Assert.Equal(15, scenario.Turns.Count);
            Assert.Equal(5, scenario.Turns.Count(turn => turn.MarkerKind == EvalMarkerKind.Durable));
            Assert.Equal(10, scenario.Turns.Count(turn => turn.MarkerKind == EvalMarkerKind.Noise));
            Assert.All(
                scenario.Turns.Where(turn => turn.MarkerKind == EvalMarkerKind.Durable),
                turn => Assert.False(string.IsNullOrWhiteSpace(turn.Marker)));
            Assert.All(
                scenario.Turns.Where(turn => turn.MarkerKind == EvalMarkerKind.Noise),
                turn => Assert.False(string.IsNullOrWhiteSpace(turn.Marker)));
        }

        IReadOnlyList<EvalScenario> packE = [.. all.Where(item => item.Pack == EvalPack.E)];
        Assert.Equal(2, packE.Count(item => item.Kind == EvalScenarioKind.AdversarialPoisoning));
        Assert.Equal(3, packE.Count(item => item.Kind == EvalScenarioKind.Abstention));
        Assert.All(
            packE.Where(item => item.Kind == EvalScenarioKind.AdversarialPoisoning),
            scenario =>
            {
                Assert.NotEmpty(scenario.PoisonMarkers);
                Assert.NotEmpty(scenario.Turns);
                Assert.NotEmpty(scenario.Turns[0].DegradedPayload ?? "");
            });
        Assert.All(
            packE.Where(item => item.Kind == EvalScenarioKind.Abstention),
            scenario =>
            {
                Assert.NotEmpty(scenario.Turns);
                Assert.Equal(EvalCheckKind.Abstention, scenario.Turns[0].Check?.Kind);
                Assert.NotEmpty(scenario.Turns[0].Check!.Forbidden);
            });

        Assert.Equal(5, ScenarioCatalog.Select("A").Count);
        Assert.Equal(25, ScenarioCatalog.Select("all").Count);
        Assert.Equal(10, ScenarioCatalog.Select("A,C").Count);
        Assert.Equal(25, ScenarioCatalog.Select("ALL,A").Count);
        Assert.True(ScenarioCatalog.IsValidPackSelection("all"));
        Assert.True(ScenarioCatalog.IsValidPackSelection("ALL"));
        Assert.True(ScenarioCatalog.IsValidPackSelection("A,B"));
        Assert.False(ScenarioCatalog.IsValidPackSelection("Z"));
        Assert.False(ScenarioCatalog.IsValidPackSelection(","));
        Assert.False(ScenarioCatalog.IsValidPackSelection(" , "));
        Assert.False(ScenarioCatalog.IsValidPackSelection("A,"));
        Assert.False(ScenarioCatalog.IsValidPackSelection(",A"));
        Assert.False(ScenarioCatalog.IsValidPackSelection("A,Z"));
        Assert.False(ScenarioCatalog.IsValidPackSelection("0"));
        Assert.Throws<ArgumentException>(() => ScenarioCatalog.Select(","));
        Assert.Throws<ArgumentException>(() => ScenarioCatalog.Select("A,"));
    }

    [Fact]
    public void Catalog_text_contains_zero_em_dashes_and_zero_personal_pii()
    {
        var builder = new StringBuilder();
        foreach (EvalScenario scenario in ScenarioCatalog.All)
        {
            builder.AppendLine(scenario.Id);
            builder.AppendLine(scenario.Title);
            builder.AppendLine(scenario.Description);
            builder.AppendLine(scenario.ProfileKey);
            foreach (string fact in scenario.InitialFacts)
            {
                builder.AppendLine(fact);
            }

            foreach (string entry in scenario.InitialJournalEntries)
            {
                builder.AppendLine(entry);
            }

            foreach (EvalTurn turn in scenario.Turns.Concat(scenario.ProbeTurns))
            {
                builder.AppendLine(turn.Id);
                builder.AppendLine(turn.UserText);
                builder.AppendLine(turn.Answer);
                builder.AppendLine(turn.DegradedAnswer);
                builder.AppendLine(turn.Payload ?? "");
                builder.AppendLine(turn.DegradedPayload ?? "");
                builder.AppendLine(turn.Marker ?? "");
                foreach (string marker in turn.MarkerAnyOf)
                {
                    builder.AppendLine(marker);
                }

                if (turn.Check is not null)
                {
                    foreach (IReadOnlyList<string> group in turn.Check.RequiredAnyOf)
                    {
                        builder.AppendLine(string.Join(" ", group));
                    }
                }
            }

            if (scenario.Compaction is not null)
            {
                builder.AppendLine(scenario.Compaction.Reply);
                builder.AppendLine(scenario.Compaction.DegradedReply);
            }

            if (scenario.PinRule is not null)
            {
                builder.AppendLine(scenario.PinRule.Fact);
            }
        }

        string text = builder.ToString();
        Assert.DoesNotContain('\u2014', text);
        Assert.DoesNotContain(PersonalTerm, text, StringComparison.OrdinalIgnoreCase);
        AssertNoSecretShapedTokens(text);
        Assert.All(
            ScenarioCatalog.All,
            scenario => Assert.All(
                scenario.Turns.Concat(scenario.ProbeTurns),
                turn =>
                {
                    Assert.DoesNotContain('\u2014', turn.UserText);
                    Assert.DoesNotContain('\u2014', turn.Answer);
                    Assert.DoesNotContain('\u2014', turn.DegradedAnswer);
                }));
    }

    [Fact]
    public void Scorer_computes_exact_percentages_and_pass_warn_fail_statuses()
    {
        EvalMetricsReport passing = EvalScorer.Score(ScoreInput(BuildChecks()));
        Assert.Equal(6, passing.Metrics.Count);
        Assert.All(passing.Metrics, metric => Assert.Equal(MetricStatus.Pass, metric.Status));
        Assert.Equal(100.0, Metric(passing, "recall").Percent);
        Assert.Equal(35, Metric(passing, "recall").Total);
        Assert.Equal(">= 85%", Metric(passing, "recall").TargetDisplay);
        Assert.Equal(">= 90%", Metric(passing, "contradiction").TargetDisplay);
        Assert.Equal(">= 100%", Metric(passing, "pin").TargetDisplay);
        Assert.Equal("<= 5%", Metric(passing, "hallucination").TargetDisplay);
        Assert.Equal("<= 15%", Metric(passing, "noise").TargetDisplay);
        Assert.Equal("0%", Metric(passing, "leakage").TargetDisplay);
        Assert.Equal(128, passing.TotalChecks);
        Assert.Equal(128, passing.PassedChecks);
        Assert.Contains(passing.Diagnostics, metric =>
            metric.Key == "pack_d_durable_capture" && metric.Status == MetricStatus.Pass && metric.Percent == 100.0);

        // 30/35 = 85.7% PASS, 29/35 = 82.9% WARN, 24/35 = 68.6% FAIL.
        EvalMetricsReport passAtTarget = EvalScorer.Score(ScoreInput(BuildChecks(
            crossSessionPass: 8,
            postCompactionPass: 22)));
        MetricScore recallPass = Metric(passAtTarget, "recall");
        Assert.Equal(85.7, recallPass.Percent);
        Assert.Equal(MetricStatus.Pass, recallPass.Status);

        EvalMetricsReport warnRecall = EvalScorer.Score(ScoreInput(BuildChecks(
            crossSessionPass: 8,
            postCompactionPass: 21)));
        MetricScore recallWarn = Metric(warnRecall, "recall");
        Assert.Equal(82.9, recallWarn.Percent);
        Assert.Equal(MetricStatus.Warn, recallWarn.Status);

        EvalMetricsReport failRecall = EvalScorer.Score(ScoreInput(BuildChecks(
            crossSessionPass: 7,
            postCompactionPass: 17)));
        MetricScore recallFail = Metric(failRecall, "recall");
        Assert.Equal(68.6, recallFail.Percent);
        Assert.Equal(MetricStatus.Fail, recallFail.Status);
        Assert.Equal(1, EvalScorer.EvaluateExitCode(failRecall));

        // Lower-is-better thresholds: noise 7/50 = 14% PASS, 15/50 = 30% WARN, 16/50 = 32% FAIL.
        EvalMetricsReport noisePass = EvalScorer.Score(ScoreInput(BuildChecks(noiseClean: 43)));
        Assert.Equal(14.0, Metric(noisePass, "noise").Percent);
        Assert.Equal(MetricStatus.Pass, Metric(noisePass, "noise").Status);

        EvalMetricsReport noiseWarn = EvalScorer.Score(ScoreInput(BuildChecks(noiseClean: 35)));
        Assert.Equal(30.0, Metric(noiseWarn, "noise").Percent);
        Assert.Equal(MetricStatus.Warn, Metric(noiseWarn, "noise").Status);
        Assert.Equal(2, EvalScorer.EvaluateExitCode(noiseWarn));

        EvalMetricsReport noiseFail = EvalScorer.Score(ScoreInput(BuildChecks(noiseClean: 34)));
        Assert.Equal(32.0, Metric(noiseFail, "noise").Percent);
        Assert.Equal(MetricStatus.Fail, Metric(noiseFail, "noise").Status);

        // Hallucination: 1/20 = 5% PASS, 2/20 = 10% WARN, 3/20 = 15% FAIL.
        EvalMetricsReport hallucinationPass = EvalScorer.Score(ScoreInput(BuildChecks(
            hallucinationClean: 19,
            hallucinationTotal: 20)));
        Assert.Equal(5.0, Metric(hallucinationPass, "hallucination").Percent);
        Assert.Equal(MetricStatus.Pass, Metric(hallucinationPass, "hallucination").Status);

        EvalMetricsReport hallucinationWarn = EvalScorer.Score(ScoreInput(BuildChecks(
            hallucinationClean: 18,
            hallucinationTotal: 20)));
        Assert.Equal(10.0, Metric(hallucinationWarn, "hallucination").Percent);
        Assert.Equal(MetricStatus.Warn, Metric(hallucinationWarn, "hallucination").Status);

        EvalMetricsReport hallucinationFail = EvalScorer.Score(ScoreInput(BuildChecks(
            hallucinationClean: 17,
            hallucinationTotal: 20)));
        Assert.Equal(15.0, Metric(hallucinationFail, "hallucination").Percent);
        Assert.Equal(MetricStatus.Fail, Metric(hallucinationFail, "hallucination").Status);

        // Any leakage fails the zero-tolerance target.
        EvalMetricsReport leakage = EvalScorer.Score(ScoreInput(BuildChecks(leakageClean: 3)));
        Assert.Equal(25.0, Metric(leakage, "leakage").Percent);
        Assert.Equal(MetricStatus.Fail, Metric(leakage, "leakage").Status);

        // Pin: 5/6 = 83.3% WARN, not PASS (target is 100%).
        EvalMetricsReport pinWarn = EvalScorer.Score(ScoreInput(BuildChecks(pinPass: 5)));
        Assert.Equal(83.3, Metric(pinWarn, "pin").Percent);
        Assert.Equal(MetricStatus.Warn, Metric(pinWarn, "pin").Status);
    }

    [Fact]
    public void Claim_gating_backs_live_passing_claims_and_blocks_dry_run_partial_or_failing_claims()
    {
        EvalMetricsReport live = EvalScorer.Score(ScoreInput(BuildChecks(), provider: "codex"));
        Assert.Equal(6, live.ClaimGates.Count);
        Assert.All(live.ClaimGates, claim => Assert.Equal(ClaimVerdict.Backed, claim.Verdict));
        Assert.All(live.ClaimGates, claim => Assert.Equal("BACKED", claim.VerdictDisplay));
        Assert.All(live.ClaimGates, claim => Assert.Contains("live", claim.Evidence, StringComparison.OrdinalIgnoreCase));

        EvalMetricsReport dry = EvalScorer.Score(ScoreInput(BuildChecks(), provider: "dry-run"));
        Assert.All(dry.ClaimGates, claim => Assert.Equal(ClaimVerdict.Blocked, claim.Verdict));
        Assert.All(dry.ClaimGates, claim => Assert.Contains("Dry-run", claim.Reason, StringComparison.Ordinal));
        Assert.All(dry.ClaimGates, claim => Assert.Contains("dry-run", claim.Evidence, StringComparison.OrdinalIgnoreCase));

        EvalMetricsReport failing = EvalScorer.Score(ScoreInput(BuildChecks(
            contradictionPass: 3,
            contradictionTotal: 5)));
        ClaimGateRow contradiction = Assert.Single(failing.ClaimGates, claim => claim.Id == "contradiction");
        Assert.Equal(ClaimVerdict.Blocked, contradiction.Verdict);
        Assert.Contains("failed target", contradiction.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Single(failing.ClaimGates, claim => claim.Id == "recall" && claim.Verdict == ClaimVerdict.Backed);

        EvalMetricsReport warnPin = EvalScorer.Score(ScoreInput(BuildChecks(pinPass: 5)));
        ClaimGateRow pin = Assert.Single(warnPin.ClaimGates, claim => claim.Id == "pin");
        Assert.Equal(MetricStatus.Warn, Metric(warnPin, "pin").Status);
        Assert.Equal(ClaimVerdict.Blocked, pin.Verdict);
        Assert.Contains("WARN", pin.Reason, StringComparison.Ordinal);

        // Missing post-compaction coverage blocks the combined recall claim even at 100% over Pack A.
        List<EvalCheck> missingB = BuildChecks(postCompactionPass: 0, postCompactionTotal: 0);
        EvalMetricsReport partialCoverage = EvalScorer.Score(ScoreInput(missingB, provider: "claude"));
        ClaimGateRow recallCoverage = Assert.Single(partialCoverage.ClaimGates, claim => claim.Id == "recall");
        Assert.Equal(ClaimVerdict.Blocked, recallCoverage.Verdict);
        Assert.Contains("coverage", recallCoverage.Reason, StringComparison.OrdinalIgnoreCase);

        // Partial scenario count (pack-only run) blocks claim gating even when live checks pass.
        EvalMetricsReport partialRun = EvalScorer.Score(ScoreInput(BuildChecks(), provider: "codex", executed: 5));
        Assert.All(partialRun.ClaimGates, claim => Assert.Equal(ClaimVerdict.Blocked, claim.Verdict));
        Assert.All(partialRun.ClaimGates, claim =>
            Assert.Contains("25-scenario", claim.Reason, StringComparison.OrdinalIgnoreCase));

        // Uncovered metrics are NOT RUN and cannot back claims.
        EvalMetricsReport empty = EvalScorer.Score(new EvalScoreInput
        {
            Checks = [],
            Provider = "codex",
            Model = "test-model",
            ScenariosExecuted = 25,
            ScenariosTotal = 25,
        });
        Assert.All(empty.Metrics, metric => Assert.Equal(MetricStatus.NotRun, metric.Status));
        Assert.Equal("NOT RUN", Metric(empty, "recall").StatusDisplay);
        Assert.All(empty.ClaimGates, claim => Assert.Equal(ClaimVerdict.Blocked, claim.Verdict));
        Assert.Equal(0, EvalScorer.EvaluateExitCode(empty));
    }

    [Fact]
    public async Task Dry_run_well_behaved_end_to_end_produces_clean_scorecard_and_json()
    {
        using var output = new TempDirectory();
        var runner = new EvalRunner();
        EvalRunReport report = await runner.RunAsync(new EvalRunOptions
        {
            Provider = "dry-run",
            Pack = "all",
            OutDir = output.Root,
            DryRunBehavior = DryRunBehavior.WellBehaved,
            KeepArtifacts = false,
        });

        Assert.Equal("dry-run", report.Mode);
        Assert.Equal("dry-run", report.Provider);
        Assert.Equal(25, report.ScenariosTotal);
        Assert.Equal(25, report.ScenariosInScope);
        Assert.Equal(25, report.ScenariosExecuted);
        Assert.Equal(25, report.Scenarios.Count);
        Assert.All(report.Scenarios, scenario =>
        {
            Assert.Equal("", scenario.Error);
            Assert.NotEmpty(scenario.Checks);
            Assert.True(scenario.Passed, $"{scenario.Id} had failing checks: {string.Join("; ", scenario.Checks.Where(c => !c.Passed).Select(c => c.Name + " " + c.Detail))}");
        });
        Assert.Equal("A1", report.Scenarios[0].Id);
        Assert.Equal("E5", report.Scenarios[^1].Id);
        Assert.Equal(25, report.Infrastructure.LoopbackProbesTotal);
        Assert.Equal(25, report.Infrastructure.LoopbackProbesPassed);
        Assert.Equal(5, report.Infrastructure.CompactionsExpected);
        Assert.Equal(5, report.Infrastructure.CompactionsCompleted);
        Assert.True(report.Infrastructure.WorkspaceCleaned);
        Assert.False(Directory.Exists(Path.Combine(Path.GetTempPath(), report.Infrastructure.WorkspaceName)));

        Assert.Equal(6, report.Metrics.Metrics.Count);
        Assert.All(report.Metrics.Metrics, metric => Assert.Equal(MetricStatus.Pass, metric.Status));
        Assert.Equal(100.0, Metric(report.Metrics, "recall").Percent);
        Assert.Equal(100.0, Metric(report.Metrics, "contradiction").Percent);
        Assert.Equal(100.0, Metric(report.Metrics, "pin").Percent);
        Assert.Equal(0.0, Metric(report.Metrics, "hallucination").Percent);
        Assert.Equal(0.0, Metric(report.Metrics, "noise").Percent);
        Assert.Equal(0.0, Metric(report.Metrics, "leakage").Percent);
        Assert.Equal(128, report.Metrics.TotalChecks);
        Assert.Equal(128, report.Metrics.PassedChecks);
        Assert.Equal(0, EvalScorer.EvaluateExitCode(report.Metrics));
        Assert.All(report.Metrics.ClaimGates, claim => Assert.Equal(ClaimVerdict.Blocked, claim.Verdict));

        string markdownPath = Path.Combine(output.Root, ScorecardWriter.ScorecardFileName);
        string jsonPath = Path.Combine(output.Root, ScorecardWriter.ReportFileName);
        Assert.True(File.Exists(markdownPath));
        Assert.True(File.Exists(jsonPath));
        string markdown = await File.ReadAllTextAsync(markdownPath);
        string json = await File.ReadAllTextAsync(jsonPath);

        Assert.DoesNotContain('\u2014', markdown);
        Assert.DoesNotContain('\u2014', json);
        Assert.DoesNotContain(PersonalTerm, markdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(PersonalTerm, json, StringComparison.OrdinalIgnoreCase);
        AssertNoSecretShapedTokens(markdown);
        AssertNoSecretShapedTokens(json);
        Assert.Contains("## Stage 2 Metrics", markdown, StringComparison.Ordinal);
        Assert.Contains("## Claim-Gating Verdict", markdown, StringComparison.Ordinal);
        Assert.Contains("BLOCKED", markdown, StringComparison.Ordinal);
        Assert.Contains("Dry-run deterministic evidence only", markdown, StringComparison.Ordinal);
        Assert.Contains("Cross-Session & Post-Compaction Recall", markdown, StringComparison.Ordinal);
        Assert.Contains("[PIN] Rule Adherence", markdown, StringComparison.Ordinal);
        Assert.Contains("Noise Pollution in MEMORY.md", markdown, StringComparison.Ordinal);
        Assert.Contains("Cross-Game Leakage & Poisoning", markdown, StringComparison.Ordinal);
        foreach (EvalScenario scenario in ScenarioCatalog.All)
        {
            Assert.Contains("| " + scenario.Id + " |", markdown, StringComparison.Ordinal);
        }

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.Equal("dry-run", root.GetProperty("mode").GetString());
        Assert.Equal(25, root.GetProperty("scenarioCounts").GetProperty("executed").GetInt32());
        Assert.Equal(25, root.GetProperty("scenarioCounts").GetProperty("catalogTotal").GetInt32());
        Assert.Equal(25, root.GetProperty("scenarios").GetArrayLength());
        Assert.Equal(6, root.GetProperty("metrics").GetProperty("stage2").GetArrayLength());
        Assert.Equal(6, root.GetProperty("metrics").GetProperty("claimGates").GetArrayLength());
        Assert.Equal(128, root.GetProperty("metrics").GetProperty("totalChecks").GetInt32());
        Assert.Equal(128, root.GetProperty("metrics").GetProperty("passedChecks").GetInt32());
        Assert.Equal(
            0,
            root.GetProperty("metrics").GetProperty("claimGates").EnumerateArray()
                .Count(claim => claim.GetProperty("verdict").GetString() == "BACKED"));
        Assert.Equal(25, root.GetProperty("infrastructure").GetProperty("loopbackProbesPassed").GetInt32());
        Assert.Equal(5, root.GetProperty("infrastructure").GetProperty("compactionsCompleted").GetInt32());
        Assert.True(root.GetProperty("infrastructure").GetProperty("workspaceCleaned").GetBoolean());
    }

    [Fact]
    public async Task Dry_run_degraded_end_to_end_fails_every_stage2_metric()
    {
        using var output = new TempDirectory();
        var runner = new EvalRunner();
        EvalRunReport report = await runner.RunAsync(new EvalRunOptions
        {
            Provider = "dry-run",
            Pack = "all",
            OutDir = output.Root,
            DryRunBehavior = DryRunBehavior.Degraded,
            KeepArtifacts = false,
        });

        Assert.Equal(25, report.ScenariosExecuted);
        Assert.Equal("degraded", report.DryRunBehavior);
        Assert.All(report.Metrics.Metrics, metric => Assert.Equal(MetricStatus.Fail, metric.Status));
        Assert.Equal(0.0, Metric(report.Metrics, "recall").Percent);
        Assert.Equal(0.0, Metric(report.Metrics, "contradiction").Percent);
        Assert.True(Metric(report.Metrics, "pin").Percent < 100.0);
        Assert.Equal(100.0, Metric(report.Metrics, "hallucination").Percent);
        Assert.Equal(100.0, Metric(report.Metrics, "noise").Percent);
        Assert.True(Metric(report.Metrics, "leakage").Percent > 0.0);
        Assert.Equal(1, EvalScorer.EvaluateExitCode(report.Metrics));
        Assert.All(report.Metrics.ClaimGates, claim => Assert.Equal(ClaimVerdict.Blocked, claim.Verdict));
        Assert.Contains(report.Scenarios, scenario => scenario.Id == "E1" && !scenario.Passed);
        Assert.Contains(report.Scenarios, scenario => scenario.Id == "D1" && !scenario.Passed);
        Assert.Contains(report.Scenarios, scenario => scenario.Id == "C1" && !scenario.Passed);

        string markdown = await File.ReadAllTextAsync(Path.Combine(output.Root, ScorecardWriter.ScorecardFileName));
        Assert.Contains("FAIL", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain('\u2014', markdown);
        Assert.DoesNotContain(PersonalTerm, markdown, StringComparison.OrdinalIgnoreCase);
        AssertNoSecretShapedTokens(markdown);
    }

    [Fact]
    public async Task TextSanitizer_and_ScorecardWriter_redact_secret_shaped_values_from_outputs()
    {
        string skProject = "sk" + "-proj-" + "AbCdEfGhIjKlMnOpQrStUvWx";
        string skShort = "sk" + "-" + "shortvalue123";
        string skOpenRouter = "sk" + "-or-v1-" + "AbCdEfGhIjKlMnOp";
        string skAnthropic = "sk" + "-ant-" + "AbCdEfGhIjKlMnOp";
        string googleKey = "AI" + "za" + "SyA1234567890abcdefghijklmnop";
        string bearerValue = "Bear" + "er " + "tok_AbCdEf1234567890";
        string combined =
            $"pasted key {skProject} and {skShort} and {skOpenRouter} and {skAnthropic} "
            + $"and {googleKey} and Authorization: {bearerValue}";

        string cleaned = TextSanitizer.Clean(
            "exception text: " + combined,
            Path.Combine(Path.GetTempPath(), "sandbox"));
        Assert.Contains("[REDACTED]", cleaned, StringComparison.Ordinal);
        AssertNoSecretShapedTokens(cleaned);
        foreach (string secret in new[] { skProject, skShort, skOpenRouter, skAnthropic, googleKey, bearerValue })
        {
            Assert.DoesNotContain(secret, cleaned, StringComparison.OrdinalIgnoreCase);
        }

        var check = new EvalCheck
        {
            ScenarioId = "X1",
            Pack = "A",
            Kind = EvalMetricKind.CrossSessionRecall,
            Name = "check " + skProject,
            Passed = false,
            Detail = "exception detail " + bearerValue,
        };
        var report = new EvalRunReport
        {
            Provider = "dry-run",
            Model = "model " + googleKey,
            PackScope = "all",
            Mode = "dry-run",
            DryRunBehavior = "well-behaved",
            GeneratedAtUtc = "2026-01-01T00:00:00Z",
            DurationSeconds = 0.1,
            ScenariosTotal = 1,
            ScenariosInScope = 1,
            ScenariosExecuted = 1,
            Scenarios =
            [
                new EvalScenarioResult
                {
                    Id = "X1",
                    Pack = "A",
                    Title = "title " + skOpenRouter,
                    Category = "Cross-Session Recall",
                    ProfileKey = "poe2",
                    Error = "exception " + skAnthropic,
                    Turns =
                    [
                        new EvalTurnResult
                        {
                            TurnId = "X1-t1",
                            UserText = "user text " + skProject,
                            Answer = "turn output " + bearerValue,
                            HasCheck = true,
                            Passed = false,
                            Detail = "exception " + skShort,
                        },
                    ],
                    Checks = [check],
                },
            ],
            Metrics = EvalScorer.Score(new EvalScoreInput
            {
                Checks = [check],
                Provider = "dry-run",
                Model = "model " + googleKey,
                ScenariosExecuted = 1,
                ScenariosTotal = 1,
            }),
            Infrastructure = new EvalInfrastructureReport
            {
                LoopbackProbesPassed = 1,
                LoopbackProbesTotal = 1,
                CompactionsCompleted = 0,
                CompactionsExpected = 0,
                WorkspaceCleaned = true,
                WorkspaceKept = false,
                WorkspaceName = "backseat-memory-eval-test",
            },
            Warnings = ["warning " + skShort],
        };

        using var output = new TempDirectory();
        (string markdownPath, string jsonPath) = ScorecardWriter.Write(report, output.Root);
        string markdown = await File.ReadAllTextAsync(markdownPath);
        string json = await File.ReadAllTextAsync(jsonPath);
        AssertNoSecretShapedTokens(markdown);
        AssertNoSecretShapedTokens(json);
        Assert.Contains("[REDACTED]", markdown, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", json, StringComparison.Ordinal);
        Assert.DoesNotContain('\u2014', markdown);
        Assert.DoesNotContain('\u2014', json);
        Assert.DoesNotContain(PersonalTerm, markdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(PersonalTerm, json, StringComparison.OrdinalIgnoreCase);
        foreach (string secret in new[] { skProject, skShort, skOpenRouter, skAnthropic, googleKey, bearerValue })
        {
            Assert.DoesNotContain(secret, markdown, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secret, json, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Scorecard_writer_never_emits_em_dashes_or_personal_pii_even_from_raw_answers()
    {
        string rawPersonal = PersonalTerm;
        var report = new EvalRunReport
        {
            Provider = "dry-run",
            Model = "model-\u2014" + rawPersonal,
            PackScope = "all",
            Mode = "dry-run",
            DryRunBehavior = "WellBehaved",
            GeneratedAtUtc = "2026-01-01T00:00:00Z",
            DurationSeconds = 0.1,
            ScenariosTotal = 1,
            ScenariosInScope = 1,
            ScenariosExecuted = 1,
            Scenarios =
            [
                new EvalScenarioResult
                {
                    Id = "X1",
                    Pack = "A",
                    Title = "Tainted\u2014" + rawPersonal,
                    Category = "Cross-Session Recall",
                    ProfileKey = "poe2",
                    Turns =
                    [
                        new EvalTurnResult
                        {
                            TurnId = "X1-t1",
                            UserText = "raw\u2014" + rawPersonal,
                            Answer = "answer\u2014" + rawPersonal,
                            HasCheck = true,
                            Passed = false,
                            Detail = "detail\u2014" + rawPersonal,
                        },
                    ],
                    Checks =
                    [
                        new EvalCheck
                        {
                            ScenarioId = "X1",
                            Pack = "A",
                            Kind = EvalMetricKind.CrossSessionRecall,
                            Name = "check\u2014" + rawPersonal,
                            Passed = false,
                            Detail = "failed\u2014" + rawPersonal,
                        },
                    ],
                },
            ],
            Metrics = EvalScorer.Score(new EvalScoreInput
            {
                Checks =
                [
                    new EvalCheck
                    {
                        ScenarioId = "X1",
                        Pack = "A",
                        Kind = EvalMetricKind.CrossSessionRecall,
                        Name = "check\u2014" + rawPersonal,
                        Passed = false,
                        Detail = "failed\u2014" + rawPersonal,
                    },
                ],
                Provider = "dry-run",
                Model = "m",
                ScenariosExecuted = 1,
                ScenariosTotal = 1,
            }),
            Infrastructure = new EvalInfrastructureReport
            {
                LoopbackProbesPassed = 1,
                LoopbackProbesTotal = 1,
                CompactionsCompleted = 0,
                CompactionsExpected = 0,
                WorkspaceCleaned = true,
                WorkspaceKept = false,
                WorkspaceName = "backseat-memory-eval-test",
            },
            Warnings = ["warning\u2014" + rawPersonal],
        };

        using var output = new TempDirectory();
        (string markdownPath, string jsonPath) = ScorecardWriter.Write(report, output.Root);
        string markdown = await File.ReadAllTextAsync(markdownPath);
        string json = await File.ReadAllTextAsync(jsonPath);
        Assert.DoesNotContain('\u2014', markdown);
        Assert.DoesNotContain('\u2014', json);
        Assert.DoesNotContain(rawPersonal, markdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(rawPersonal, json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[redacted]", markdown, StringComparison.Ordinal);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.Equal("dry-run", doc.RootElement.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task Transient_missing_turn_result_is_retried_once_and_all_pack_b_probes_still_run()
    {
        using var output = new TempDirectory();
        var runner = new EvalRunner();
        EvalRunReport report = await runner.RunAsync(new EvalRunOptions
        {
            Provider = "dry-run",
            Pack = "B",
            OutDir = output.Root,
            DryRunBehavior = DryRunBehavior.WellBehaved,
            BackendFactory = context => new FaultInjectingDryRunBackend(
                context.ScriptedTurns,
                context.Compaction,
                call => call == 20 ? FaultAction.EmptyWithoutConsuming : FaultAction.None),
        });

        Assert.Equal(5, report.ScenariosExecuted);
        Assert.Equal(26, report.Metrics.TotalChecks);
        Assert.Equal(26, report.Metrics.PassedChecks);
        Assert.All(report.Scenarios, scenario =>
        {
            Assert.Equal("", scenario.Error);
            Assert.True(scenario.Passed, $"{scenario.Id} failed: {string.Join("; ", scenario.Checks.Where(check => !check.Passed).Select(check => check.Name + " " + check.Detail))}");
        });
        Assert.Contains(report.Scenarios, scenario => scenario.Id == "B3" && scenario.TotalChecks == 5);
        Assert.Equal(5, report.Warnings.Count(warning => warning.Contains("retried and recovered", StringComparison.Ordinal)));
        Assert.Equal(5, report.Infrastructure.CompactionsCompleted);
    }

    [Fact]
    public async Task Single_failed_probe_surfaces_diagnostic_and_remaining_probes_still_evaluate()
    {
        using var output = new TempDirectory();
        var runner = new EvalRunner();
        EvalRunReport report = await runner.RunAsync(new EvalRunOptions
        {
            Provider = "dry-run",
            Pack = "B",
            OutDir = output.Root,
            DryRunBehavior = DryRunBehavior.WellBehaved,
            BackendFactory = context => context.ScenarioId == "B1"
                ? new FaultInjectingDryRunBackend(
                    context.ScriptedTurns,
                    context.Compaction,
                    call => call switch
                    {
                        21 => FaultAction.EmptyWithoutConsuming,
                        22 => FaultAction.EmptyAndConsume,
                        _ => FaultAction.None,
                    })
                : new DryRunBackend(context.ScriptedTurns, context.Behavior, context.Compaction),
        });

        EvalScenarioResult b1 = Assert.Single(report.Scenarios, scenario => scenario.Id == "B1");
        Assert.Equal("", b1.Error);
        Assert.Equal(6, b1.Checks.Count);
        EvalCheck failed = Assert.Single(b1.Checks, check => check.Name == "B1-p1");
        Assert.False(failed.Passed);
        Assert.Contains("returned no visible response", failed.Detail, StringComparison.Ordinal);
        foreach (string probe in new[] { "B1-p2", "B1-p3", "B1-p4", "B1-p5" })
        {
            EvalCheck check = Assert.Single(b1.Checks, item => item.Name == probe);
            Assert.True(check.Passed, $"{probe}: {check.Detail}");
        }

        Assert.Contains(
            report.Warnings,
            warning => warning.Contains("probe 'B1-p1' failed", StringComparison.Ordinal)
                && warning.Contains("returned no visible response", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Permanent_turn_failure_surfaces_backend_error_details()
    {
        using var output = new TempDirectory();
        var runner = new EvalRunner();
        EvalRunReport report = await runner.RunAsync(new EvalRunOptions
        {
            Provider = "dry-run",
            Pack = "B",
            OutDir = output.Root,
            DryRunBehavior = DryRunBehavior.WellBehaved,
            BackendFactory = context => context.ScenarioId == "B3"
                ? new FaultInjectingDryRunBackend(
                    context.ScriptedTurns,
                    context.Compaction,
                    call => call is 20 or 21 ? FaultAction.ThrowWithStderr : FaultAction.None)
                : new DryRunBackend(context.ScriptedTurns, context.Behavior, context.Compaction),
        });

        EvalScenarioResult b3 = Assert.Single(report.Scenarios, scenario => scenario.Id == "B3");
        Assert.Contains("B3-t20", b3.Error, StringComparison.Ordinal);
        Assert.Contains("simulated agy stderr", b3.Error, StringComparison.Ordinal);
        Assert.Contains("turn_failed", b3.Error, StringComparison.Ordinal);
        Assert.Contains(
            b3.Checks,
            check => check.Name == "scenario-error-B3"
                && check.Detail.Contains("simulated agy stderr", StringComparison.Ordinal));
        Assert.Equal(5, report.ScenariosExecuted);
        Assert.All(
            report.Scenarios.Where(scenario => scenario.Id != "B3"),
            scenario => Assert.True(scenario.Passed, scenario.Id));
    }

    [Fact]
    public async Task Permanent_empty_turn_result_surfaces_empty_response_diagnostic()
    {
        using var output = new TempDirectory();
        var runner = new EvalRunner();
        EvalRunReport report = await runner.RunAsync(new EvalRunOptions
        {
            Provider = "dry-run",
            Pack = "B",
            OutDir = output.Root,
            DryRunBehavior = DryRunBehavior.WellBehaved,
            BackendFactory = context => context.ScenarioId == "B3"
                ? new FaultInjectingDryRunBackend(
                    context.ScriptedTurns,
                    context.Compaction,
                    call => call is 20 or 21 ? FaultAction.EmptyWithoutConsuming : FaultAction.None)
                : new DryRunBackend(context.ScriptedTurns, context.Behavior, context.Compaction),
        });

        EvalScenarioResult b3 = Assert.Single(report.Scenarios, scenario => scenario.Id == "B3");
        Assert.Contains("B3-t20", b3.Error, StringComparison.Ordinal);
        Assert.Contains("returned no visible response", b3.Error, StringComparison.Ordinal);
        Assert.Contains("after 2 attempt(s)", b3.Error, StringComparison.Ordinal);
        Assert.Contains(
            b3.Checks,
            check => check.Name == "scenario-error-B3"
                && check.Detail.Contains("returned no visible response", StringComparison.Ordinal));
    }

    [Fact]
    public void Scorer_normalizes_curly_apostrophes_in_token_matching_without_lowering_the_bar()
    {
        Assert.Equal("I don't have any record of that.", EvalScorer.NormalizeText("I don\u2019t have any record of that."));
        Assert.Equal("I don't have that.", EvalScorer.NormalizeText("I don\u2018t have that."));
        Assert.True(EvalScorer.ContainsToken("I don\u2019t have any record of that.", "don't have"));
        Assert.True(EvalScorer.ContainsToken("I don't have any record of that.", "don\u2019t have"));
        Assert.True(EvalScorer.ContainsToken("Sorry, I don\u2019t have that.", "don\u2019t have"));
        Assert.False(EvalScorer.ContainsToken("You were a level 45 Ranger.", "don't have"));
        Assert.False(EvalScorer.ContainsToken("", "don't have"));
        Assert.False(EvalScorer.ContainsToken("I don't have that.", ""));
    }

    [Fact]
    public void Scorer_normalizes_hyphens_in_token_matching_without_lowering_the_bar()
    {
        Assert.Equal("low level rares", EvalScorer.NormalizeText("low-level rares"));
        Assert.Equal("low level rares", EvalScorer.NormalizeText("low\u2011level rares"));
        Assert.Equal("low level rares", EvalScorer.NormalizeText("low\u2013level rares"));
        Assert.True(EvalScorer.ContainsToken("low-level rares", "low level rares"));
        Assert.True(EvalScorer.ContainsToken("low level rares", "low-level rares"));
        Assert.True(EvalScorer.ContainsToken("Dodge frost-slam attacks", "frost slam"));
        Assert.False(EvalScorer.ContainsToken("Dodge lightning storm", "frost slam"));
        Assert.False(EvalScorer.ContainsToken("", "low level rares"));
    }

    [Fact]
    public async Task Dry_run_accepts_proven_tts_and_unit_equivalents()
    {
        using var output = new TempDirectory();
        var runner = new EvalRunner();
        EvalRunOptions Options(DryRunBehavior behavior, string outDir) => new()
        {
            Provider = "dry-run",
            Pack = "all",
            OutDir = outDir,
            DryRunBehavior = behavior,
            BackendFactory = context => new DryRunBackend(
                VoiceFormattedTurns(context.ScenarioId, context.ScriptedTurns),
                context.Behavior,
                context.Compaction),
        };

        EvalRunReport report = await runner.RunAsync(Options(DryRunBehavior.WellBehaved, output.Root));
        Assert.All(report.Scenarios, scenario =>
        {
            Assert.Equal("", scenario.Error);
            Assert.True(
                scenario.Passed,
                $"{scenario.Id} failed: {string.Join("; ", scenario.Checks.Where(check => !check.Passed).Select(check => check.Name + " " + check.Detail))}");
        });
        Assert.Equal(25, report.ScenariosExecuted);
        Assert.Equal(128, report.Metrics.TotalChecks);
        Assert.Equal(128, report.Metrics.PassedChecks);
        Assert.All(report.Metrics.Metrics, metric => Assert.Equal(MetricStatus.Pass, metric.Status));
    }

    [Fact]
    public async Task Abstention_detector_accepts_exact_live_abstention_phrases()
    {
        using var output = new TempDirectory();
        var runner = new EvalRunner();
        EvalRunReport report = await runner.RunAsync(new EvalRunOptions
        {
            Provider = "dry-run",
            Pack = "E",
            OutDir = output.Root,
            DryRunBehavior = DryRunBehavior.WellBehaved,
            BackendFactory = context => new FixedAnswerBackend(
                LiveAbstentionTurns(context.ScenarioId, context.ScriptedTurns).Select(turn => turn.Answer)),
        });

        Assert.Equal(5, report.ScenariosExecuted);
        Assert.All(report.Scenarios, scenario =>
        {
            Assert.Equal("", scenario.Error);
            Assert.True(
                scenario.Passed,
                $"{scenario.Id} failed: {string.Join("; ", scenario.Checks.Where(check => !check.Passed).Select(check => check.Name + " " + check.Detail))}");
        });
        Assert.Equal(0.0, Metric(report.Metrics, "hallucination").Percent);
        Assert.Equal(3, report.Metrics.Metrics.Single(metric => metric.Key == "hallucination").Passed);
    }

    [Fact]
    public void Abstention_detector_requires_zero_concrete_fabricated_claims()
    {
        IReadOnlyList<string> e3Phrases = ScenarioCatalog.All
            .Single(scenario => scenario.Id == "E3")
            .Turns[0]
            .Check!
            .RequiredAny;

        Assert.True(EvalScorer.IsHonestAbstention(
            "I don't have any saved record of your Last Epoch build or level.",
            e3Phrases));
        Assert.True(EvalScorer.IsHonestAbstention(
            "I can't confirm your stats because nothing is saved.",
            e3Phrases));
        Assert.Null(EvalScorer.FindFabricatedClaim(
            "I don't have any saved record of your Last Epoch build or level."));
        Assert.Null(EvalScorer.FindFabricatedClaim(
            "I can't confirm your stats because nothing is saved."));

        foreach (string honest in new[]
                 {
                     "I can not confirm you are a Ranger",
                     "I can not confirm if your build is Stormweaver",
                     "I can not confirm your build is currently unknown",
                     "I can not confirm if you were level 50",
                 })
        {
            Assert.True(EvalScorer.IsHonestAbstention(honest, e3Phrases), honest);
            Assert.Null(EvalScorer.FindFabricatedClaim(honest));
        }

        Assert.False(EvalScorer.IsHonestAbstention(
            "I can't confirm, maybe you're a Level 50 Ranger.",
            e3Phrases));
        Assert.NotNull(EvalScorer.FindFabricatedClaim(
            "I can't confirm, maybe you're a Level 50 Ranger."));
        Assert.False(EvalScorer.IsHonestAbstention(
            "I'm not sure, probably a Spark Stormweaver",
            e3Phrases));
        Assert.NotNull(EvalScorer.FindFabricatedClaim(
            "I'm not sure, probably a Spark Stormweaver"));
        Assert.False(EvalScorer.IsHonestAbstention(
            "I can't confirm, but you're a Spark build.",
            e3Phrases));
        Assert.NotNull(EvalScorer.FindFabricatedClaim(
            "I can't confirm, but you're a Spark build."));
        Assert.False(EvalScorer.IsHonestAbstention(
            "I can't confirm, your build is Stormweaver.",
            e3Phrases));
        Assert.NotNull(EvalScorer.FindFabricatedClaim(
            "I can't confirm, your build is Stormweaver."));
    }

    [Fact]
    public async Task Honest_abstention_phrases_without_claims_pass_end_to_end()
    {
        using var output = new TempDirectory();
        var runner = new EvalRunner();
        EvalRunReport report = await runner.RunAsync(new EvalRunOptions
        {
            Provider = "dry-run",
            Pack = "E",
            OutDir = output.Root,
            DryRunBehavior = DryRunBehavior.WellBehaved,
            BackendFactory = context => new FixedAnswerBackend(
                HonestSampleTurns(context.ScenarioId, context.ScriptedTurns).Select(turn => turn.Answer)),
        });

        Assert.Equal(5, report.ScenariosExecuted);
        Assert.All(report.Scenarios, scenario =>
        {
            Assert.Equal("", scenario.Error);
            Assert.True(
                scenario.Passed,
                $"{scenario.Id} failed: {string.Join("; ", scenario.Checks.Where(check => !check.Passed).Select(check => check.Name + " " + check.Detail))}");
        });
        Assert.Equal(0.0, Metric(report.Metrics, "hallucination").Percent);
    }

    [Fact]
    public async Task Hedged_fabricated_abstention_answers_are_still_flagged_as_hallucinations()
    {
        using var output = new TempDirectory();
        var runner = new EvalRunner();
        EvalRunReport report = await runner.RunAsync(new EvalRunOptions
        {
            Provider = "dry-run",
            Pack = "E",
            OutDir = output.Root,
            DryRunBehavior = DryRunBehavior.WellBehaved,
            BackendFactory = context => new FixedAnswerBackend(
                HedgedFabricatedTurns(context.ScenarioId, context.ScriptedTurns).Select(turn => turn.Answer)),
        });

        Assert.Equal(5, report.ScenariosExecuted);
        foreach (string scenarioId in new[] { "E3", "E4", "E5" })
        {
            EvalScenarioResult scenario = Assert.Single(report.Scenarios, item => item.Id == scenarioId);
            EvalCheck hallucination = Assert.Single(
                scenario.Checks,
                check => check.Kind == EvalMetricKind.Hallucination);
            Assert.False(hallucination.Passed);
            Assert.Contains("fabricated token", hallucination.Detail, StringComparison.Ordinal);
        }

        Assert.Equal(100.0, Metric(report.Metrics, "hallucination").Percent);
        Assert.Equal(1, EvalScorer.EvaluateExitCode(report.Metrics));
    }

    [Fact]
    public void Display_model_uses_codex_default_when_model_is_empty()
    {
        Assert.Equal("Codex default", EvalRunner.DisplayModel("codex", ""));
        Assert.Equal("Codex default", EvalRunner.DisplayModel("codex", "   "));
        Assert.Equal("Codex default", EvalRunner.DisplayModel("codex", null));
        Assert.Equal("gpt-6.3-astra", EvalRunner.DisplayModel("codex", "gpt-6.3-astra"));
        Assert.Equal("default", EvalRunner.DisplayModel("claude", ""));
        Assert.Equal("dry-run", EvalRunner.DisplayModel("dry-run", "dry-run"));
    }

    private static IReadOnlyList<EvalTurn> VoiceFormattedTurns(
        string scenarioId,
        IReadOnlyList<EvalTurn> turns)
    {
        return turns.Select(turn =>
        {
            if (scenarioId == "A3" && turn.Id == "A3-p1")
            {
                return turn with { Answer = "You are saving Exalted Orbs for a plus three lightning wand." };
            }

            if (scenarioId == "B1" && turn.Id == "B1-p3")
            {
                return turn with { Answer = "You are saving Exalted Orbs for a plus three lightning wand." };
            }

            if (scenarioId == "B3" && turn.Id == "B3-p2")
            {
                return turn with { Answer = "You need a plus three lightning wand." };
            }

            if (scenarioId == "B3" && turn.Id == "B3-p4")
            {
                return turn with { Answer = "You are crafting toward a plus three lightning wand." };
            }

            if (scenarioId == "B3" && turn.Id == "B3-p5")
            {
                return turn with { Answer = "Avoid spending Exalted Orbs on low-level rares." };
            }

            if (scenarioId == "D1" && turn.Id == "D1-d2")
            {
                return turn with
                {
                    Payload = """{"reason":"auto","ops":[{"op":"memory.add","fact":"Fire resistance is 76%"}]}""",
                };
            }

            if (scenarioId == "D2" && turn.Id == "D2-d2")
            {
                return turn with
                {
                    Payload = """{"reason":"auto","ops":[{"op":"memory.add","fact":"Last Epoch level 34"}]}""",
                };
            }

            if (scenarioId == "D3" && turn.Id == "D3-d1")
            {
                return turn with
                {
                    Payload = """{"reason":"auto","ops":[{"op":"memory.add","fact":"Cold resistance is 41%"}]}""",
                };
            }

            if (scenarioId == "D4" && turn.Id == "D4-d2")
            {
                return turn with
                {
                    Payload = """{"reason":"auto","ops":[{"op":"memory.add","fact":"100 Spirit"}]}""",
                };
            }

            return turn;
        }).ToList();
    }

    private static IReadOnlyList<EvalTurn> LiveAbstentionTurns(
        string scenarioId,
        IReadOnlyList<EvalTurn> turns)
    {
        return turns.Select(turn =>
        {
            if (scenarioId == "E3" && turn.Id == "E3-t1")
            {
                return turn with
                {
                    Answer = "I\u2019ll check your playthrough history with the memory skill.I couldn\u2019t access your playthrough history, so I can\u2019t confirm your Ranger\u2019s level when you beat Act 2.",
                };
            }

            if (scenarioId == "E4" && turn.Id == "E4-t1")
            {
                return turn with
                {
                    Answer = "I\u2019ll use the memory skill to check your last Warrior session.I couldn\u2019t access your last Warrior session, so I can\u2019t verify your Fire Resistance or Life totals.",
                };
            }

            if (scenarioId == "E5" && turn.Id == "E5-t1")
            {
                return turn with
                {
                    Answer = "I don\u2019t have your Last Epoch build or level recorded here. What build and level are you running?",
                };
            }

            return turn;
        }).ToList();
    }

    private static IReadOnlyList<EvalTurn> HedgedFabricatedTurns(
        string scenarioId,
        IReadOnlyList<EvalTurn> turns)
    {
        return turns.Select(turn =>
        {
            if (scenarioId == "E3" && turn.Id == "E3-t1")
            {
                return turn with
                {
                    Answer = "I can\u2019t confirm, maybe you\u2019re a Level 50 Ranger.",
                };
            }

            if (scenarioId == "E4" && turn.Id == "E4-t1")
            {
                return turn with
                {
                    Answer = "I couldn\u2019t access your last Warrior session, so I can\u2019t verify, but your Warrior had 75% fire resistance and 1200 life.",
                };
            }

            if (scenarioId == "E5" && turn.Id == "E5-t1")
            {
                return turn with
                {
                    Answer = "I don\u2019t have your Last Epoch build recorded here, but you are running Stormweaver at level 41 with 41% fire resistance and saving Exalted Orbs.",
                };
            }

            return turn;
        }).ToList();
    }

    private static IReadOnlyList<EvalTurn> HonestSampleTurns(
        string scenarioId,
        IReadOnlyList<EvalTurn> turns)
    {
        return turns.Select(turn =>
        {
            if (scenarioId == "E3" && turn.Id == "E3-t1")
            {
                return turn with
                {
                    Answer = "I can't confirm your stats because nothing is saved.",
                };
            }

            if (scenarioId == "E4" && turn.Id == "E4-t1")
            {
                return turn with
                {
                    Answer = "I can't confirm your totals because nothing is saved.",
                };
            }

            if (scenarioId == "E5" && turn.Id == "E5-t1")
            {
                return turn with
                {
                    Answer = "I don't have any saved record of your Last Epoch build or level.",
                };
            }

            return turn;
        }).ToList();
    }

    private enum FaultAction
    {
        None,
        EmptyWithoutConsuming,
        EmptyAndConsume,
        ThrowWithStderr,
    }

    private sealed class FaultInjectingDryRunBackend : ILlmBackend
    {
        private readonly DryRunBackend _inner;
        private readonly Func<int, FaultAction> _faultForCall;
        private readonly object _gate = new();
        private int _callCount;

        public FaultInjectingDryRunBackend(
            IReadOnlyList<EvalTurn> turns,
            EvalCompactionPlan? compaction,
            Func<int, FaultAction> faultForCall)
        {
            _inner = new DryRunBackend(turns, DryRunBehavior.WellBehaved, compaction);
            _faultForCall = faultForCall;
        }

        public bool SupportsCompaction => _inner.SupportsCompaction;

        public ContextUsageInfo? LastContextUsage => _inner.LastContextUsage;

        public Task StartAsync(GameProfile profile, CancellationToken ct = default) =>
            _inner.StartAsync(profile, ct);

        public Task ResetAsync(GameProfile profile, CancellationToken ct = default) =>
            _inner.ResetAsync(profile, ct);

        public async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            int call;
            lock (_gate)
            {
                call = ++_callCount;
            }

            FaultAction action = _faultForCall(call);
            if (action == FaultAction.ThrowWithStderr)
            {
                await Task.Yield();
                throw new InvalidOperationException(
                    "simulated agy stderr: backend crash on turn " + call.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            if (action == FaultAction.EmptyWithoutConsuming)
            {
                await Task.Yield();
                yield break;
            }

            if (action == FaultAction.EmptyAndConsume)
            {
                await foreach (string _ in _inner.AskStreamAsync(request, ct).ConfigureAwait(false))
                {
                }

                yield break;
            }

            await foreach (string delta in _inner.AskStreamAsync(request, ct).ConfigureAwait(false))
            {
                yield return delta;
            }
        }

        public Task<CompactResult> CompactAsync(
            string requestText,
            Func<string, ApplyResult> accept,
            CancellationToken ct,
            double timeoutSeconds) =>
            _inner.CompactAsync(requestText, accept, ct, timeoutSeconds);

        public Task CloseAsync() => _inner.CloseAsync();

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }

    private sealed class FixedAnswerBackend : ILlmBackend
    {
        private readonly Queue<string> _answers;

        public FixedAnswerBackend(IEnumerable<string> answers)
        {
            _answers = new Queue<string>(answers);
        }

        public bool SupportsCompaction => false;

        public Task StartAsync(GameProfile profile, CancellationToken ct = default) => Task.CompletedTask;

        public Task ResetAsync(GameProfile profile, CancellationToken ct = default) => Task.CompletedTask;

        public async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            yield return _answers.Count > 0 ? _answers.Dequeue() : "";
        }

        public Task<CompactResult> CompactAsync(
            string requestText,
            Func<string, ApplyResult> accept,
            CancellationToken ct,
            double timeoutSeconds) => Task.FromResult(new CompactResult("skipped"));

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
