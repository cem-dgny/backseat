using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class CliBinaryResolverTests
{
    private static Dictionary<string, string?> WindowsEnvironment(TempDirectory temp, string path = "")
        => new(StringComparer.OrdinalIgnoreCase)
        {
            ["LOCALAPPDATA"] = temp.Combine("local"),
            ["APPDATA"] = temp.Combine("appdata"),
            ["USERPROFILE"] = temp.Combine("home"),
            ["HOME"] = temp.Combine("home"),
            ["PATH"] = path,
            ["PATHEXT"] = ".EXE;.CMD",
        };

    private static string CreateStub(TempDirectory temp, string relativePosixPath)
    {
        string full = temp.Root;
        foreach (string segment in relativePosixPath.Split('/'))
        {
            full = Path.Combine(full, segment);
        }

        string? directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(full, "stub");
        return full;
    }

    [Fact]
    public void Resolve_expands_environment_variables_and_tilde_in_explicit_paths()
    {
        using var temp = new TempDirectory();
        string customDir = temp.CreateDirectory("custom");
        var environment = WindowsEnvironment(temp);
        environment["CUSTOM_AGY_DIR"] = customDir;

        string explicitPath = CliBinaryResolver.Resolve(
            "agy",
            @"%CUSTOM_AGY_DIR%\agy.exe",
            environment,
            isWindows: true);
        Assert.Equal(Path.Combine(customDir, "agy.exe"), explicitPath);

        string bracePath = CliBinaryResolver.Resolve(
            "agy",
            "${CUSTOM_AGY_DIR}/agy.exe",
            environment,
            isWindows: true);
        Assert.Equal(customDir + "/agy.exe", bracePath);

        string dollarPath = CliBinaryResolver.Resolve(
            "agy",
            @"$CUSTOM_AGY_DIR\agy.exe",
            environment,
            isWindows: true);
        Assert.Equal(Path.Combine(customDir, "agy.exe"), dollarPath);

        string tildePath = CliBinaryResolver.Resolve("agy", "~/tools/agy.exe", environment, isWindows: true);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(temp.Combine("home"), "tools", "agy.exe")),
            Path.GetFullPath(tildePath));
    }

    [Fact]
    public void Resolve_returns_empty_for_empty_inputs()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string?> environment = WindowsEnvironment(temp);

        Assert.Equal("", CliBinaryResolver.Resolve("", null, environment, isWindows: true));
        Assert.Equal("", CliBinaryResolver.Resolve("agy", "", environment, isWindows: true));
        Assert.Equal("", CliBinaryResolver.Resolve("   ", null, environment, isWindows: true));
    }

    [Theory]
    [InlineData("claude.exe")]
    [InlineData("claude.cmd")]
    public void Resolve_finds_executable_on_path_with_pathext(string fileName)
    {
        using var temp = new TempDirectory();
        string binDir = temp.CreateDirectory("bin");
        string expected = Path.Combine(binDir, fileName);
        File.WriteAllText(expected, "stub");
        Dictionary<string, string?> environment = WindowsEnvironment(temp, path: binDir);

        string resolved = CliBinaryResolver.Resolve("claude", null, environment, isWindows: true);

        Assert.Equal(Path.GetFullPath(expected), resolved, ignoreCase: true);
    }

    [Fact]
    public void Resolve_retries_with_expanded_variables_inside_path()
    {
        using var temp = new TempDirectory();
        string expected = CreateStub(temp, "root/bin/omp.exe");
        Dictionary<string, string?> environment = WindowsEnvironment(temp, path: @"%OMP_BIN_ROOT%\bin");
        environment["OMP_BIN_ROOT"] = temp.Combine("root");

        string resolved = CliBinaryResolver.Resolve("omp", null, environment, isWindows: true);

        Assert.Equal(Path.GetFullPath(expected), Path.GetFullPath(resolved), ignoreCase: true);
    }

    [Fact]
    public void Resolve_prefers_path_binary_over_install_candidates()
    {
        using var temp = new TempDirectory();
        string onPath = CreateStub(temp, "bin/agy.exe");
        CreateStub(temp, "local/agy/bin/agy.exe");
        Dictionary<string, string?> environment = WindowsEnvironment(temp, path: temp.Combine("bin"));

        string resolved = CliBinaryResolver.Resolve("agy", null, environment, isWindows: true);

        Assert.Equal(Path.GetFullPath(onPath), Path.GetFullPath(resolved), ignoreCase: true);
    }

    [Theory]
    [InlineData("agy", "local/agy/bin/agy.exe")]
    [InlineData("agy", "home/AppData/Local/agy/bin/agy.exe")]
    [InlineData("agy", "local/Programs/Antigravity/bin/agy.cmd")]
    [InlineData("agy", "local/Programs/Antigravity/bin/agy.exe")]
    [InlineData("agy", "home/AppData/Local/Programs/Antigravity/bin/agy.cmd")]
    [InlineData("agy", "home/AppData/Local/Programs/Antigravity/bin/agy.exe")]
    [InlineData("agy", "home/.local/bin/agy.exe")]
    [InlineData("agy", "appdata/npm/agy.cmd")]
    [InlineData("claude", "home/.local/bin/claude.exe")]
    [InlineData("claude", "appdata/npm/claude.cmd")]
    [InlineData("claude", "local/Programs/Claude/claude.exe")]
    [InlineData("omp", "local/omp/omp.exe")]
    [InlineData("omp", "home/.local/bin/omp.exe")]
    [InlineData("omp", "appdata/npm/omp.cmd")]
    [InlineData("omp", "home/.bun/bin/omp.exe")]
    [InlineData("codex", "home/.local/bin/codex.exe")]
    [InlineData("codex", "appdata/npm/codex.cmd")]
    [InlineData("codex", "local/Programs/codex/codex.exe")]
    [InlineData("codex", "home/.bun/bin/codex.exe")]
    public void Resolve_falls_back_to_provider_install_candidates(string binaryName, string relativePath)
    {
        using var temp = new TempDirectory();
        string expected = CreateStub(temp, relativePath);
        Dictionary<string, string?> environment = WindowsEnvironment(temp);

        string resolved = CliBinaryResolver.Resolve(binaryName, null, environment, isWindows: true);

        Assert.Equal(Path.GetFullPath(expected), Path.GetFullPath(resolved), ignoreCase: true);
    }

    [Theory]
    [InlineData("appdata/npm/customcli.cmd")]
    [InlineData("home/.local/bin/customcli.exe")]
    [InlineData("home/.bun/bin/customcli.exe")]
    [InlineData("local/Programs/customcli/customcli.exe")]
    public void Resolve_falls_back_to_generic_install_candidates(string relativePath)
    {
        using var temp = new TempDirectory();
        string expected = CreateStub(temp, relativePath);
        Dictionary<string, string?> environment = WindowsEnvironment(temp);

        string resolved = CliBinaryResolver.Resolve("customcli", null, environment, isWindows: true);

        Assert.Equal(Path.GetFullPath(expected), Path.GetFullPath(resolved), ignoreCase: true);
    }

    [Fact]
    public void Resolve_keys_fallback_by_binary_name_stripping_exe_and_cmd()
    {
        using var temp = new TempDirectory();
        string agy = CreateStub(temp, "local/agy/bin/agy.exe");
        string claude = CreateStub(temp, "appdata/npm/claude.cmd");
        Dictionary<string, string?> environment = WindowsEnvironment(temp);

        Assert.Equal(
            Path.GetFullPath(agy),
            Path.GetFullPath(CliBinaryResolver.Resolve("agy.exe", null, environment, isWindows: true)),
            ignoreCase: true);
        Assert.Equal(
            Path.GetFullPath(agy),
            Path.GetFullPath(CliBinaryResolver.Resolve("agy", "agy.cmd", environment, isWindows: true)),
            ignoreCase: true);
        Assert.Equal(
            Path.GetFullPath(claude),
            Path.GetFullPath(CliBinaryResolver.Resolve("claude.cmd", null, environment, isWindows: true)),
            ignoreCase: true);
    }

    [Fact]
    public void Resolve_returns_command_name_when_nothing_found()
    {
        using var temp = new TempDirectory();
        Dictionary<string, string?> environment = WindowsEnvironment(temp);

        Assert.Equal("claude", CliBinaryResolver.Resolve("claude", null, environment, isWindows: true));
        Assert.Equal("agy", CliBinaryResolver.Resolve("agy", null, environment, isWindows: true));
        Assert.Equal("omp", CliBinaryResolver.Resolve("omp", null, environment, isWindows: false));
        Assert.Equal("codex", AgyBinaryResolver.Resolve("codex", environment, isWindows: true));
    }

    [Fact]
    public void AgyBinaryResolver_delegates_resolution_and_fallback()
    {
        using var temp = new TempDirectory();
        string expected = CreateStub(temp, "local/agy/bin/agy.exe");
        Dictionary<string, string?> environment = WindowsEnvironment(temp);

        string resolved = AgyBinaryResolver.Resolve("agy", environment, isWindows: true);

        Assert.Equal(Path.GetFullPath(expected), Path.GetFullPath(resolved), ignoreCase: true);
        Assert.Equal("", AgyBinaryResolver.Resolve(null, environment, isWindows: true));
        Assert.Equal("", AgyBinaryResolver.Resolve("", environment, isWindows: true));
    }
}
