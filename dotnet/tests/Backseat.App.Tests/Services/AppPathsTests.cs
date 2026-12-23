using System.IO;
using Backseat.App.Services;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class AppPathsTests
{
    [Fact]
    public void ResolveAppDataRoot_prefers_local_app_data()
    {
        string root = AppPaths.ResolveAppDataRoot(
            localAppData: "C:\\LocalAppData",
            userProfile: "C:\\Users\\tester");

        Assert.Equal(Path.Combine("C:\\LocalAppData", "game-copilot"), root);
    }

    [Fact]
    public void ResolveAppDataRoot_falls_back_to_home_dot_directory()
    {
        string root = AppPaths.ResolveAppDataRoot(
            localAppData: string.Empty,
            userProfile: "C:\\Users\\tester");

        Assert.Equal(Path.Combine("C:\\Users\\tester", ".game-copilot"), root);
        Assert.Equal(
            Path.Combine("C:\\Users\\tester", ".game-copilot", "logs"),
            AppPaths.ResolveLogsDirectory(localAppData: string.Empty, userProfile: "C:\\Users\\tester"));
    }

    [Fact]
    public void AppPaths_derives_expected_subdirectories()
    {
        Assert.EndsWith(Path.Combine("logs", "backseat.log"), AppPaths.LogFilePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("backseat.log", Path.GetFileName(AppPaths.LogFilePath));
        Assert.Equal("crash.log", Path.GetFileName(AppPaths.CrashLogPath));
        Assert.Equal("session_workdir", Path.GetFileName(AppPaths.SessionWorkdir));
        Assert.Equal("whisper", Path.GetFileName(AppPaths.WhisperModelsDirectory));
        Assert.Equal("kokoro", Path.GetFileName(AppPaths.KokoroModelsDirectory));
    }
}
