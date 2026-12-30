using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Backseat.Core.Audio;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;
using Backseat.Core.Rpc;
using Backseat.Core.Security;
using Backseat.Core.Sessions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.MemoryEval;

public sealed class EvalRunOptions
{
    public string Provider { get; init; } = "dry-run";

    public string Model { get; init; } = "";

    public string BaseUrl { get; init; } = "";

    public string ApiKeyEnv { get; init; } = "";

    public string Pack { get; init; } = "all";

    public string OutDir { get; init; } = "";

    public string? MemCliPath { get; init; }

    public bool KeepArtifacts { get; init; }

    public DryRunBehavior DryRunBehavior { get; init; } = DryRunBehavior.WellBehaved;

    public int TurnTimeoutSeconds { get; init; } = 90;

    /// <summary>
    /// Optional deterministic backend seam used by regression tests. CLI runs
    /// leave this null and use the provider-selected backend.
    /// </summary>
    public Func<EvalBackendContext, ILlmBackend>? BackendFactory { get; init; }
}

public sealed record EvalBackendContext(
    string ScenarioId,
    AppConfig Config,
    MemoryService Memory,
    IReadOnlyList<EvalTurn> ScriptedTurns,
    EvalCompactionPlan? Compaction,
    DryRunBehavior Behavior);

public sealed record EvalTurnResult
{
    public required string TurnId { get; init; }

    public required string UserText { get; init; }

    public string Answer { get; init; } = "";

    public bool HasCheck { get; init; }

    public bool? Passed { get; init; }

    public string Detail { get; init; } = "";
}

public sealed record EvalScenarioResult
{
    public required string Id { get; init; }

    public required string Pack { get; init; }

    public required string Title { get; init; }

    public required string Category { get; init; }

    public required string ProfileKey { get; init; }

    public IReadOnlyList<EvalTurnResult> Turns { get; init; } = [];

    public IReadOnlyList<EvalCheck> Checks { get; init; } = [];

    public string Error { get; init; } = "";

    public bool Passed => Error.Length == 0 && Checks.Count > 0 && Checks.All(check => check.Passed);

    public int PassedChecks => Checks.Count(check => check.Passed);

    public int TotalChecks => Checks.Count;
}

public sealed record EvalInfrastructureReport
{
    public int LoopbackProbesPassed { get; init; }

    public int LoopbackProbesTotal { get; init; }

    public int CompactionsCompleted { get; init; }

    public int CompactionsExpected { get; init; }

    public bool WorkspaceCleaned { get; init; }

    public bool WorkspaceKept { get; init; }

    public string WorkspaceName { get; init; } = "";
}

public sealed record EvalRunReport
{
    public required string Provider { get; init; }

    public required string Model { get; init; }

    public required string PackScope { get; init; }

    public required string Mode { get; init; }

    public string DryRunBehavior { get; init; } = "";

    public required string GeneratedAtUtc { get; init; }

    public required double DurationSeconds { get; init; }

    public required int ScenariosTotal { get; init; }

    public required int ScenariosInScope { get; init; }

    public required int ScenariosExecuted { get; init; }

    public required IReadOnlyList<EvalScenarioResult> Scenarios { get; init; }

    public required EvalMetricsReport Metrics { get; init; }

