using Backseat.Core.Storage;
using Xunit;

namespace Backseat.Core.Tests.Infrastructure;

public sealed class RepoRootLocatorTests
{
    [Fact]
    public void Config_toml_marker_wins_when_walking_ancestors()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("config.toml", "[hotkeys]\n");
        string nested = temp.CreateDirectory("dotnet", "src", "Backseat.App", "bin", "Debug", "net10.0-windows");

        RepoRootResult result = RepoRootLocator.Locate(
            currentDirectory: nested,
            baseDirectory: nested);

        Assert.Equal(Path.GetFullPath(temp.Root), result.RepositoryRoot);
        Assert.Equal(Path.Combine(Path.GetFullPath(temp.Root), "config.toml"), result.ConfigPath);
        Assert.False(result.FromExplicitConfig);
    }

    [Fact]
    public void Src_game_copilot_and_profiles_marker_is_accepted()
    {
        using var temp = new TempDirectory();
        temp.CreateDirectory("src", "game_copilot");
        temp.CreateDirectory("profiles");
        string nested = temp.CreateDirectory("dotnet", "tests", "SomeTests", "bin", "Debug", "net10.0");

        RepoRootResult result = RepoRootLocator.Locate(
            currentDirectory: nested,
            baseDirectory: nested);

        Assert.Equal(Path.GetFullPath(temp.Root), result.RepositoryRoot);
    }

    [Fact]
    public void Config_example_without_profiles_is_not_a_marker()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("config.toml", "[hotkeys]\n");
        string exampleOnly = temp.CreateDirectory("example-only");
        temp.WriteFile("example-only/config.example.toml", "[hotkeys]\n");
        string nested = temp.CreateDirectory(
            "example-only",
            "dotnet",
            "src",
            "Backseat.App",
            "bin",
            "Debug",
            "net10.0-windows");

        RepoRootResult result = RepoRootLocator.Locate(
            currentDirectory: nested,
            baseDirectory: nested);

        Assert.Equal(Path.GetFullPath(temp.Root), result.RepositoryRoot);
        Assert.Contains(Path.GetFullPath(exampleOnly), result.CheckedDirectories);
    }

    [Fact]
    public void Explicit_config_argument_skips_ancestor_search()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("config.example.toml", "[hotkeys]\n");
        temp.CreateDirectory("profiles");
        string customConfig = temp.WriteFile("elsewhere/custom.toml", "[hotkeys]\n");

        RepoRootResult result = RepoRootLocator.Locate(
            args: ["--config", "elsewhere/custom.toml"],
            currentDirectory: temp.Root,
            baseDirectory: temp.Root);

        string expectedConfig = Path.GetFullPath(customConfig);
        string expectedRoot = Path.GetDirectoryName(expectedConfig)!;
        Assert.Equal(expectedConfig, result.ConfigPath);
        Assert.Equal(expectedRoot, result.RepositoryRoot);
        Assert.True(result.FromExplicitConfig);
        Assert.Equal([expectedRoot], result.CheckedDirectories);
    }

    [Fact]
    public void Explicit_config_equals_form_is_supported()
    {
        using var temp = new TempDirectory();
        string customConfig = temp.WriteFile("configs/custom.toml", "[hotkeys]\n");

        RepoRootResult result = RepoRootLocator.Locate(
            args: [$"--config={customConfig}"],
            currentDirectory: temp.Root,
            baseDirectory: temp.Root);

        Assert.Equal(Path.GetFullPath(customConfig), result.ConfigPath);
        Assert.True(result.FromExplicitConfig);
    }

    [Fact]
    public void Explicit_config_without_path_throws_argument_exception()
    {
        using var temp = new TempDirectory();

        Assert.Throws<ArgumentException>(() =>
            RepoRootLocator.Locate(args: ["--config"], currentDirectory: temp.Root, baseDirectory: temp.Root));
        Assert.Throws<ArgumentException>(() =>
            RepoRootLocator.Locate(args: ["--config="], currentDirectory: temp.Root, baseDirectory: temp.Root));
    }

    [Fact]
    public void Current_directory_candidate_beats_base_directory_candidate()
    {
        using var temp = new TempDirectory();
        string currentRoot = temp.CreateDirectory("current");
        File.WriteAllText(Path.Combine(currentRoot, "config.toml"), "");
        string baseRoot = temp.CreateDirectory("base");
        File.WriteAllText(Path.Combine(baseRoot, "config.toml"), "");

        RepoRootResult result = RepoRootLocator.Locate(
            currentDirectory: currentRoot,
            baseDirectory: baseRoot);

        Assert.Equal(Path.GetFullPath(currentRoot), result.RepositoryRoot);
    }

    [Fact]
    public void Missing_marker_reports_every_checked_directory_and_exit_code_2()
    {
        using var temp = new TempDirectory();
        string nested = temp.CreateDirectory("no-marker", "bin", "Debug", "net10.0");

        RepoRootNotFoundException error = Assert.Throws<RepoRootNotFoundException>(() =>
            RepoRootLocator.Locate(currentDirectory: nested, baseDirectory: nested));

        string fullNested = Path.GetFullPath(nested);
        Assert.Equal(fullNested, error.CheckedDirectories[0]);
        Assert.Contains(Path.GetPathRoot(fullNested)!, error.CheckedDirectories);
        Assert.Equal("Cannot locate Backseat repository root", error.Title);
        Assert.Equal(
            "Open the solution inside the game-assistant repo, run from the repo root, or pass --config <path> to config.toml.",
            error.Hint);
        Assert.Equal(2, error.ExitCode);

        foreach (string dir in error.CheckedDirectories)
        {
            Assert.Contains(dir, error.Message, StringComparison.Ordinal);
        }
    }
}
