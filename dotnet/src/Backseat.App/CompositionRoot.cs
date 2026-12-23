using Backseat.App.Services;

namespace Backseat.App;

/// <summary>
/// Builds the complete application host from CLI options and default (or
/// injected) engine implementations.
/// </summary>
public static class CompositionRoot
{
    public static AppHost Create(StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new AppHost(options);
    }

    public static AppHost Create(StartupOptions options, AppHostDependencies? dependencies)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new AppHost(options, dependencies);
    }

    public static AppHost CreateFromArgs(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return new AppHost(new StartupOptions { Args = args });
    }
}
