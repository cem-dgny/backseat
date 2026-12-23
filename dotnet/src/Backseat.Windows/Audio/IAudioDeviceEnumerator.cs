namespace Backseat.Windows.Audio;

public enum AudioEndpointFlow
{
    Capture,
    Render,
}

public enum AudioEndpointRole
{
    Console,
    Multimedia,
    Communications,
}

/// <summary>
/// A Windows Core Audio endpoint as reported by the device enumerator seam.
/// </summary>
public sealed record AudioEndpoint
{
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string HostApiName { get; init; } = "";

    public AudioEndpointFlow Flow { get; init; }
}

public interface IAudioDeviceEnumerator : IDisposable
{
    IReadOnlyList<AudioEndpoint> Enumerate(AudioEndpointFlow flow);

    AudioEndpoint? GetDefault(AudioEndpointFlow flow, AudioEndpointRole role);
}

public sealed record AudioDeviceSelection(AudioEndpoint? Endpoint, bool IsDefault);

public sealed class AudioDeviceNotFoundException : Exception
{
    public AudioDeviceNotFoundException(string query, AudioEndpointFlow flow, IReadOnlyList<string> available)
        : base(FormatMessage(query, flow, available))
    {
        Query = query;
        Flow = flow;
    }

    public string Query { get; }

    public AudioEndpointFlow Flow { get; }

    private static string FormatMessage(string query, AudioEndpointFlow flow, IReadOnlyList<string> available)
    {
        string kind = flow == AudioEndpointFlow.Capture ? "input" : "output";
        string names = available is { Count: > 0 } ? string.Join(", ", available) : "none";
        return $"No {kind} audio device matching '{query}'. Available {kind} devices: {names}";
    }
}

/// <summary>
/// WASAPI device filtering and name resolution helpers shared by enumeration,
/// recorder, and player.
/// </summary>
public static class WasapiDevices
{
    public const string DefaultHostApiName = "Windows WASAPI";

    private static readonly string[] HostApiPreference = ["MME", "Windows DirectSound", "Windows WASAPI"];

    public static bool IsUnusableHostApiName(string? hostApiName) =>
        !string.IsNullOrWhiteSpace(hostApiName) &&
        hostApiName.Contains("wdm-ks", StringComparison.OrdinalIgnoreCase);

    public static bool IsUnusableEndpoint(AudioEndpoint? endpoint)
    {
        if (endpoint is null)
        {
            return true;
        }

        return IsUnusableHostApiName(endpoint.HostApiName) || IsUnusableHostApiName(endpoint.Name);
    }

    public static IReadOnlyList<AudioEndpoint> UsableEndpoints(IEnumerable<AudioEndpoint> endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var result = new List<AudioEndpoint>();
        foreach (AudioEndpoint endpoint in endpoints)
        {
            if (IsUnusableEndpoint(endpoint))
            {
                continue;
            }

            result.Add(endpoint);
        }

        return result;
    }

    /// <summary>
    /// Resolves a configured device name against the given endpoints. An empty
    /// query selects the supplied default endpoint. Exact case-insensitive
    /// matches win over substring matches; ties prefer the default host API,
    /// then MME, DirectSound, WASAPI, and finally enumeration order.
    /// </summary>
    public static AudioDeviceSelection Resolve(
        IReadOnlyList<AudioEndpoint> endpoints,
        string? query,
        AudioEndpointFlow flow,
        AudioEndpoint? defaultEndpoint = null,
        string? defaultHostApiName = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        string trimmed = (query ?? "").Trim();
        if (trimmed.Length == 0)
        {
            return new AudioDeviceSelection(defaultEndpoint, true);
        }

        var candidates = new List<(int Index, AudioEndpoint Endpoint)>();
        for (int i = 0; i < endpoints.Count; i++)
        {
            AudioEndpoint? endpoint = endpoints[i];
            if (IsUnusableEndpoint(endpoint))
            {
                continue;
            }

            candidates.Add((i, endpoint!));
        }

        var exact = new List<(int Index, AudioEndpoint Endpoint)>();
        foreach ((int Index, AudioEndpoint Endpoint) candidate in candidates)
        {
            if (string.Equals(
                    candidate.Endpoint.Name.Trim(),
                    trimmed,
                    StringComparison.OrdinalIgnoreCase))
            {
                exact.Add(candidate);
            }
        }

        List<(int Index, AudioEndpoint Endpoint)> matches = exact;
        if (matches.Count == 0)
        {
            matches = [];
            foreach ((int Index, AudioEndpoint Endpoint) candidate in candidates)
            {
                if (candidate.Endpoint.Name.Trim().Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(candidate);
                }
            }
        }

        if (matches.Count == 0)
        {
            string[] available = candidates
                .Select(candidate => candidate.Endpoint.Name.Trim())
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            throw new AudioDeviceNotFoundException(trimmed, flow, available);
        }

        string effectiveDefaultHostApi = string.IsNullOrWhiteSpace(defaultHostApiName)
            ? DefaultHostApiName
            : defaultHostApiName.Trim();
        (int Index, AudioEndpoint Endpoint) best = matches[0];
        int bestRank = HostApiRank(best.Endpoint, effectiveDefaultHostApi);
        for (int i = 1; i < matches.Count; i++)
        {
            (int Index, AudioEndpoint Endpoint) candidate = matches[i];
            int rank = HostApiRank(candidate.Endpoint, effectiveDefaultHostApi);
            if (rank < bestRank || (rank == bestRank && candidate.Index < best.Index))
            {
                best = candidate;
                bestRank = rank;
            }
        }

        return new AudioDeviceSelection(best.Endpoint, false);
    }

    private static int HostApiRank(AudioEndpoint endpoint, string defaultHostApiName)
    {
        string hostApi = (endpoint.HostApiName ?? "").Trim();
        if (hostApi.Length > 0 &&
            string.Equals(hostApi, defaultHostApiName, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        for (int i = 0; i < HostApiPreference.Length; i++)
        {
            if (string.Equals(hostApi, HostApiPreference[i], StringComparison.OrdinalIgnoreCase))
            {
                return 1 + i;
            }
        }

        return 1 + HostApiPreference.Length;
    }
}
