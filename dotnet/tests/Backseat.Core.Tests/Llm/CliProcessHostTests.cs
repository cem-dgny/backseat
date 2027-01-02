using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class CliProcessHostTests
{
    private static readonly Type HostType = typeof(ClaudeCliBackend).Assembly.GetType(
        "Backseat.Core.Llm.CliProcessHost",
        throwOnError: true)!;

    private static ProcessStartInfo CreateStartInfo(
        IReadOnlyList<string> command,
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        MethodInfo method = HostType.GetMethod(
            "CreateStartInfo",
            BindingFlags.Public | BindingFlags.Static)!;
        return (ProcessStartInfo)method.Invoke(
            null,
            [command, workingDirectory, environment])!;
    }

    private static Task<CliProcessCaptureResult> RunCaptureAsync(
        IReadOnlyList<string> command,
        string workingDirectory,
        TimeSpan timeout,
        CancellationToken ct = default,
        int maxOutputBytes = 1024 * 1024,
        int maxErrorBytes = 128 * 1024)
    {
        MethodInfo method = HostType.GetMethod(
            "RunCaptureAsync",
            BindingFlags.Public | BindingFlags.Static)!;
        return (Task<CliProcessCaptureResult>)method.Invoke(
            null,
            [command, workingDirectory, timeout, ct, maxOutputBytes, maxErrorBytes])!;
    }

    private static async Task WaitForFileAsync(string path, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(path))
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.True(File.Exists(path), $"Expected marker file was not created: {path}");
    }

    [Fact]
    public void CreateStartInfo_launches_exe_with_hidden_redirected_stdio_and_env()
    {
        using var temp = new TempDirectory();
        var env = new Dictionary<string, string> { ["BACKSEAT_TEST_ENV"] = "value" };

        ProcessStartInfo psi = CreateStartInfo(
            [@"C:\tools\claude.exe", "-p", "--system-prompt", "line1\nline2"],
            temp.Root,
            env);

        Assert.Equal(@"C:\tools\claude.exe", psi.FileName);
        Assert.Equal(["-p", "--system-prompt", "line1\nline2"], psi.ArgumentList.ToArray());
        Assert.Equal(temp.Root, psi.WorkingDirectory);
        Assert.False(psi.UseShellExecute);
        Assert.True(psi.CreateNoWindow);
        Assert.Equal(ProcessWindowStyle.Hidden, psi.WindowStyle);
        Assert.True(psi.RedirectStandardInput);
        Assert.True(psi.RedirectStandardOutput);
        Assert.True(psi.RedirectStandardError);
        Assert.Equal(Encoding.UTF8.WebName, psi.StandardOutputEncoding!.WebName);
        Assert.Equal(Encoding.UTF8.WebName, psi.StandardErrorEncoding!.WebName);
        Assert.Equal("value", psi.Environment["BACKSEAT_TEST_ENV"]);
        Assert.False(psi.Environment.ContainsKey("ANTHROPIC_API_KEY"));
        Assert.False(psi.Environment.ContainsKey("OPENAI_API_KEY"));
    }

    [Theory]
    [InlineData(@"C:\dir with space\claude.cmd")]
    [InlineData(@"C:\dir with space\claude.bat")]
    public void CreateStartInfo_wraps_cmd_scripts_with_comspec_and_separate_args(string script)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();

        ProcessStartInfo psi = CreateStartInfo(
            [script, "-p", "--model", "sonnet", "arg with space"],
            temp.Root);

        string expectedComspec = Environment.GetEnvironmentVariable("COMSPEC") is { Length: > 0 } comspec
            ? comspec
            : "cmd.exe";
        Assert.Equal(expectedComspec, psi.FileName);
        Assert.Empty(psi.ArgumentList);
        Assert.StartsWith("/d /s /v:off /c \"", psi.Arguments);
        Assert.Contains("\"arg with space\"", psi.Arguments);
        Assert.False(psi.UseShellExecute);
        Assert.True(psi.CreateNoWindow);
    }

    [Fact]
    public async Task CreateStartInfo_unwraps_npm_cmd_shim_and_preserves_arguments_verbatim()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        string cliPath = temp.WriteFile(
            "bin/node_modules/probe/cli.js",
            "process.stdout.write(JSON.stringify(process.argv.slice(2)));\n");
        string shimPath = temp.WriteFile(
            "bin/probe.cmd",
            "@ECHO off\r\n"
            + "GOTO start\r\n"
            + ":find_dp0\r\n"
            + "SET dp0=%~dp0\r\n"
            + "EXIT /b\r\n"
            + ":start\r\n"
            + "SETLOCAL\r\n"
            + "CALL :find_dp0\r\n"
            + "IF EXIST \"%dp0%\\node.exe\" (\r\n"
            + "  SET \"_prog=%dp0%\\node.exe\"\r\n"
            + ") ELSE (\r\n"
            + "  SET \"_prog=node\"\r\n"
            + "  SET PATHEXT=%PATHEXT:;.JS;=;%\r\n"
            + ")\r\n"
            + "endLocal & goto #_undefined_# 2>NUL || title %COMSPEC% & \"%_prog%\"  \"%dp0%\\node_modules\\probe\\cli.js\" %*\r\n");
        string tricky = "line1\nline2\r\nline3 %PATH% ^ & | \"quoted\" 'single'";

        ProcessStartInfo psi = CreateStartInfo(
            [shimPath, "--prompt", tricky, "--tag", "two words"],
            temp.Root);

        Assert.False(
            string.Equals("cmd.exe", Path.GetFileName(psi.FileName), StringComparison.OrdinalIgnoreCase));
        Assert.True(
            string.Equals("node.exe", Path.GetFileName(psi.FileName), StringComparison.OrdinalIgnoreCase),
            psi.FileName);
        Assert.Equal(
            [cliPath, "--prompt", tricky, "--tag", "two words"],
            psi.ArgumentList.ToArray());

        using Process process = Process.Start(psi)!;
        process.StandardInput.Close();
        string stdout = await process.StandardOutput.ReadToEndAsync();
        string stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(process.ExitCode == 0, stderr);

        using JsonDocument doc = JsonDocument.Parse(stdout);
        string[] received = doc.RootElement
            .EnumerateArray()
            .Select(item => item.GetString() ?? string.Empty)
            .ToArray();
        Assert.Equal(["--prompt", tricky, "--tag", "two words"], received);
    }

    [Fact]
    public async Task CreateStartInfo_escapes_cmd_metacharacters_for_generic_scripts()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        string scriptPath = temp.WriteFile(
            "echo-args.cmd",
            "@echo off\r\n"
            + "setlocal enabledelayedexpansion\r\n"
            + "set \"a1=%~1\"\r\n"
            + "set \"a2=%~2\"\r\n"
            + "set \"a3=%~3\"\r\n"
            + "set \"a4=%~4\"\r\n"
            + "set \"a5=%~5\"\r\n"
            + "set \"a6=%~6\"\r\n"
            + "echo [!a1!]\r\n"
            + "echo [!a2!]\r\n"
            + "echo [!a3!]\r\n"
            + "echo [!a4!]\r\n"
            + "echo [!a5!]\r\n"
            + "echo [!a6!]\r\n");
        string[] args = ["a&b", "a|b", "x^y", "%TEMP%", "space arg", "a&echo INJECTED"];
        ProcessStartInfo psi = CreateStartInfo([scriptPath, .. args], temp.Root);

        Assert.Equal(
            Environment.GetEnvironmentVariable("COMSPEC") is { Length: > 0 } comspec
                ? comspec
                : "cmd.exe",
            psi.FileName);

        using Process process = Process.Start(psi)!;
        process.StandardInput.Close();
        string stdout = await process.StandardOutput.ReadToEndAsync();
        string stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(process.ExitCode == 0, stderr);

        string[] lines = stdout
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .TrimEnd('\n')
            .Split('\n');
        Assert.Equal(args.Select(arg => "[" + arg + "]").ToArray(), lines);
        Assert.False(File.Exists(temp.Combine("owned.txt")));
    }

    [Fact]
    public async Task DrainStderr_bounds_tail_and_formats_last_five_lines()
    {
        string input = string.Join("\n", Enumerable.Range(1, 50).Select(i => $"line {i}")) + "\n";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var tail = new Queue<string>();
        object gate = new();

        MethodInfo drainMethod = HostType.GetMethod(
            "DrainStderrAsync",
            BindingFlags.Public | BindingFlags.Static)!;
        var task = (Task)drainMethod.Invoke(
            null,
            [reader, tail, gate, CancellationToken.None])!;
        await task;

        Assert.Equal(40, tail.Count);
        Assert.Equal("line 11", tail.Peek());

        MethodInfo formatMethod = HostType.GetMethod(
            "FormatStderrTail",
            BindingFlags.Public | BindingFlags.Static)!;
        string formatted = (string)formatMethod.Invoke(null, [tail, gate])!;
        Assert.Equal(
            "line 46 | line 47 | line 48 | line 49 | line 50",
            formatted);

        MethodInfo withStderrMethod = HostType.GetMethod(
            "WithStderr",
            BindingFlags.Public | BindingFlags.Static)!;
        string message = (string)withStderrMethod.Invoke(null, ["boom", tail, gate])!;
        Assert.Equal("boom; stderr: " + formatted, message);
    }

    [Fact]
    public async Task DrainStderr_truncates_overlong_lines()
    {
        string longLine = new('x', 600);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(longLine + "\n"));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var tail = new Queue<string>();
        object gate = new();
        MethodInfo drainMethod = HostType.GetMethod(
            "DrainStderrAsync",
            BindingFlags.Public | BindingFlags.Static)!;

        await (Task)drainMethod.Invoke(null, [reader, tail, gate, CancellationToken.None])!;

        Assert.Equal(500, Assert.Single(tail).Length);
    }

    [Fact]
    public async Task ReadLineAsync_rejects_lines_over_limit()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("0123456789\n"));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        MethodInfo readMethod = HostType.GetMethod(
            "ReadLineAsync",
            BindingFlags.Public | BindingFlags.Static)!;

        Task<string?> task = (Task<string?>)readMethod.Invoke(
            null,
            [reader, 5, CancellationToken.None])!;

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(() => task);
        Assert.Contains("exceeded 5 characters", error.Message);
    }

    [Fact]
    public async Task ReadLineAsync_aborts_over_limit_line_without_newline()
    {
        string input = new('x', 200_000);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        MethodInfo readMethod = HostType.GetMethod(
            "ReadLineAsync",
            BindingFlags.Public | BindingFlags.Static)!;

        Task<string?> task = (Task<string?>)readMethod.Invoke(
            null,
            [reader, 32, CancellationToken.None])!;

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(
            () => task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("exceeded 32 characters", error.Message);
        Assert.True(
            stream.Position < 64 * 1024,
            $"StreamReader consumed {stream.Position} bytes before aborting");
    }

    [Fact]
    public async Task DrainStderrAsync_caps_overlong_line_without_newline()
    {
        string input = new('y', 50_000);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var tail = new Queue<string>();
        object gate = new();
        MethodInfo drainMethod = HostType.GetMethod(
            "DrainStderrAsync",
            BindingFlags.Public | BindingFlags.Static)!;

        Task task = (Task)drainMethod.Invoke(
            null,
            [reader, tail, gate, CancellationToken.None])!;
        await task.WaitAsync(TimeSpan.FromSeconds(5));

        string line = Assert.Single(tail);
        Assert.Equal(500, line.Length);
        Assert.Equal(new string('y', 500), line);
        Assert.Equal(stream.Length, stream.Position);
    }

    [Fact]
    public async Task KillTree_terminates_a_running_process()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var process = new System.Diagnostics.Process
        {
            StartInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c ping -n 30 127.0.0.1 > nul",
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        Assert.True(process.Start());

        MethodInfo killMethod = HostType.GetMethod(
            "KillTree",
            BindingFlags.Public | BindingFlags.Static)!;
        killMethod.Invoke(null, [process]);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await process.WaitForExitAsync(cts.Token);
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task RunCaptureAsync_captures_bounded_stdout_stderr_and_exit_code()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        string script = temp.WriteFile(
            "probe.cmd",
            "@echo off\r\n"
            + "echo out-line\r\n"
            + "echo err-line 1>&2\r\n"
            + "exit /b 3\r\n");

        CliProcessCaptureResult result = await RunCaptureAsync(
            [script],
            temp.Root,
            TimeSpan.FromSeconds(10),
            maxOutputBytes: 5,
            maxErrorBytes: 4);

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("out-l", result.StandardOutput);
        Assert.Equal("err-", result.StandardError);
        Assert.True(result.StandardOutputTruncated);
        Assert.True(result.StandardErrorTruncated);
        Assert.False(result.TimedOut);
        Assert.False(result.Canceled);
    }

    [Fact]
    public async Task RunCaptureAsync_timeout_and_cancellation_kill_process_tree()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        string script = temp.WriteFile(
            "sleep.cmd",
            "@echo off\r\n"
            + "ping -n 30 127.0.0.1 > nul\r\n");

        Stopwatch timed = Stopwatch.StartNew();
        CliProcessCaptureResult timeout = await RunCaptureAsync(
            [script],
            temp.Root,
            TimeSpan.FromMilliseconds(250));
        timed.Stop();

        Assert.True(timeout.TimedOut);
        Assert.False(timeout.Canceled);
        Assert.True(timed.Elapsed < TimeSpan.FromSeconds(5), $"Timeout took {timed.Elapsed}");

        using var caller = new CancellationTokenSource();
        string readyPath = temp.Combine("cancel-ready.marker");
        string cancelScript = temp.WriteFile(
            "cancel-sleep.cmd",
            "@echo off\r\n"
            + $"echo ready> \"{readyPath}\"\r\n"
            + "ping -n 30 127.0.0.1 > nul\r\n");
        Task<CliProcessCaptureResult> canceledRun = RunCaptureAsync(
            [cancelScript],
            temp.Root,
            TimeSpan.FromSeconds(10),
            caller.Token);
        await WaitForFileAsync(readyPath, TimeSpan.FromSeconds(10));
        caller.Cancel();
        CliProcessCaptureResult canceled = await canceledRun.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(canceled.Canceled);
        Assert.False(canceled.TimedOut);
    }

    [Fact]
    public async Task RunCaptureAsync_canceled_token_returns_without_starting()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        CliProcessCaptureResult result = await RunCaptureAsync(
            ["does-not-exist-backseat-probe.exe"],
            Path.GetTempPath(),
            TimeSpan.FromSeconds(5),
            cts.Token);

        Assert.True(result.Canceled);
        Assert.False(result.TimedOut);
        Assert.Equal(-1, result.ExitCode);
        Assert.Equal("", result.StandardOutput);
        Assert.Equal("", result.StandardError);
    }
}

