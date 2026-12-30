using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Cli;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Rpc;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Cli;

internal sealed class RecordedRpcRequest
{
    public string Method { get; init; } = "";

    public string Path { get; init; } = "";

    public Dictionary<string, string> Query { get; init; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public string Body { get; init; } = "";
}

internal sealed class RecordingHttpServer : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly LoopbackHttpServer _server;

    public RecordingHttpServer()
    {
        _server = new LoopbackHttpServer(HandleAsync);
        _server.Start();
    }

    public string Url => _server.BaseUrl;

    public List<RecordedRpcRequest> Requests { get; } = [];

    public Queue<(int Status, JsonNode? Body)> Responses { get; } = new();

    private Task<RpcResponse> HandleAsync(RpcRequest request, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> pair in request.Headers)
        {
            headers[pair.Key] = pair.Value;
        }

        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> pair in request.Query)
        {
            query[pair.Key] = pair.Value;
        }

        lock (_gate)
        {
            Requests.Add(new RecordedRpcRequest
            {
                Method = request.Method,
                Path = request.Path,
                Query = query,
                Headers = headers,
                Body = Encoding.UTF8.GetString(request.Body),
            });
        }

        (int status, JsonNode? body) response;
        lock (_gate)
        {
            response = Responses.Count > 0
                ? Responses.Dequeue()
                : (200, new JsonObject { ["ok"] = true });
        }

        return Task.FromResult(RpcResponse.Json(response.status, response.body?.DeepClone()));
    }

    public async ValueTask DisposeAsync()
    {
        await _server.StopAsync();
    }
}

internal sealed class CliRunResult
{
    public int ExitCode { get; init; }

    public string Stdout { get; init; } = "";

    public string Stderr { get; init; } = "";

    public JsonObject? Json { get; init; }
}

internal sealed class SubprocessResult
{
    public int ExitCode { get; init; }

    public string Stdout { get; init; } = "";

    public string Stderr { get; init; } = "";

    public string Diagnostics =>
        $"exit code: {ExitCode}\n"
        + $"stdout: {(Stdout.Length == 0 ? "(empty)" : Stdout.TrimEnd())}\n"
        + $"stderr: {(Stderr.Length == 0 ? "(empty)" : Stderr.TrimEnd())}";
}

internal static class CliTestSupport
{
    public static readonly TimeSpan SubprocessTimeout = TimeSpan.FromSeconds(60);

    public static string WriteConfig(TempDirectory temp)
    {
        temp.CreateDirectory("profiles");
        temp.WriteFile("profiles/poe2.md", "# Build Guide\nTarget build: Chaos Dot Witch\n");
        string configToml =
            "[memory]\n"
            + "enabled = true\n"
            + "auto_capture = true\n"
            + "confirm_mass_changes = true\n"
            + "handoff_max_age_hours = 72\n"
            + "history_limit = 50\n"
            + "\n"
            + "[profiles]\n"
            + "active = \"poe2\"\n"
            + "\n"
            + "[profiles.poe2]\n"
            + "display_name = \"Path of Exile 2\"\n"
            + "prompt_file = \"profiles/poe2.md\"\n"
            + "gear_file = \"profiles/poe2_gear.md\"\n"
            + "character_file = \"profiles/poe2_character.json\"\n"
            + "handoff_file = \"profiles/poe2_handoff.md\"\n"
            + "memory_schema = \"poe2\"\n"
            + "\n"
            + "[profiles.general]\n"
            + "display_name = \"General Gaming\"\n"
            + "character_file = \"profiles/general_character.json\"\n"
            + "handoff_file = \"profiles/general_handoff.md\"\n"
            + "memory_schema = \"generic\"\n";
        return temp.WriteFile("config.toml", configToml);
    }