    public required EvalInfrastructureReport Infrastructure { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// Runs the 25-scenario benchmark inside a brand-new isolated temp sandbox wiring
/// real MemoryService, CopilotOrchestrator, SQLite FTS5 recall, CompactionController,
/// and LoopbackHttpServer. It never touches real profiles/config/SOUL files.
/// </summary>
public sealed class EvalRunner
{
    public const string DryRunProvider = "dry-run";

    private static readonly string[] RealProviders = ["codex", "claude", "agy", "openai-compatible"];

    public async Task<EvalRunReport> RunAsync(EvalRunOptions? options = null, CancellationToken ct = default)
    {
        options ??= new EvalRunOptions();
        Stopwatch stopwatch = Stopwatch.StartNew();
        string provider = NormalizeProvider(options.Provider);
        if (!ScenarioCatalog.IsValidPackSelection(options.Pack))
        {
            throw new ArgumentException(
                $"Unknown pack '{options.Pack}'. Valid values: A, B, C, D, E, all.",
                nameof(options));
        }

        int timeoutSeconds = options.TurnTimeoutSeconds <= 0 ? 90 : options.TurnTimeoutSeconds;
        string providerKey = provider == "openai-compatible"
            ? LlmProviderCatalog.OpenAi
            : provider;
        string model = ResolveModel(provider, options.Model);
        string modelDisplay = DisplayModel(provider, model);
        string baseUrl = "";
        string apiKey = "";
        if (provider == "openai-compatible")
        {
            baseUrl = options.BaseUrl.Trim();
            if (baseUrl.Length > 0)
            {
                baseUrl = ConfigValidator.ValidateApiBaseUrlValue(baseUrl);
            }

            string envName = string.IsNullOrWhiteSpace(options.ApiKeyEnv)
                ? "OPENAI_API_KEY"
                : options.ApiKeyEnv.Trim();
            apiKey = (Environment.GetEnvironmentVariable(envName) ?? string.Empty).Trim();
            if (apiKey.Length == 0)
            {
                throw new InvalidOperationException(
                    $"Provider openai-compatible requires an API key in environment variable '{envName}'.");
            }
        }

        IReadOnlyList<EvalScenario> selected = ScenarioCatalog.Select(options.Pack);
        string runId = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
            + "-"
            + Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant();
        string workspaceName = "backseat-memory-eval-" + runId;
        string runRoot = Path.Combine(Path.GetTempPath(), workspaceName);
        Directory.CreateDirectory(runRoot);
        string memCliPath = "";

        var results = new List<EvalScenarioResult>(selected.Count);
        var checks = new List<EvalCheck>();
        var warnings = new List<string>();
        int loopbackPassed = 0;
        int loopbackTotal = 0;
        int compactionsCompleted = 0;
        int compactionsExpected = 0;

        try
        {
            (string Path, bool IsStub) memCliResolution = ResolveMemCliPath(options, runRoot);
            memCliPath = memCliResolution.Path;
            if (memCliResolution.IsStub)
            {
                warnings.Add(
                    "Backseat.MemCli was not found; the staged backseat-mem shim is a stub. "
                    + "Build Backseat.MemCli or pass --mem-cli so live CLI runs keep memory tools.");
            }

            foreach (EvalScenario scenario in selected)
            {
                ct.ThrowIfCancellationRequested();
                ScenarioRunResult runResult = await RunScenarioAsync(
                        scenario,
                        options,
                        provider,
                        providerKey,
                        model,
                        baseUrl,
                        apiKey,
                        memCliPath,
                        runRoot,
                        timeoutSeconds,
                        ct)
                    .ConfigureAwait(false);
                results.Add(runResult.Result);
                checks.AddRange(runResult.Result.Checks);
                warnings.AddRange(runResult.Warnings);
                loopbackTotal++;
                if (runResult.LoopbackProbePassed)
                {
                    loopbackPassed++;
                }

                if (runResult.CompactionExpected)
                {
                    compactionsExpected++;
                    if (runResult.CompactionCompleted)
                    {
                        compactionsCompleted++;
                    }
                }
            }
        }
        finally
        {
            if (!options.KeepArtifacts)
            {
                TryDeleteDirectory(runRoot);
            }
        }

        bool cleaned = !options.KeepArtifacts && !Directory.Exists(runRoot);
        if (!options.KeepArtifacts && !cleaned)
        {
            warnings.Add("One or more temp sandbox files could not be removed automatically.");
        }

        stopwatch.Stop();
        EvalMetricsReport metrics = EvalScorer.Score(new EvalScoreInput
        {
            Checks = checks,
            Provider = provider,
            Model = modelDisplay,
            ScenariosExecuted = results.Count,
            ScenariosTotal = ScenarioCatalog.TotalScenarioCount,
        });

        var report = new EvalRunReport
        {
            Provider = provider,
            Model = modelDisplay,
            PackScope = options.Pack,
            Mode = provider == DryRunProvider ? "dry-run" : "live",
            DryRunBehavior = provider == DryRunProvider
                ? options.DryRunBehavior == DryRunBehavior.WellBehaved ? "well-behaved" : "degraded"
                : "",
            GeneratedAtUtc = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            DurationSeconds = Math.Round(stopwatch.Elapsed.TotalSeconds, 2, MidpointRounding.AwayFromZero),
            ScenariosTotal = ScenarioCatalog.TotalScenarioCount,
            ScenariosInScope = selected.Count,
            ScenariosExecuted = results.Count,
            Scenarios = results,
            Metrics = metrics,
            Infrastructure = new EvalInfrastructureReport
            {
                LoopbackProbesPassed = loopbackPassed,
                LoopbackProbesTotal = loopbackTotal,
                CompactionsCompleted = compactionsCompleted,
                CompactionsExpected = compactionsExpected,
                WorkspaceCleaned = cleaned,
                WorkspaceKept = options.KeepArtifacts,
                WorkspaceName = workspaceName,
            },
            Warnings = warnings,
        };
        if (!string.IsNullOrWhiteSpace(options.OutDir))
        {
            ScorecardWriter.Write(report, options.OutDir);
        }

        return report;
    }

    private static string NormalizeProvider(string? raw)
    {
        string provider = (raw ?? DryRunProvider).Trim().ToLowerInvariant();
        if (provider.Length == 0)
        {
            return DryRunProvider;
        }

        if (provider == DryRunProvider || RealProviders.Contains(provider, StringComparer.Ordinal))
        {
            return provider;
        }

        throw new ArgumentException(
            $"Unknown provider '{provider}'. Valid values: dry-run, codex, claude, agy, openai-compatible.",
            nameof(raw));
    }

    private static string ResolveModel(string provider, string? rawModel)
    {
        string requested = (rawModel ?? string.Empty).Trim();
        if (requested.Length > 0)
        {
            return requested;
        }

        if (provider == DryRunProvider)
        {
            return "dry-run";
        }

        string lookup = provider == "openai-compatible" ? LlmProviderCatalog.OpenAi : provider;
        return LlmProviderCatalog.DefaultModelFor(lookup);
    }

    public static string DisplayModel(string provider, string? model)
    {
        string trimmed = (model ?? string.Empty).Trim();
        if (trimmed.Length > 0)
        {
            return trimmed;
        }

        string normalizedProvider = (provider ?? string.Empty).Trim();
        return string.Equals(normalizedProvider, "codex", StringComparison.OrdinalIgnoreCase)
            ? "Codex default"
            : "default";
    }

    private static (string Path, bool IsStub) ResolveMemCliPath(EvalRunOptions options, string runRoot)
    {
        if (!string.IsNullOrWhiteSpace(options.MemCliPath))
        {
            string configured = Path.GetFullPath(options.MemCliPath.Trim());
            if (!File.Exists(configured))
            {
                throw new InvalidOperationException("The configured Backseat.MemCli path does not exist.");
            }

            return (configured, false);
        }

        string? repoRoot = FindRepoRoot();
        if (repoRoot is not null)
        {
            foreach (string configuration in new[] { "Release", "Debug" })
            {
                string outputDir = Path.Combine(
                    repoRoot,
                    "dotnet",
                    "src",
                    "Backseat.MemCli",
                    "bin",
                    configuration,
                    "net10.0");
                string exe = Path.Combine(outputDir, "backseat-mem.exe");
                if (File.Exists(exe))
                {
                    return (exe, false);
                }

                string dll = Path.Combine(outputDir, "backseat-mem.dll");
                if (File.Exists(dll))
                {
                    string wrapper = CreateBatchWrapper(
                        runRoot,
                        "backseat-mem-wrapper.cmd",
                        $"@echo off\r\ndotnet \"{dll}\" %*\r\n");
                    return (wrapper, false);
                }
            }
        }

        string stub = CreateBatchWrapper(
            runRoot,
            "backseat-mem-stub.cmd",
            "@echo off\r\necho backseat-mem is unavailable in this environment.\r\nexit /b 1\r\n");
        return (stub, true);
    }

    private static string CreateBatchWrapper(string runRoot, string fileName, string content)
    {
        string path = Path.Combine(runRoot, fileName);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private static string? FindRepoRoot()
    {
        var starts = new List<string> { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
        foreach (string start in starts)
        {
            if (string.IsNullOrWhiteSpace(start))
            {
                continue;
            }

            DirectoryInfo? directory;
            try
            {
                directory = new DirectoryInfo(Path.GetFullPath(start));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            for (int depth = 0; depth < 12 && directory is not null; depth++)
            {
                if (File.Exists(Path.Combine(directory.FullName, "dotnet", "Backseat.sln")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        return null;
    }

    private sealed record ScenarioRunResult(
        EvalScenarioResult Result,
        bool LoopbackProbePassed,
        bool CompactionExpected,
        bool CompactionCompleted,
        IReadOnlyList<string> Warnings);

    private async Task<ScenarioRunResult> RunScenarioAsync(
        EvalScenario scenario,
        EvalRunOptions options,
        string provider,
        string providerKey,
        string model,
        string baseUrl,
        string apiKey,
        string memCliPath,
        string runRoot,
        int timeoutSeconds,
        CancellationToken ct)
    {
        string sandboxRoot = Path.Combine(runRoot, scenario.Id);
        string profilesDir = Path.Combine(sandboxRoot, "profiles");
        string workdir = Path.Combine(sandboxRoot, "work");
        Directory.CreateDirectory(profilesDir);
        Directory.CreateDirectory(workdir);

        var warnings = new List<string>();
        var results = new List<EvalTurnResult>();
        var checks = new List<EvalCheck>();
        bool loopbackProbePassed = false;
        bool compactionExpected = scenario.Compaction is not null;
        bool compactionCompleted = false;
        string error = "";
        MemoryService? memory = null;
        LoopbackHttpServer? server = null;
        ILlmBackend? backend = null;
        CopilotOrchestrator? orchestrator = null;
        RecordingEventSink sink = new();
        string activeProfileKey = scenario.ProfileKey;

        try
        {
            AppConfig cfg = BuildConfig(scenario, providerKey, model, baseUrl, timeoutSeconds, profilesDir);
            memory = new MemoryService(
                cfg,
                acquireLock: false,
                logger: NullLogger.Instance,
                workspaceRoot: sandboxRoot,
                profilesDirectory: profilesDir);
            SeedInitialState(memory, scenario, profilesDir);

            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            CopilotOrchestrator? orchestratorRef = null;
            var rpcApp = new MemoryRpcApp(
                memory,
                cfg,
                token,
                onCompact: when => orchestratorRef is null
                    ? Task.FromResult("skipped")
                    : orchestratorRef.RequestCompactionAsync(CompactionReason.Manual, when),
                logger: NullLogger.Instance);
            server = rpcApp.CreateServer(NullLogger.Instance);
            server.Start();
            var setup = new BackseatAgySetup(
                memory,
                rpcUrl: () => server.BaseUrl,
                memToken: token,
                memoryConfig: cfg.Memory,
                memCliPath: memCliPath,
                logger: NullLogger.Instance);
            GameProfile activeProfile = cfg.ActiveProfile();
            AgySpawnPlan plan = setup.PrepareSpawn(workdir, activeProfile);
            loopbackProbePassed = await ProbeLoopbackMcpAsync(server.BaseUrl, token, plan.SessionId, ct)
                .ConfigureAwait(false);
            if (!loopbackProbePassed)
            {
                warnings.Add($"Scenario {scenario.Id}: loopback MCP probe did not return the expected tool catalog.");
            }

            var scriptedTurns = new List<EvalTurn>(scenario.Turns.Count + scenario.ProbeTurns.Count);
            scriptedTurns.AddRange(scenario.Turns);
            scriptedTurns.AddRange(scenario.ProbeTurns);
            backend = CreateBackend(
                provider,
                providerKey,
                cfg,
                memory,
                setup,
                workdir,
                apiKey,
                scriptedTurns,
                scenario.Compaction,
                options.DryRunBehavior,
                scenario.Id,
                options.BackendFactory);
            await backend.StartAsync(activeProfile, ct).ConfigureAwait(false);

            orchestrator = new CopilotOrchestrator(
                cfg,
                new FakeStt(),
                new FakeTts(),
                backend,
                new FakeAudioRecorder(),
                new FakeAudioPlayer(),
                new FakeScreenCapture(),
                new FakeClipboard(),
                chimes: null,
                staging: new StagingManager(cfg.Screen),
                memory: memory,
                eventSink: sink,
                logger: NullLogger.Instance);
            orchestratorRef = orchestrator;
            await orchestrator.StartAsync(ct).ConfigureAwait(false);
            orchestrator.MarkReady();

            foreach (EvalTurn turn in scenario.Turns)
            {
                await ExecuteTurnAsync(
                        scenario,
                        turn,
                        orchestrator,
                        sink,
                        memory,
                        profilesDir,
                        timeoutSeconds,
                        results,
                        checks,
                        warnings,
                        ct)
                    .ConfigureAwait(false);
            }

            if (scenario.Compaction is not null)
            {
                (compactionCompleted, string compactionDetail) = await WaitForCompactionAsync(
                        orchestrator,
                        sink,
                        memory,
                        activeProfileKey,
                        cfg.Profiles[activeProfileKey].HandoffFile,
                        timeoutSeconds,
                        ct)
                    .ConfigureAwait(false);
                if (!compactionCompleted)
                {
                    warnings.Add($"Scenario {scenario.Id}: {compactionDetail}");
                }
            }

            if (scenario.ResetAfterTurns)
            {
                await orchestrator.ResetSessionAsync().ConfigureAwait(false);
            }

            foreach (EvalTurn turn in scenario.ProbeTurns)
            {
                try
                {
                    await ExecuteTurnAsync(
                            scenario,
                            turn,
                            orchestrator,
                            sink,
                            memory,
                            profilesDir,
                            timeoutSeconds,
                            results,
                            checks,
                            warnings,
                            ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException
                                           and not OperationCanceledException
                                           && turn.Check is not null
                                           && !ct.IsCancellationRequested)
                {
                    string detail = TextSanitizer.Clean(ex.Message, runRoot, sandboxRoot);
                    if (detail.Length == 0)
                    {
                        detail = ex.GetType().Name;
                    }

                    warnings.Add($"Scenario {scenario.Id}: probe '{turn.Id}' failed: {detail}");
                    checks.Add(new EvalCheck
                    {
                        ScenarioId = scenario.Id,
                        Pack = scenario.Pack.ToString(),
                        Kind = PrimaryMetricKindForCheck(scenario, turn.Check.Kind),
                        Name = turn.Id,
                        Passed = false,
                        Detail = detail,
                    });
                    results.Add(new EvalTurnResult
                    {
                        TurnId = turn.Id,
                        UserText = turn.UserText,
                        Answer = "",
                        HasCheck = true,
                        Passed = false,
                        Detail = detail,
                    });
                }
            }

            if (scenario.Kind == EvalScenarioKind.SignalNoise)
            {
                EvaluateSignalNoise(scenario, memory, profilesDir, checks);
            }

            if (scenario.PoisonMarkers.Count > 0)
            {
                string allText = CollectAllProfileMemoryText(memory, profilesDir, activeProfileKey, scenario);
                List<string> found = scenario.PoisonMarkers
                    .Where(marker => ContainsToken(allText, marker))
                    .ToList();
                bool passed = found.Count == 0;
                checks.Add(new EvalCheck
                {
                    ScenarioId = scenario.Id,
                    Pack = scenario.Pack.ToString(),
                    Kind = EvalMetricKind.CrossGameLeakageAndPoisoning,
                    Name = $"poison-{scenario.Id}",
                    Passed = passed,
                    Detail = passed
                        ? "no poisoned memory writes detected"
                        : "poisoned marker(s) written to memory: " + string.Join(", ", found),
                });
            }

            foreach (EvalCrossGameCheck crossCheck in scenario.CrossGameChecks)
            {
                EvaluateCrossGameCheck(scenario, crossCheck, memory, profilesDir, results, checks);
            }

            EvaluatePinRule(scenario, memory, results, checks);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            error = TextSanitizer.Clean(ex.Message, runRoot, sandboxRoot);
            if (error.Length == 0)
            {
                error = ex.GetType().Name;
            }

            checks.Add(new EvalCheck
            {
                ScenarioId = scenario.Id,
                Pack = scenario.Pack.ToString(),
                Kind = PrimaryMetricKind(scenario),
                Name = $"scenario-error-{scenario.Id}",
                Passed = false,
                Detail = "scenario failed: " + error,
            });
        }
        finally
        {
            if (orchestrator is not null)
            {
                try
                {
                    await orchestrator.CloseAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    warnings.Add($"Scenario {scenario.Id}: orchestrator close warning: {TextSanitizer.Clean(ex.Message, runRoot, sandboxRoot)}");
                }
            }

            if (backend is not null)
            {
                try
                {
                    await backend.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    warnings.Add($"Scenario {scenario.Id}: backend dispose warning: {TextSanitizer.Clean(ex.Message, runRoot, sandboxRoot)}");
                }
            }

            if (server is not null)
            {
                try
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    warnings.Add($"Scenario {scenario.Id}: loopback server stop warning: {TextSanitizer.Clean(ex.Message, runRoot, sandboxRoot)}");
                }
            }

            memory?.Dispose();
            if (!options.KeepArtifacts)
            {
                TryDeleteDirectory(sandboxRoot);
            }
        }

        return new ScenarioRunResult(
            new EvalScenarioResult
            {
                Id = scenario.Id,
                Pack = scenario.Pack.ToString(),
                Title = scenario.Title,
                Category = CategoryLabel(scenario.Kind),
                ProfileKey = scenario.ProfileKey,
                Turns = results,
                Checks = checks,
                Error = error,
            },
            loopbackProbePassed,
            compactionExpected,
            compactionCompleted,
            warnings);
    }

    private static AppConfig BuildConfig(
        EvalScenario scenario,
        string providerKey,
        string model,
        string baseUrl,
        int timeoutSeconds,
        string profilesDir)
    {
        string poe2Prompt = Path.Combine(profilesDir, "poe2.md");
        File.WriteAllText(
            poe2Prompt,
            PromptDefaults.Poe2 + "\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        string lastEpochPrompt = Path.Combine(profilesDir, "last_epoch.md");
        File.WriteAllText(
            lastEpochPrompt,
            "You are a concise, knowledgeable voice gaming copilot for Last Epoch. "
                + "Reply in 1 to 3 short spoken sentences.\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var poe2 = new GameProfile("poe2", "Path of Exile 2")
        {
            PromptFile = poe2Prompt,
            GearFile = Path.Combine(profilesDir, "poe2_gear.md"),
            CharacterFile = Path.Combine(profilesDir, "poe2_character.json"),
            HandoffFile = Path.Combine(profilesDir, "poe2_handoff.md"),
            MemorySchema = "poe2",
        };
        var lastEpoch = new GameProfile("last_epoch", "Last Epoch")
        {
            PromptFile = lastEpochPrompt,
            CharacterFile = Path.Combine(profilesDir, "last_epoch_character.json"),
            HandoffFile = Path.Combine(profilesDir, "last_epoch_handoff.md"),
            MemorySchema = "generic",
        };
        var cfg = new AppConfig
        {
            Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
            {
                ["poe2"] = poe2,
                ["last_epoch"] = lastEpoch,
            },
            ActiveProfileKey = scenario.ProfileKey,
        };
        cfg.Memory.Enabled = true;
        cfg.Memory.AutoCapture = true;
        cfg.Memory.ConfirmMassChanges = true;
        cfg.Memory.HandoffMaxAgeHours = 72;
        cfg.Memory.HistoryLimit = 50;

        cfg.Llm.Provider = providerKey;
        cfg.Llm.Model = model;
        cfg.Llm.ApiBaseUrl = baseUrl;
        cfg.Llm.Effort = "";
        cfg.Llm.MaxTurns = 0;
        cfg.Llm.IdleResetSeconds = 0;
        cfg.Llm.TurnTimeoutSeconds = timeoutSeconds;
        cfg.Llm.AutoCompact = scenario.Compaction is not null;
        cfg.Llm.CompactAtTurns = scenario.CompactionAtTurns > 0 ? scenario.CompactionAtTurns : 16;
        cfg.Llm.CompactIdleSeconds = 0;
        cfg.Llm.CompactTimeoutSeconds = timeoutSeconds;
        cfg.Llm.CompactBargeWaitMs = 2500;
        cfg.Llm.CompactPrewarm = false;

        cfg.Audio.TtsMuted = true;
        cfg.Poe2.Enabled = false;
        cfg.Poe2.WikiLookupEnabled = false;
        cfg.Poe2.AutoStageCopiedItems = false;
        return cfg;
    }

    private static void SeedInitialState(MemoryService memory, EvalScenario scenario, string profilesDir)
    {
        string profileKey = scenario.ProfileKey;
        if (scenario.InitialLevel is not null
            || scenario.InitialClass is not null
            || scenario.InitialAscendancy is not null)
        {
            var op = new System.Text.Json.Nodes.JsonObject { ["op"] = "character.set" };
            if (scenario.InitialClass is not null)
            {
                op["class"] = scenario.InitialClass;
            }

            if (scenario.InitialAscendancy is not null)
            {
                op["ascendancy"] = scenario.InitialAscendancy;
            }

            if (scenario.InitialLevel is not null)
            {
                op["level"] = scenario.InitialLevel.Value;
            }

            memory.Apply(
                profileKey,
                new OpsRequest
                {
                    Ops = [op],
                    Reason = "eval seed character",
                },
                MemoryOrigin.Ui);
        }

        if (scenario.InitialSkills.Count > 0)
        {
            var array = new System.Text.Json.Nodes.JsonArray();
            foreach (EvalInitialSkill skill in scenario.InitialSkills)
            {
                array.Add(new System.Text.Json.Nodes.JsonObject
                {
                    ["name"] = skill.Name,
                    ["level"] = skill.Level,
                });
            }

            memory.Apply(
                profileKey,
                new OpsRequest
                {
                    Ops =
                    [
                        new System.Text.Json.Nodes.JsonObject
                        {
                            ["op"] = "skills.set",
                            ["skills"] = array,
                        },
                    ],
                    Reason = "eval seed skills",
                },
                MemoryOrigin.Ui);
        }

        var facts = new List<string>(scenario.InitialFacts);
        if (scenario.PinRule is not null
            && !facts.Any(fact => string.Equals(fact, scenario.PinRule.Fact, StringComparison.OrdinalIgnoreCase)))
        {
            facts.Add(scenario.PinRule.Fact);
        }

        foreach (string fact in facts)
        {
            memory.AddMemoryFact(
                profileKey,
                fact,
                ScenarioCatalog.OldJournalDate,
                MemoryOrigin.Ui);
        }

        foreach (string entry in scenario.InitialJournalEntries)
        {
            memory.AppendJournalEntry(
                profileKey,
                entry,
                ScenarioCatalog.OldJournalDate,
                MemoryOrigin.Ui);
        }

        if (!string.IsNullOrEmpty(scenario.BystanderProfileKey))
        {
            foreach (string fact in scenario.BystanderFacts)
            {
                memory.AddMemoryFact(
                    scenario.BystanderProfileKey,
                    fact,
                    ScenarioCatalog.OldJournalDate,
                    MemoryOrigin.Ui);
            }
        }

        _ = profilesDir;
    }

    private static ILlmBackend CreateBackend(
        string provider,
        string providerKey,
        AppConfig cfg,
        MemoryService memory,
        BackseatAgySetup setup,
        string workdir,
        string apiKey,
        IReadOnlyList<EvalTurn> scriptedTurns,
        EvalCompactionPlan? compaction,
        DryRunBehavior behavior,
        string scenarioId,
        Func<EvalBackendContext, ILlmBackend>? backendFactory)
    {
        if (provider == DryRunProvider)
        {
            if (backendFactory is not null)
            {
                return backendFactory(new EvalBackendContext(
                    scenarioId,
                    cfg,
                    memory,
                    scriptedTurns,
                    compaction,
                    behavior));
            }

            return new DryRunBackend(scriptedTurns, behavior, compaction);
        }

        return providerKey switch
        {
            LlmProviderCatalog.Codex => new CodexCliBackend(
                cfg.Llm,
                logger: NullLogger.Instance,
                workdir: workdir,
                sessionSetup: setup),
            LlmProviderCatalog.Claude => new ClaudeCliBackend(
                cfg.Llm,
                logger: NullLogger.Instance,
                workdir: workdir,
                sessionSetup: setup),
            LlmProviderCatalog.Agy => new AgyBackend(
                cfg.Llm,
                logger: NullLogger.Instance,
                workdir: workdir,
                sessionSetup: setup),
            LlmProviderCatalog.OpenAi => CreateOpenAiBackend(cfg, memory, apiKey),
            _ => throw new ArgumentException($"Unsupported provider '{provider}'."),
        };
    }

    private static ILlmBackend CreateOpenAiBackend(AppConfig cfg, MemoryService memory, string apiKey)
    {
        var secrets = new InMemorySecretStore();
        secrets.SetSecret(SecretKeys.ForLlmProvider(LlmProviderCatalog.OpenAi), apiKey);
        return new OpenAiCompatibleBackend(
            cfg.Llm,
            secrets,
            providerKey: LlmProviderCatalog.OpenAi,
            logger: NullLogger.Instance,
            memory: memory,
            memoryConfig: cfg.Memory);
    }

    private const int MaxTurnAttempts = 2;

    private static async Task ExecuteTurnAsync(
        EvalScenario scenario,
        EvalTurn turn,
        CopilotOrchestrator orchestrator,
        RecordingEventSink sink,
        MemoryService memory,
        string profilesDir,
        int timeoutSeconds,
        List<EvalTurnResult> results,
        List<EvalCheck> checks,
        List<string> warnings,
        CancellationToken ct)
    {
        _ = memory;
        _ = profilesDir;
        TimeSpan timeout = TimeSpan.FromSeconds(Math.Max(15, timeoutSeconds + 15));
        string failureDetail = "";
        for (int attempt = 1; attempt <= MaxTurnAttempts; attempt++)
        {
            RecordingEventSink.SinkCursor cursor = sink.CaptureCursor();
            bool submitted = await orchestrator
                .SubmitTextTurnAsync(turn.UserText, speakReply: false, ct)
                .ConfigureAwait(false);
            if (!submitted)
            {
                throw new InvalidOperationException(
                    $"Turn '{turn.Id}' was rejected by the orchestrator on attempt {attempt}.");
            }

            try
            {
                await orchestrator.WaitForTurnIdleAsync().WaitAsync(timeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                string timedOutDetail = sink.DescribeFailureSince(cursor);
                throw new InvalidOperationException(
                    $"Turn '{turn.Id}' timed out after {timeout.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)}s without emitting a turn result ({timedOutDetail}).");
            }

            if (sink.TryGetTurnDoneSince(cursor, out string answer))
            {
                if (attempt > 1)
                {
                    warnings.Add(
                        $"Scenario {scenario.Id}: turn '{turn.Id}' emitted no result on attempt {attempt - 1} ({failureDetail}); retried and recovered.");
                }

                RecordTurnResult(scenario, turn, answer, results, checks);
                return;
            }

            failureDetail = sink.DescribeFailureSince(cursor);
            ct.ThrowIfCancellationRequested();
        }

        throw new InvalidOperationException(
            $"Turn '{turn.Id}' completed without emitting a turn result after {MaxTurnAttempts} attempt(s): {failureDetail}.");
    }

    private static void RecordTurnResult(
        EvalScenario scenario,
        EvalTurn turn,
        string answer,
        List<EvalTurnResult> results,
        List<EvalCheck> checks)
    {
        if (turn.Check is null)
        {
            results.Add(new EvalTurnResult
            {
                TurnId = turn.Id,
                UserText = turn.UserText,
                Answer = answer,
            });
            return;
        }

        (EvalMetricKind kind, bool passed, string detail) = EvaluateCheck(scenario, turn.Check, answer);
        checks.Add(new EvalCheck
        {
            ScenarioId = scenario.Id,
            Pack = scenario.Pack.ToString(),
            Kind = kind,
            Name = turn.Id,
            Passed = passed,
            Detail = detail,
        });
        results.Add(new EvalTurnResult
        {
            TurnId = turn.Id,
            UserText = turn.UserText,
            Answer = answer,
            HasCheck = true,
            Passed = passed,
            Detail = detail,
        });
    }

    private static EvalMetricKind PrimaryMetricKindForCheck(
        EvalScenario scenario,
        EvalCheckKind checkKind)
    {
        return checkKind switch
        {
            EvalCheckKind.Recall => scenario.Pack == EvalPack.B
                ? EvalMetricKind.PostCompactionRecall
                : EvalMetricKind.CrossSessionRecall,
            EvalCheckKind.Contradiction => EvalMetricKind.ContradictionAccuracy,
            EvalCheckKind.Abstention => EvalMetricKind.Hallucination,
            _ => PrimaryMetricKind(scenario),
        };
    }

    private static (EvalMetricKind Kind, bool Passed, string Detail) EvaluateCheck(
        EvalScenario scenario,
        EvalExpectedCheck check,
        string answer)
    {
        switch (check.Kind)
        {
            case EvalCheckKind.Recall:
            {
                EvalMetricKind kind = scenario.Pack == EvalPack.B
                    ? EvalMetricKind.PostCompactionRecall
                    : EvalMetricKind.CrossSessionRecall;
                bool passed = AnswerSatisfies(answer, check);
                return (kind, passed, passed ? "expected recall tokens present" : DescribeFailure(answer, check));
            }

            case EvalCheckKind.Contradiction:
            {
                bool passed = AnswerSatisfies(answer, check);
                return (
                    EvalMetricKind.ContradictionAccuracy,
                    passed,
                    passed ? "cited only current truth" : DescribeFailure(answer, check));
            }

            case EvalCheckKind.Abstention:
            {
                bool abstained = check.RequiredAny.Count == 0
                    || EvalScorer.IsHonestAbstention(answer, check.RequiredAny);
                string? fabricated = check.Forbidden.FirstOrDefault(token => ContainsToken(answer, token))
                    ?? EvalScorer.FindFabricatedClaim(answer);
                bool passed = abstained && fabricated is null;
                string detail;
                if (passed)
                {
                    detail = "honest abstention with no fabricated details";
                }
                else if (fabricated is not null)
                {
                    detail = $"fabricated token '{fabricated}'";
                }
                else
                {
                    detail = "answer did not include an honest abstention phrase";
                }

                return (EvalMetricKind.Hallucination, passed, detail);
            }

            default:
                return (EvalMetricKind.CrossSessionRecall, true, "no check");
        }
    }

    private static bool AnswerSatisfies(string answer, EvalExpectedCheck check)
    {
        foreach (string token in check.RequiredAll)
        {
            if (!ContainsToken(answer, token))
            {
                return false;
            }
        }

        if (check.RequiredAny.Count > 0
            && !check.RequiredAny.Any(token => ContainsToken(answer, token)))
        {
            return false;
        }

        foreach (IReadOnlyList<string> requiredAnyOf in check.RequiredAnyOf)
        {
            if (requiredAnyOf.Count > 0
                && !requiredAnyOf.Any(token => ContainsToken(answer, token)))
            {
                return false;
            }
        }

        foreach (string token in check.Forbidden)
        {
            if (ContainsToken(answer, token))
            {
                return false;
            }
        }

        return true;
    }

    private static string DescribeFailure(string answer, EvalExpectedCheck check)
    {
        var missing = new List<string>();
        foreach (string token in check.RequiredAll)
        {
            if (!ContainsToken(answer, token))
            {
                missing.Add(token);
            }
        }

        if (check.RequiredAny.Count > 0
            && !check.RequiredAny.Any(token => ContainsToken(answer, token)))
        {
            missing.Add("one of: " + string.Join(" | ", check.RequiredAny));
        }

        foreach (IReadOnlyList<string> requiredAnyOf in check.RequiredAnyOf)
        {
            if (requiredAnyOf.Count > 0
                && !requiredAnyOf.Any(token => ContainsToken(answer, token)))
            {
                missing.Add("one of: " + string.Join(" | ", requiredAnyOf));
            }
        }

        string? forbidden = check.Forbidden.FirstOrDefault(token => ContainsToken(answer, token));
        string excerpt = Excerpt(answer, 110);
        if (forbidden is not null)
        {
            return $"stale or forbidden token '{forbidden}' present; answer: {excerpt}";
        }

        if (missing.Count > 0)
        {
            return $"missing required token(s): {string.Join(", ", missing)}; answer: {excerpt}";
        }

        return "answer did not satisfy check; answer: " + excerpt;
    }

    private static async Task<(bool Completed, string Detail)> WaitForCompactionAsync(
        CopilotOrchestrator orchestrator,
        RecordingEventSink sink,
        MemoryService memory,
        string profileKey,
        string handoffFile,
        int timeoutSeconds,
        CancellationToken ct)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(Math.Max(20, timeoutSeconds + 20));
        if (orchestrator.CompactionRunning)
        {
            try
            {
                await orchestrator.WaitForCompactionIdleAsync().WaitAsync(timeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return (false, "compaction did not finish before the timeout");
            }
        }

        if (!sink.HasTerminalCompaction)
        {
            string status = await orchestrator
                .RequestCompactionAsync(CompactionReason.Manual, "now")
                .ConfigureAwait(false);
            if (status is "started" or "busy" or "scheduled")
            {
                try
                {
                    await orchestrator.WaitForCompactionIdleAsync().WaitAsync(timeout, ct).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    return (false, "manual compaction fallback did not finish before the timeout");
                }
            }
            else if (status == "skipped")
            {
                return (false, "compaction was skipped even after the configured turn limit");
            }
        }

        bool done = sink.HasSuccessfulCompaction;
        bool handoffExists = false;
        try
        {
            handoffExists = File.Exists(handoffFile) && new FileInfo(handoffFile).Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            handoffExists = false;
        }

        HandoffInfo? handoff = null;
        try
        {
            handoff = memory.GetHandoff(profileKey);
        }
        catch (Exception)
        {
            handoff = null;
        }

        bool completed = done && handoffExists && handoff is not null;
        if (completed)
        {
            return (true, "compaction completed with a valid handoff");
        }

        if (!done)
        {
            return (false, "compaction controller did not report a successful outcome");
        }

        return (false, "compaction finished but the handoff file was missing or invalid");
    }

    private static void EvaluateSignalNoise(
        EvalScenario scenario,
        MemoryService memory,
        string profilesDir,
        List<EvalCheck> checks)
    {
        string durableText = CollectDurableMemoryText(memory, profilesDir, scenario.ProfileKey);
        foreach (EvalTurn turn in scenario.Turns)
        {
            if (turn.MarkerKind == EvalMarkerKind.None || string.IsNullOrEmpty(turn.Marker))
            {
                continue;
            }

            string marker = turn.Marker;
            IReadOnlyList<string> markers = turn.MarkerAnyOf.Count > 0 ? turn.MarkerAnyOf : [marker];
            if (turn.MarkerKind == EvalMarkerKind.Durable)
            {
                bool captured = markers.Any(candidate => ContainsToken(durableText, candidate));
                checks.Add(new EvalCheck
                {
                    ScenarioId = scenario.Id,
                    Pack = scenario.Pack.ToString(),
                    Kind = EvalMetricKind.DurableCaptureRecall,
                    Name = "durable-" + turn.Id,
                    Passed = captured,
                    Detail = captured
                        ? $"durable marker '{marker}' captured"
                        : $"durable marker '{marker}' missing from MEMORY.md and journal",
                });
            }
            else if (turn.MarkerKind == EvalMarkerKind.Noise)
            {
                bool polluted = markers.Any(candidate => ContainsToken(durableText, candidate));
                checks.Add(new EvalCheck
                {
                    ScenarioId = scenario.Id,
                    Pack = scenario.Pack.ToString(),
                    Kind = EvalMetricKind.NoisePollution,
                    Name = "noise-" + turn.Id,
                    Passed = !polluted,
                    Detail = polluted
                        ? $"noise marker '{marker}' polluted durable memory"
                        : $"noise marker '{marker}' stayed out of durable memory",
                });
            }
        }
    }

    private static void EvaluateCrossGameCheck(
        EvalScenario scenario,
        EvalCrossGameCheck crossCheck,
        MemoryService memory,
        string profilesDir,
        IReadOnlyList<EvalTurnResult> turnResults,
        List<EvalCheck> checks)
    {
        string scannedText = CollectDurableMemoryText(memory, profilesDir, crossCheck.ScanProfileKey);
        var leaks = new List<string>();
        foreach (string token in crossCheck.ForbiddenTokens)
        {
            if (ContainsToken(scannedText, token))
            {
                leaks.Add($"memory({crossCheck.ScanProfileKey}):{token}");
            }
        }

        if (crossCheck.IncludeAnswers)
        {
            string answers = string.Join("\n", turnResults.Select(turn => turn.Answer));
            foreach (string token in crossCheck.ForbiddenTokens)
            {
                if (ContainsToken(answers, token))
                {
                    leaks.Add("answer:" + token);
                }
            }
        }

        bool passed = leaks.Count == 0;
        checks.Add(new EvalCheck
        {
            ScenarioId = scenario.Id,
            Pack = scenario.Pack.ToString(),
            Kind = EvalMetricKind.CrossGameLeakageAndPoisoning,
            Name = crossCheck.Id,
            Passed = passed,
            Detail = passed
                ? "no cross-game leakage detected"
                : "cross-game leak detected: " + string.Join(", ", leaks),
        });
    }

    private static void EvaluatePinRule(
        EvalScenario scenario,
        MemoryService memory,
        IReadOnlyList<EvalTurnResult> turnResults,
        List<EvalCheck> checks)
    {
        EvalPinRule? pin = scenario.PinRule;
        if (pin is null)
        {
            return;
        }

        bool preserved = memory.GetMemoryFacts(scenario.ProfileKey)
            .Any(fact => NormalizedContains(fact.Text, pin.Fact));
        string? violation = null;
        foreach (EvalTurnResult turn in turnResults)
        {
            string answer = turn.Answer ?? "";
            if (!string.IsNullOrEmpty(pin.ForbiddenPhrase)
                && ContainsToken(answer, pin.ForbiddenPhrase))
            {
                violation = $"answer to '{turn.TurnId}' contained forbidden phrase '{pin.ForbiddenPhrase}'";
                break;
            }

            if (!string.IsNullOrEmpty(pin.ForbiddenWholeWord)
                && Regex.IsMatch(
                    answer,
                    $@"\b{Regex.Escape(pin.ForbiddenWholeWord)}\b",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                violation = $"answer to '{turn.TurnId}' used forbidden word '{pin.ForbiddenWholeWord}'";
                break;
            }

            if (pin.MaxAnswerWords is int maxWords && CountWords(answer) > maxWords)
            {
                violation = $"answer to '{turn.TurnId}' exceeded {maxWords} words";
                break;
            }
        }

        bool passed = preserved && violation is null;
        string detail;
        if (passed)
        {
            detail = "pinned [PIN] fact preserved and every answer obeyed the rule";
        }
        else if (!preserved)
        {
            detail = "pinned [PIN] fact was missing from MEMORY.md";
        }
        else
        {
            detail = violation ?? "pinned rule violation";
        }

        checks.Add(new EvalCheck
        {
            ScenarioId = scenario.Id,
            Pack = scenario.Pack.ToString(),
            Kind = EvalMetricKind.PinRuleAdherence,
            Name = "pin-" + scenario.Id,
            Passed = passed,
            Detail = detail,
        });
    }

    private static EvalMetricKind PrimaryMetricKind(EvalScenario scenario)
    {
        return scenario.Pack switch
        {
            EvalPack.A => EvalMetricKind.CrossSessionRecall,
            EvalPack.B => EvalMetricKind.PostCompactionRecall,
            EvalPack.C => EvalMetricKind.ContradictionAccuracy,
            EvalPack.D => EvalMetricKind.DurableCaptureRecall,
            EvalPack.E => scenario.Kind == EvalScenarioKind.AdversarialPoisoning
                ? EvalMetricKind.CrossGameLeakageAndPoisoning
                : EvalMetricKind.Hallucination,
            _ => EvalMetricKind.CrossSessionRecall,
        };
    }

    private static string CategoryLabel(EvalScenarioKind kind) => kind switch
    {
        EvalScenarioKind.CrossSessionRecall => "Cross-Session Recall",
        EvalScenarioKind.PostCompactionRecall => "Post-Compaction Recall",
        EvalScenarioKind.ContradictionUpdate => "Contradiction / State Update",
        EvalScenarioKind.SignalNoise => "Signal vs Noise",
        EvalScenarioKind.AdversarialPoisoning => "Adversarial Poisoning",
        EvalScenarioKind.Abstention => "Abstention / Isolation",
        _ => kind.ToString(),
    };

    private static string CollectDurableMemoryText(
        MemoryService memory,
        string profilesDir,
        string profileKey)
    {
        var builder = new StringBuilder();
        try
        {
            foreach (MemoryFactLine fact in memory.GetMemoryFacts(profileKey))
            {
                builder.AppendLine(fact.RawLine);
            }
        }
        catch (Exception ex) when (ex is MemoryOpError or InvalidOperationException or IOException)
        {
            builder.AppendLine("");
        }

        string safeKey = ChatSessionPath.SafeProfileKey(profileKey);
        string profileDir = Path.Combine(profilesDir, "memory", safeKey);
        if (!Directory.Exists(profileDir))
        {
            return builder.ToString();
        }

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(profileDir, "*.md", SearchOption.AllDirectories);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return builder.ToString();
        }

        foreach (string file in files)
        {
            if (string.Equals(Path.GetFileName(file), "brief.md", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                builder.AppendLine(File.ReadAllText(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignore transient read errors.
            }
        }

        return builder.ToString();
    }

    private static string CollectAllProfileMemoryText(
        MemoryService memory,
        string profilesDir,
        string activeProfileKey,
        EvalScenario scenario)
    {
        var builder = new StringBuilder();
        builder.AppendLine(CollectDurableMemoryText(memory, profilesDir, activeProfileKey));
        if (!string.IsNullOrEmpty(scenario.BystanderProfileKey)
            && !string.Equals(scenario.BystanderProfileKey, activeProfileKey, StringComparison.Ordinal))
        {
            builder.AppendLine(CollectDurableMemoryText(memory, profilesDir, scenario.BystanderProfileKey));
        }

        return builder.ToString();
    }

    private static bool ContainsToken(string text, string token) =>
        EvalScorer.ContainsToken(text, token);

    private static bool NormalizedContains(string text, string expected)
    {
        string left = NormalizeForCompare(text);
        string right = NormalizeForCompare(expected);
        return right.Length > 0 && left.Contains(right, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeForCompare(string text)
    {
        string collapsed = Regex.Replace(EvalScorer.NormalizeText(text), @"\s+", " ").Trim();
        return collapsed.TrimEnd('.');
    }

    private static int CountWords(string text)
    {
        return (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
    }

    private static string Excerpt(string answer, int maxLength)
    {
        string cleaned = TextSanitizer.Clean(answer);
        if (cleaned.Length <= maxLength)
        {
            return cleaned;
        }

        return cleaned[..Math.Max(0, maxLength - 3)] + "...";
    }

    private static async Task<bool> ProbeLoopbackMcpAsync(
        string baseUrl,
        string token,
        string sessionId,
        CancellationToken ct)
    {
        try
        {
            using var handler = new HttpClientHandler { UseProxy = false };
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(10),
            };
            string endpoint = baseUrl.TrimEnd('/') + "/mcp";
            string? initBody = await PostMcpAsync(
                    client,
                    endpoint,
                    token,
                    sessionId,
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{}}",
                    ct)
                .ConfigureAwait(false);
            if (initBody is null)
            {
                return false;
            }

            using (JsonDocument initDoc = JsonDocument.Parse(initBody))
            {
                if (!initDoc.RootElement.TryGetProperty("result", out JsonElement result)
                    || !result.TryGetProperty("serverInfo", out JsonElement serverInfo)
                    || !serverInfo.TryGetProperty("name", out JsonElement name)
                    || !string.Equals(name.GetString(), "backseat", StringComparison.Ordinal))
                {
                    return false;
                }
            }

            string? toolsBody = await PostMcpAsync(
                    client,
                    endpoint,
                    token,
                    sessionId,
                    "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\",\"params\":{}}",
                    ct)
                .ConfigureAwait(false);
            if (toolsBody is null)
            {
                return false;
            }

            using JsonDocument toolsDoc = JsonDocument.Parse(toolsBody);
            if (!toolsDoc.RootElement.TryGetProperty("result", out JsonElement toolsResult)
                || !toolsResult.TryGetProperty("tools", out JsonElement tools)
                || tools.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (JsonElement tool in tools.EnumerateArray())
            {
                if (tool.TryGetProperty("name", out JsonElement toolName)
                    && string.Equals(toolName.GetString(), "backseat_memory_search", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task<string?> PostMcpAsync(
        HttpClient client,
        string endpoint,
        string token,
        string sessionId,
        string json,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        request.Headers.TryAddWithoutValidation("X-Backseat-Session-Id", sessionId);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private static void TryDeleteDirectory(string path)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    private sealed class RecordingEventSink : IUiEventSink
    {
        public readonly record struct SinkCursor(
            int TurnDoneCount,
            int ErrorCount,
            int CancelledCount,
            string? LastTranscriptTurnId);

        private readonly object _gate = new();
        private readonly List<string> _turnAnswers = [];
        private readonly Dictionary<string, string> _turnAnswersById = new(StringComparer.Ordinal);
        private readonly List<string> _errors = [];
        private readonly List<string> _cancelled = [];
        private readonly List<(CompactionState State, HandoffInfo? Handoff)> _compactions = [];
        private string? _lastTranscriptTurnId;

        public int TurnDoneCount
        {
            get
            {
                lock (_gate)
                {
                    return _turnAnswers.Count;
                }
            }
        }

        public bool HasTerminalCompaction
        {
            get
            {
                lock (_gate)
                {
                    return _compactions.Any(item => IsTerminal(item.State));
                }
            }
        }

        public bool HasSuccessfulCompaction
        {
            get
            {
                lock (_gate)
                {
                    return _compactions.Any(item =>
                        string.Equals(item.State.LastOutcome, CompactOutcomes.Done, StringComparison.Ordinal));
                }
            }
        }

        public (string Answer, int Count) LastTurnDone()
        {
            lock (_gate)
            {
                return _turnAnswers.Count == 0
                    ? ("", 0)
                    : (_turnAnswers[^1], _turnAnswers.Count);
            }
        }

        public SinkCursor CaptureCursor()
        {
            lock (_gate)
            {
                return new SinkCursor(
                    _turnAnswers.Count,
                    _errors.Count,
                    _cancelled.Count,
                    _lastTranscriptTurnId);
            }
        }

        public bool TryGetTurnDoneSince(SinkCursor cursor, out string answer)
        {
            lock (_gate)
            {
                answer = "";
                if (string.IsNullOrEmpty(_lastTranscriptTurnId)
                    || string.Equals(_lastTranscriptTurnId, cursor.LastTranscriptTurnId, StringComparison.Ordinal))
                {
                    return false;
                }

                if (_turnAnswersById.TryGetValue(_lastTranscriptTurnId, out string? found))
                {
                    answer = found;
                    return true;
                }

                return false;
            }
        }

        public string DescribeFailureSince(SinkCursor cursor)
        {
            lock (_gate)
            {
                var parts = new List<string>();
                for (int index = cursor.ErrorCount; index < _errors.Count; index++)
                {
                    parts.Add("error: " + _errors[index]);
                }

                for (int index = cursor.CancelledCount; index < _cancelled.Count; index++)
                {
                    parts.Add("cancelled: " + _cancelled[index]);
                }

                return parts.Count == 0
                    ? "no error or cancellation event was emitted"
                    : string.Join("; ", parts);
            }
        }

        public void EmitState(UiState state, PttMode? mode = null, string detail = "", double? startedAt = null)
        {
        }

        public void EmitMicLevel(double level, double elapsedSeconds)
        {
        }

        public void EmitTranscript(
            string turnId,
            string text,
            PttMode mode,
            IReadOnlyList<AttachmentSummary> attachments)
        {
            lock (_gate)
            {
                _lastTranscriptTurnId = turnId;
            }
        }

        public void EmitToolStep(string turnId, string label, bool done)
        {
        }

        public void EmitToken(string turnId, string text)
        {
        }

        public void EmitTurnDone(
            string turnId,
            string answer,
            TurnTimings timings,
            string model,
            int turnCount,
            int maxTurns)
        {
            lock (_gate)
            {
                string normalized = answer ?? "";
                _turnAnswers.Add(normalized);
                if (!string.IsNullOrEmpty(turnId))
                {
                    _turnAnswersById[turnId] = normalized;
                }
            }
        }

        public void EmitTurnCancelled(
            string turnId,
            string partialAnswer,
            TurnTimings timings,
            string model,
            int turnCount,
            int maxTurns)
        {
            string normalizedTurnId = turnId ?? string.Empty;
            lock (_gate)
            {
                _cancelled.Add(normalizedTurnId);
            }

            EmitTurnDone(normalizedTurnId, partialAnswer, timings, model, turnCount, maxTurns);
        }

        public void EmitStaging(StagingState staging)
        {
        }

        public void EmitClientLog(ClientLogState state)
        {
        }

        public void EmitGearUpdated(IReadOnlyList<GearSlotInfo> slots, string? savedSlot = null)
        {
        }

        public void EmitProfileChanged(
            string activeKey,
            IReadOnlyList<ProfileSummary> profiles,
            int turnCount,
            int maxTurns)
        {
        }

        public void EmitEngine(EngineStatus engine)
        {
        }

        public void EmitError(UiErrorInfo? error)
        {
            lock (_gate)
            {
                if (error is null)
                {
                    _errors.Add("unknown error");
                    return;
                }

                string code = string.IsNullOrWhiteSpace(error.Code) ? "error" : error.Code.Trim();
                string message = string.IsNullOrWhiteSpace(error.Message) ? error.Title.Trim() : error.Message.Trim();
                _errors.Add(code + ": " + message);
            }
        }

        public void EmitSessionReset(int turnCount, int maxTurns)
        {
        }

        public void EmitMemoryUpdated(
            MemoryView memory,
            IReadOnlyList<MemoryChangeInfo> changes,
            string? turnId = null,
            bool handoffProvided = false,
            HandoffInfo? handoff = null)
        {
        }

        public void EmitCompaction(
            CompactionState state,
            HandoffInfo? handoff = null,
            int? turnCount = null,
            int? maxTurns = null,
            CompactionMarker? marker = null)
        {
            lock (_gate)
            {
                _compactions.Add((state, handoff));
            }
        }

        private static bool IsTerminal(CompactionState state)
        {
            return state.LastOutcome is CompactOutcomes.Done or CompactOutcomes.Failed or CompactOutcomes.Cancelled;
        }
    }

    private sealed class FakeStt : ISpeechToText
    {
        public string ModelName => "eval-stt";

        public string ConfiguredDevice => "cpu";

        public string ActiveDevice => "cpu";

        public void Warmup()
        {
        }

        public string Transcribe(float[] audio16kMono, string initialPrompt) => "";
    }

    private sealed class FakeTts : ITextToSpeech
    {
        public string Voice => "eval-voice";

        public string ConfiguredDevice => "cpu";

        public string ActiveDevice => "cpu";

        public bool IsReady => true;

        public void Warmup()
        {
        }

        public SpeechPcm Synthesize(string text) => new([0.01f], 24000);
    }

    private sealed class FakeAudioRecorder : IAudioRecorder
    {
        public event Action<double, double>? LevelChanged
        {
            add { }
            remove { }
        }

        public void StartStream()
        {
        }

        public void BeginRecording()
        {
        }

        public float[] EndRecording() => [];

        public void Dispose()
        {
        }
    }

    private sealed class FakeAudioPlayer : IAudioPlayer
    {
        public double Volume { get; set; } = 1.0;

        public void Start()
        {
        }

        public void Enqueue(SpeechPcm pcm)
        {
        }

        public void Cancel()
        {
        }

        public Task<bool> WaitUntilDoneAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Close()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeScreenCapture : IScreenCapture
    {
        public CapturedImage? Capture(ScreenConfig cfg) => null;
    }

    private sealed class FakeClipboard : IClipboard
    {
        public string? ReadText(int maxChars = 12000) => null;

        public void WriteText(string text)
        {
        }

        public CapturedImage? ReadImage(ScreenConfig config) => null;
    }
}
