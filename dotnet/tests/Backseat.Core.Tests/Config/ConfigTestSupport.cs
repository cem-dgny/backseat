using Microsoft.Extensions.Logging;

namespace Backseat.Core.Tests.Config;

internal static class ConfigTestSupport
{
    public static string RepoRoot
    {
        get
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "config.example.toml"))
                    && Directory.Exists(Path.Combine(directory.FullName, "profiles")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            throw new InvalidOperationException("Could not locate repository root from test output.");
        }
    }

    public static string ExampleConfigPath => Path.Combine(RepoRoot, "config.example.toml");

    public static string FixturePath(params string[] parts)
    {
        string path = Path.Combine(RepoRoot, "dotnet", "tests", "Backseat.Core.Tests", "Fixtures");
        foreach (string part in parts)
        {
            path = Path.Combine(path, part);
        }

        return path;
    }
}

internal sealed class RecordingLogger : ILogger
{
    public List<string> Messages { get; } = [];

    public IDisposable BeginScope<TState>(TState state)
        where TState : notnull
    {
        return NullScope.Instance;
    }

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Messages.Add(formatter(state, exception));
    }

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}
