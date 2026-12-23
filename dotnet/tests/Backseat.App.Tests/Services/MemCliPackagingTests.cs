using System.Diagnostics;
using System.IO;
using Backseat.App.Services;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class MemCliPackagingTests
{
    [Fact]
    public void Backseat_App_output_deploys_complete_memcli_runtime_and_runs_version()
    {
        string baseDirectory = AppContext.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        string configuration = new DirectoryInfo(baseDirectory).Parent?.Name ?? "Debug";
        string dotnetRoot = Path.GetFullPath(Path.Combine(
            baseDirectory,
            "..",
            "..",
            "..",
            "..",
            ".."));
        string appOutput = Path.Combine(
            dotnetRoot,
            "src",
            "Backseat.App",
            "bin",
            configuration,
            "net10.0-windows");
        string exePath = Path.Combine(appOutput, MemCliLocator.ExecutableName);
        string assemblyPath = Path.Combine(appOutput, MemCliLocator.AssemblyFileName);
        string runtimeConfigPath = Path.Combine(appOutput, MemCliLocator.RuntimeConfigFileName);

        Assert.True(File.Exists(exePath), $"Missing deployed {exePath}");
        Assert.True(File.Exists(assemblyPath), $"Missing deployed {assemblyPath}");
        Assert.True(File.Exists(runtimeConfigPath), $"Missing deployed {runtimeConfigPath}");

        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            ArgumentList = { "--version" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start {exePath}");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(10000), "Deployed backseat-mem.exe did not exit.");
        Assert.True(
            process.ExitCode == 0,
            $"backseat-mem.exe exited {process.ExitCode}. stdout={stdout} stderr={stderr}");
        Assert.Contains("backseat-mem", stdout, StringComparison.Ordinal);
    }
}
