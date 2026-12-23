using Backseat.Core.Storage;

namespace Backseat.App.Services;

/// <summary>
/// App-level repository root resolution. Delegates to the pure Core locator
/// and preserves its deterministic F5 / bin / <c>--config</c> behavior.
/// </summary>
public static class RepoRootLocator
{
    public static RepoRootResult Locate(
        IReadOnlyList<string>? args = null,
        string? currentDirectory = null,
        string? baseDirectory = null)
    {
        return Backseat.Core.Storage.RepoRootLocator.Locate(args, currentDirectory, baseDirectory);
    }

    public static string BuildErrorMessage(RepoRootNotFoundException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return $"{exception.Message}\n\n{exception.Hint}";
    }
}
