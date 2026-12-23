using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

[Collection("AgyBackend")]
public sealed class AgyBinaryResolverTests
{
    [Fact]
    public void Build_command_matches_verified_cli()
    {
        var cfg = new LlmConfig { Model = "gemini-4-hydrogen-low", Effort = "" };
        List<string> cmd = AgyCommand.Build(cfg);
        Assert.Equal(
            new[]
            {
                "agy",
                "--input-format",
                "stream-json",
                "--output-format",
                "stream-json",
                "--disable-slash-commands",
                "--dangerously-skip-permissions",
                "--model",
                "gemini-4-hydrogen-low",
            },
            cmd);
        Assert.DoesNotContain("-p", cmd);
        Assert.DoesNotContain("--effort", cmd);

        var withEffort = new LlmConfig { Model = "claude-sonnet-5-5", Effort = "high" };
        List<string> effortCmd = AgyCommand.Build(withEffort);
        Assert.Equal(
            new[] { "--model", "claude-sonnet-5-5", "--effort", "high" },
            effortCmd.Skip(effortCmd.Count - 4).Take(4));

        var plain = new LlmConfig { Model = "", Effort = "" };
        List<string> plainCmd = AgyCommand.Build(plain);
        Assert.DoesNotContain("--model", plainCmd);
        Assert.DoesNotContain("--effort", plainCmd);

        using var temp = new TempDirectory();
        var overrideBackend = new AgyBackend(
            cfg,
            cmdOverride: ["fake-cmd", "--arg"],
            workdir: temp.Combine("work"));
        Assert.Equal(["fake-cmd", "--arg"], overrideBackend.BuildCommand());

        var defaultBackend = new AgyBackend(plain, workdir: temp.Combine("work2"));
        Assert.Equal(plainCmd, defaultBackend.BuildCommand());
    }

    [Fact]
    public void Resolve_expands_unexpanded_path_env_vars()
    {
        using var temp = new TempDirectory();
        string binDir = temp.CreateDirectory("agy", "bin");
        string exe = Path.Combine(binDir, "agy.exe");
        File.WriteAllText(exe, "stub");
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["LOCALAPPDATA"] = temp.Root,
            ["PATH"] = @"%LOCALAPPDATA%\agy\bin",
            ["PATHEXT"] = ".EXE;.CMD",
            ["USERPROFILE"] = Path.Combine(temp.Root, "home"),
        };

        string resolved = AgyBinaryResolver.Resolve("agy", environment, isWindows: true);

        Assert.Equal(Path.GetFullPath(exe), Path.GetFullPath(resolved), ignoreCase: true);
    }

    [Fact]
    public void Resolve_falls_back_to_localappdata_and_antigravity_install_paths()
    {
        using var temp = new TempDirectory();
        string binDir = temp.CreateDirectory("agy", "bin");
        string exe = Path.Combine(binDir, "agy.exe");
        File.WriteAllText(exe, "stub");
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["LOCALAPPDATA"] = temp.Root,
            ["USERPROFILE"] = Path.Combine(temp.Root, "home"),
            ["PATH"] = "",
            ["PATHEXT"] = ".EXE;.CMD",
        };

        string resolved = AgyBinaryResolver.Resolve("agy", environment, isWindows: true);
        Assert.Equal(Path.GetFullPath(exe), Path.GetFullPath(resolved), ignoreCase: true);

        File.Delete(exe);
        string antigravityBin = temp.CreateDirectory("Programs", "Antigravity", "bin");
        string antigravityCmd = Path.Combine(antigravityBin, "agy.cmd");
        File.WriteAllText(antigravityCmd, "stub");
        resolved = AgyBinaryResolver.Resolve("agy", environment, isWindows: true);
        Assert.Equal(Path.GetFullPath(antigravityCmd), Path.GetFullPath(resolved), ignoreCase: true);
    }

    [Fact]
    public void Resolve_expands_explicit_path_and_tilde()
    {
        using var temp = new TempDirectory();
        string customDir = temp.CreateDirectory("custom");
        string home = temp.CreateDirectory("home");
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["CUSTOM_AGY_DIR"] = customDir,
            ["USERPROFILE"] = home,
            ["HOME"] = home,
        };

        string explicitPath = AgyBinaryResolver.Resolve(@"%CUSTOM_AGY_DIR%\agy.exe", environment, isWindows: true);
        Assert.Equal(Path.Combine(customDir, "agy.exe"), explicitPath);

        string tildePath = AgyBinaryResolver.Resolve("~/tools/agy.exe", environment, isWindows: true);
        Assert.Equal(Path.GetFullPath(Path.Combine(home, "tools", "agy.exe")), Path.GetFullPath(tildePath));
    }

    [Fact]
    public void Resolve_returns_input_when_no_candidate_exists()
    {
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = "",
            ["PATHEXT"] = ".EXE;.CMD",
        };

        Assert.Equal("agy", AgyBinaryResolver.Resolve("agy", environment, isWindows: true));
        Assert.Equal("", AgyBinaryResolver.Resolve("", environment, isWindows: true));
        Assert.Equal("", AgyBinaryResolver.Resolve(null, environment, isWindows: true));
    }
}
