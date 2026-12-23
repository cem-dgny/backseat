namespace Backseat.Core.Llm;

public sealed record ProviderAvailability(
    string Provider,
    string Label,
    bool Installed,
    string ResolvedPath,
    string StatusText);

public interface ICliProviderDetector
{
    ProviderAvailability Detect(string providerKey);

    IReadOnlyList<ProviderAvailability> DetectAll();
}

/// <summary>
/// Fast, synchronous availability check for the subscription CLIs. Performs
/// only path resolution and file existence checks; it never spawns a process.
/// </summary>
public sealed class CliProviderDetector : ICliProviderDetector
{
    private readonly IReadOnlyDictionary<string, string?>? _environment;
    private readonly bool? _isWindows;
    private readonly Func<string, string?>? _resolveBinary;

    public CliProviderDetector(
        IReadOnlyDictionary<string, string?>? environment = null,
        bool? isWindows = null,
        Func<string, string?>? resolveBinary = null)
    {
        _environment = environment;
        _isWindows = isWindows;
        _resolveBinary = resolveBinary;
    }

    public ProviderAvailability Detect(string providerKey)
    {
        LlmProviderProfile profile = LlmProviderCatalog.ProfileFor(providerKey);
        string resolved = _resolveBinary is not null
            ? (_resolveBinary(profile.BinaryName) ?? string.Empty).Trim()
            : CliBinaryResolver.Resolve(profile.BinaryName, null, _environment, _isWindows);
        bool installed = resolved.Length > 0 && File.Exists(resolved);

        return new ProviderAvailability(
            profile.Key,
            profile.DisplayName,
            installed,
            installed ? resolved : string.Empty,
            installed ? "Installed" : "Not found on PATH");
    }

    public IReadOnlyList<ProviderAvailability> DetectAll()
    {
        var results = new List<ProviderAvailability>(LlmProviderCatalog.Providers.Count);
        foreach (LlmProviderProfile profile in LlmProviderCatalog.Providers)
        {
            results.Add(Detect(profile.Key));
        }

        return results;
    }
}
