using System.IO;
using Backseat.App.Services;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class MemCliLocatorTests
{
    [Fact]
    public void Locate_finds_debug_output_under_repository_root()
    {
        using var temp = new TempDirectory();
        string expected = temp.WriteFile("dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe", "fake");

        string? found = MemCliLocator.Locate(temp.Root, baseDirectory: temp.Combine("empty-base"));

        Assert.Equal(Path.GetFullPath(expected), found);
    }

    [Fact]
    public void Locate_prefers_explicit_path_and_app_base_directory()
    {
        using var temp = new TempDirectory();
        string explicitPath = temp.WriteFile("custom/backseat-mem.exe", "explicit");
        string baseDir = temp.Combine("app");
        Directory.CreateDirectory(baseDir);
        string alongside = temp.WriteFile("app/backseat-mem.exe", "app");

        Assert.Equal(
            Path.GetFullPath(explicitPath),
            MemCliLocator.Locate(temp.Root, explicitPath: explicitPath, baseDirectory: baseDir));
        Assert.Equal(
            Path.GetFullPath(alongside),
            MemCliLocator.Locate(temp.Root, baseDirectory: baseDir));
    }

    [Fact]
    public void Locate_skips_runtimeconfig_candidate_missing_its_assembly()
    {
        using var temp = new TempDirectory();
        string baseDir = temp.Combine("app");
        Directory.CreateDirectory(baseDir);
        temp.WriteFile("app/backseat-mem.exe", "exe");
        temp.WriteFile("app/backseat-mem.runtimeconfig.json", "{}");
        string fallback = temp.WriteFile("dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe", "fake");
        temp.WriteFile("dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.dll", "fake");

        string? found = MemCliLocator.Locate(temp.Root, baseDirectory: baseDir);

        Assert.Equal(Path.GetFullPath(fallback), found);
    }

    [Fact]
    public void Locate_rejects_explicit_incomplete_candidate()
    {
        using var temp = new TempDirectory();
        string explicitPath = temp.WriteFile("custom/backseat-mem.exe", "explicit");
        temp.WriteFile("custom/backseat-mem.runtimeconfig.json", "{}");

        Assert.Null(MemCliLocator.Locate(temp.Root, explicitPath: explicitPath));
    }

    [Fact]
    public void Locate_returns_null_when_missing()
    {
        using var temp = new TempDirectory();
        Assert.Null(MemCliLocator.Locate(temp.Root, baseDirectory: temp.Combine("none")));
        Assert.Null(MemCliLocator.Find(null, baseDirectory: temp.Combine("none")));
    }
}
