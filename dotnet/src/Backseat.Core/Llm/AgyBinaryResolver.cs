namespace Backseat.Core.Llm;

/// <summary>
/// Resolves the agy executable even when Windows PATH contains unexpanded
/// %VARS% from REG_SZ entries. Mirrors Python llm/agy.py::resolve_agy_binary.
/// Delegates to <see cref="CliBinaryResolver"/>.
/// </summary>
public static class AgyBinaryResolver
{
    public static string Resolve(string? binary)
        => Resolve(binary, environment: null, isWindows: null);

    public static string Resolve(
        string? binary,
        IReadOnlyDictionary<string, string?>? environment,
        bool? isWindows = null)
        => CliBinaryResolver.Resolve(
            binaryName: binary ?? string.Empty,
            configuredBinary: null,
            environment,
            isWindows);

    public static string ExpandPath(string raw)
        => CliBinaryResolver.ExpandPath(raw);

    internal static string ExpandPath(
        string raw,
        IReadOnlyDictionary<string, string?>? environment,
        bool isWindows)
        => CliBinaryResolver.ExpandPath(raw, environment, isWindows);

    public static string? Which(string command, string? searchPath = null)
        => CliBinaryResolver.Which(command, searchPath);

    internal static string? Which(
        string command,
        string? searchPath,
        IReadOnlyDictionary<string, string?>? environment,
        bool isWindows)
        => CliBinaryResolver.Which(command, searchPath, environment, isWindows);
}