    public static Dictionary<string, string?> OnlineEnv(
        string url,
        string inbox,
        string token = "mem-token-abc",
        string sessionId = "s-1234567890ab",
        string profile = "poe2")
    {
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["BACKSEAT_MEM_URL"] = url,
            ["BACKSEAT_MEM_TOKEN"] = token,
            ["BACKSEAT_SESSION_ID"] = sessionId,
            ["BACKSEAT_PROFILE"] = profile,
            ["BACKSEAT_INBOX"] = inbox,
        };
    }

    public static async Task<CliRunResult> RunAsync(
        string[] args,
        Dictionary<string, string?>? env = null,
        string? stdin = null,
        Func<AppConfig, bool, bool, IMemoryService>? serviceFactory = null,
        IConfigLoader? configLoader = null)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var options = new MemCliRunnerOptions
        {
            Stdout = stdout,
            Stderr = stderr,
            Stdin = new StringReader(stdin ?? ""),
            GetEnvironmentVariable = name =>
                env is not null && env.TryGetValue(name, out string? value) ? value : null,
            ConfigLoader = configLoader ?? new ConfigLoader(),
            ServiceFactory = serviceFactory,
        };
        int exitCode = await new MemCliRunner(options).ExecuteAsync(args);
        string outText = stdout.ToString();
        string errText = stderr.ToString();
        JsonObject? json = null;
        string[] lines = outText
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.Length > 0)
            .ToArray();
        if (lines.Length == 1)
        {
            try
            {
                json = JsonNode.Parse(lines[0]) as JsonObject;
            }
            catch (System.Text.Json.JsonException)
            {
                json = null;
            }
        }

        return new CliRunResult
        {
            ExitCode = exitCode,
            Stdout = outText,
            Stderr = errText,
            Json = json,
        };
    }

    public static async Task<SubprocessResult> RunSubprocessAsync(
        string[] args,
        IReadOnlyDictionary<string, string?>? env = null,
        string? stdin = null)
    {
        (string fileName, string? dllPath) = LocateMemCli();
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (dllPath is not null)
        {
            startInfo.ArgumentList.Add(dllPath);
        }

        foreach (string arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        var envNames = new HashSet<string>(StringComparer.Ordinal);
        if (env is not null)
        {
            foreach (KeyValuePair<string, string?> pair in env)
            {
                envNames.Add(pair.Key);
                if (pair.Value is null)
                {
                    startInfo.Environment.Remove(pair.Key);
                }
                else
                {
                    startInfo.Environment[pair.Key] = pair.Value;
                }
            }
        }

        foreach (string key in startInfo.Environment.Keys.ToArray())
        {
            if (key.StartsWith("BACKSEAT_", StringComparison.Ordinal) && !envNames.Contains(key))
            {
                startInfo.Environment.Remove(key);
            }
        }

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (stdin is not null)
        {
            await process.StandardInput.WriteAsync(stdin);
        }

        process.StandardInput.Close();
        using var cts = new CancellationTokenSource(SubprocessTimeout);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }

            if (!process.HasExited)
            {
                await process.WaitForExitAsync();
            }

            string timedOutStdout = await stdoutTask;
            string timedOutStderr = await stderrTask;
            var timedOut = new SubprocessResult
            {
                ExitCode = process.ExitCode,
                Stdout = timedOutStdout,
                Stderr = timedOutStderr,
            };
            throw new TimeoutException(
                $"backseat-mem {string.Join(' ', args)} did not exit within "
                + $"{SubprocessTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)}s.\n"
                + timedOut.Diagnostics);
        }

        string stdout = await stdoutTask;
        string stderr = await stderrTask;
        return new SubprocessResult
        {
            ExitCode = process.ExitCode,
            Stdout = stdout,
            Stderr = stderr,
        };
    }

    public static void AssertExitCode(int expected, SubprocessResult result, string context)
    {
        Assert.True(
            result.ExitCode == expected,
            $"{context}: expected exit code {expected}, got {result.ExitCode}.\n{result.Diagnostics}");
    }

    public static void AssertCleanStderr(SubprocessResult result, string context)
    {
        Assert.True(
            result.Stderr.Length == 0,
            $"{context}: expected empty stderr.\n{result.Diagnostics}");
    }

    public static void AssertEmptyStdout(SubprocessResult result, string context)
    {
        Assert.True(
            result.Stdout.Length == 0,
            $"{context}: expected empty stdout.\n{result.Diagnostics}");
    }

    public static JsonObject SingleLineJson(string output)
    {
        string[] lines = output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.Length > 0)
            .ToArray();
        Assert.Single(lines);
        return Assert.IsType<JsonObject>(JsonNode.Parse(lines[0]));
    }

    public static JsonObject SampleShowResponse()
    {
        return new JsonObject
        {
            ["ok"] = true,
            ["profile"] = "poe2",
            ["rev"] = 3,
            ["memory"] = new JsonObject
            {
                ["profile"] = "poe2",
                ["schema_key"] = "poe2",
                ["rev"] = 3,
                ["sections"] = new JsonArray("gear", "character", "skills", "passives", "goals", "notes"),
                ["character"] = new JsonObject
                {
                    ["name"] = "Exile",
                    ["char_class"] = "Witch",
                    ["ascendancy"] = "Lich",
                    ["level"] = 42,
                    ["league"] = "",
                    ["summary"] = "",
                },
                ["skills"] = new JsonArray(
                    new JsonObject
                    {
                        ["name"] = "Essence Drain",
                        ["kind"] = "active",
                        ["level"] = 14,
                        ["supports"] = new JsonArray("Swift Affliction II"),
                    }),
                ["passives"] = new JsonObject
                {
                    ["keystones"] = new JsonArray(new JsonObject { ["name"] = "Whispers of Doom" }),
                    ["notables"] = new JsonArray(),
                },
                ["loadout"] = new JsonArray(),
                ["goals"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "g-1",
                        ["text"] = "Get Atziri's Disdain",
                        ["done"] = false,
                    }),
                ["notes"] = new JsonArray(),
                ["updated_at"] = "2026-12-16T00:00:00Z",
            },
            ["gear"] = new JsonObject
            {
                ["slots"] = new JsonArray(
                    new JsonObject
                    {
                        ["slot"] = "Weapon",
                        ["group"] = "equipment",
                        ["occupied"] = true,
                        ["name"] = "Brimstone Weaver",
                        ["base_type"] = "Withered Wand",
                        ["item_class"] = "Wands",
                        ["rarity"] = "Rare",
                        ["raw_text"] = "",
                        ["summary_lines"] = new JsonArray(),
                    }),
                ["gear_file"] = "",
            },
            ["handoff"] = null,
        };
    }

    public static (JsonObject Body, string Raw) OneLineJsonResult(CliRunResult result)
    {
        JsonObject body = SingleLineJson(result.Stdout);
        return (body, result.Stdout.Trim());
    }

    private static (string FileName, string? DllPath) LocateMemCli()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "config.example.toml"))
                && Directory.Exists(Path.Combine(current.FullName, "profiles")))
            {
                break;
            }

            current = current.Parent;
        }

        if (current is null)
        {
            throw new InvalidOperationException("Could not locate repository root.");
        }

        string dotnetDir = Path.Combine(current.FullName, "dotnet");
        string exeName = OperatingSystem.IsWindows() ? "backseat-mem.exe" : "backseat-mem";
        string baseDirectory = AppContext.BaseDirectory;
        string[] configurations = baseDirectory.Contains(
            $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
            StringComparison.OrdinalIgnoreCase)
            ? ["Release", "Debug"]
            : ["Debug", "Release"];
        foreach (string configuration in configurations)
        {
            string outputDir = Path.Combine(
                dotnetDir,
                "src",
                "Backseat.MemCli",
                "bin",
                configuration,
                "net10.0");
            string exe = Path.Combine(outputDir, exeName);
            if (File.Exists(exe))
            {
                return (exe, null);
            }

            string dll = Path.Combine(outputDir, "backseat-mem.dll");
            if (File.Exists(dll))
            {
                return ("dotnet", dll);
            }
        }

        throw new InvalidOperationException(
            $"backseat-mem executable not found under {dotnetDir}. Build the solution first.");
    }
}
