using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Storage;
using Backseat.Core.Tests.Infrastructure;

namespace Backseat.Core.Tests.Guides;

internal static class GuideTestSupport
{
    public const string Poe2Prompt =
        "# Path of Exile 2 Copilot Profile\n\n"
        + "## Voice & Response Style\n"
        + "Answer in short spoken sentences.\n\n"
        + "## Active Build: [1.0] ED Contagion Lich League Starter (by DEADRABB1T)\n"
        + "- Essence Drain\n";

    public const string GeneralPrompt =
        "# General Gaming Copilot Profile\n\n"
        + "## Voice & Response Style\n"
        + "Answer in short spoken sentences.\n";

    public const string BaseWithBuild =
        "# Custom Base Header\n\n"
        + "## Voice & Response Style\n"
        + "Old voice rules.\n\n"
        + "## Active Build: Old Build\n"
        + "Old body.\n";

    public static string ReadFixture(string fileName)
    {
        RepoRootResult repo = RepoRootLocator.Locate(
            currentDirectory: AppContext.BaseDirectory,
            baseDirectory: AppContext.BaseDirectory);
        string path = Path.Combine(
            repo.RepositoryRoot,
            "dotnet",
            "tests",
            "Backseat.Core.Tests",
            "Fixtures",
            "Guides",
            fileName);
        return File.ReadAllText(path)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);
    }

    public static Dictionary<string, GameProfile> CreateProfiles()
    {
        return new Dictionary<string, GameProfile>(StringComparer.Ordinal)
        {
            ["poe2"] = new GameProfile("poe2", "Path of Exile 2")
            {
                PromptFile = "profiles/poe2.md",
            },
            ["general"] = new GameProfile("general", "General Gaming")
            {
                PromptFile = "profiles/general.md",
            },
        };
    }

    public static GuideStore CreateStore(
        TempDirectory temp,
        Dictionary<string, GameProfile>? profiles = null,
        IClock? clock = null,
        Func<string, string, Task>? onPromptUpdated = null,
        IAtomicFileStore? fileStore = null)
    {
        return new GuideStore(
            temp.Root,
            profiles ?? CreateProfiles(),
            fileStore,
            clock,
            onPromptUpdated);
    }
}

internal sealed class FakeClock : IClock
{
    public double UnixSecondsValue { get; set; } = 1000.0;

    public double MonotonicSeconds => UnixSecondsValue;

    public double UnixSeconds => UnixSecondsValue;

    public DateTimeOffset UtcNow => DateTimeOffset.FromUnixTimeMilliseconds((long)(UnixSecondsValue * 1000));
}

internal sealed class RecordingFileStore : IAtomicFileStore
{
    public List<(string Path, string Content)> Writes { get; } = [];

    public void WriteText(string path, string content)
    {
        Writes.Add((path, content));
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, content);
    }
}
