using System.IO;

namespace Backseat.App.Services;

/// <summary>
/// Canonical per-user application data paths. Mirrors Python
/// <c>game_copilot</c> app-data resolution: <c>%LOCALAPPDATA%\game-copilot</c>
/// with a <c>~/.game-copilot</c> fallback.
/// </summary>
public static class AppPaths
{
    public const string AppDirectoryName = "game-copilot";

    public static string AppDataRoot => ResolveAppDataRoot();

    public static string LogsDirectory => Path.Combine(AppDataRoot, "logs");

    public static string LogFilePath => Path.Combine(LogsDirectory, "backseat.log");

    public static string CrashLogPath => Path.Combine(LogsDirectory, "crash.log");

    public static string SessionWorkdir => Path.Combine(AppDataRoot, "session_workdir");

    public static string ModelsDirectory => Path.Combine(AppDataRoot, "models");

    public static string WhisperModelsDirectory => Path.Combine(ModelsDirectory, "whisper");

    public static string KokoroModelsDirectory => Path.Combine(ModelsDirectory, "kokoro");

    public static string RuntimeDirectory => Path.Combine(AppDataRoot, "runtime");

    public static string RuntimesDirectory => Path.Combine(AppDataRoot, "runtimes");

    public static string CodexRuntimeDirectory => Path.Combine(RuntimesDirectory, "codex");

    public static string CodexExecutablePath => Path.Combine(CodexRuntimeDirectory, "codex.exe");

    public static string ResolveAppDataRoot(string? localAppData = null, string? userProfile = null)
    {
        string? local = localAppData ?? Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrWhiteSpace(local))
        {
            return Path.Combine(local, AppDirectoryName);
        }

        string? home = userProfile;
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetEnvironmentVariable("HOME");
        }

        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetEnvironmentVariable("USERPROFILE");
        }

        if (string.IsNullOrWhiteSpace(home))
        {
            home = Directory.GetCurrentDirectory();
        }

        return Path.Combine(home, "." + AppDirectoryName);
    }

    public static string ResolveLogsDirectory(string? localAppData = null, string? userProfile = null)
    {
        return Path.Combine(ResolveAppDataRoot(localAppData, userProfile), "logs");
    }
}
