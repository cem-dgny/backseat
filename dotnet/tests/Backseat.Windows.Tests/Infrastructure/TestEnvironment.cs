using Backseat.Core.Storage;

namespace Backseat.Windows.Tests.Infrastructure;

internal static class TestEnvironment
{
    public static string RepositoryRoot { get; } = RepoRootLocator.Locate(
        currentDirectory: AppContext.BaseDirectory,
        baseDirectory: AppContext.BaseDirectory).RepositoryRoot;
}