public sealed class CliSessionSetupTests
{
    [Fact]
    public void PrepareSpawn_stages_shim_env_and_prompt_parts_and_close_cleans_up()
    {
        using var temp = new TempDirectory();
        string memCli = temp.WriteFile("backseat-mem.cmd", "@echo off\r\n");
        var memory = new FakeMemoryService();
        var setup = new CliSessionSetup(
            memory,
            () => "http://127.0.0.1:4321",
            "tok-123",
            new MemoryConfig { Enabled = true },
            memCli);
        var profile = AgyTestSupport.TestProfile("poe2");
        string workdir = temp.Combine("work");

        AgySpawnPlan plan = setup.PrepareSpawn(workdir, profile);

        string shim = Path.GetFullPath(Path.Combine(
            workdir,
            ".backseat",
            "bin",
            $"backseat-mem-{plan.SessionId}.cmd"));
        string inbox = Path.GetFullPath(Path.Combine(workdir, ".backseat", "inbox"));
        Assert.True(File.Exists(shim));
        Assert.True(Directory.Exists(inbox));
        Assert.True(Directory.Exists(Path.Combine(workdir, ".agents", "skills")));

        Assert.Equal(plan.SessionId, setup.Environment["BACKSEAT_SESSION_ID"]);
        Assert.Equal("http://127.0.0.1:4321", setup.Environment["BACKSEAT_MEM_URL"]);
        Assert.Equal("tok-123", setup.Environment["BACKSEAT_MEM_TOKEN"]);
        Assert.Equal(profile.Key, setup.Environment["BACKSEAT_PROFILE"]);
        Assert.Equal(inbox, setup.Environment["BACKSEAT_INBOX"]);
        Assert.Equal(shim, setup.Environment["BACKSEAT_MEM_SHIM"]);
        Assert.Contains(shim, setup.Environment["BACKSEAT_MEM_SHELL_HINT"]);
        Assert.Contains("apply", setup.Environment["BACKSEAT_MEM_SHELL_HINT"]);

        IReadOnlyList<string> promptParts = setup.SystemPromptParts(profile);
        Assert.Contains(
            promptParts,
            part => part.Contains("Memory tool shim invocation on Windows:", StringComparison.Ordinal)
                && part.Contains(shim, StringComparison.Ordinal)
                && part.Contains("read_only memory tools", StringComparison.Ordinal));
        Assert.Contains(
            promptParts,
            part => part.Contains("[CHARACTER MEMORY", StringComparison.Ordinal));
        Assert.Contains(
            memory.Bound,
            item => item.SessionId == plan.SessionId && item.ProfileKey == profile.Key);

        setup.OnSessionClosed(plan.SessionId);

        Assert.False(File.Exists(shim));
        Assert.False(File.Exists(Path.Combine(workdir, ".backseat", $"agy-settings-{plan.SessionId}.json")));
    }
}
