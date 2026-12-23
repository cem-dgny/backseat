using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Windows.Audio;

/// <summary>
/// Enumerates Windows WASAPI capture and render endpoints for the settings UI.
/// Enumeration failures are logged and surfaced as empty lists instead of
/// crashing the app.
/// </summary>
public sealed class WasapiDeviceService : IAudioDeviceService
{
    private readonly IAudioDeviceEnumerator _enumerator;
    private readonly ILogger _logger;

    public WasapiDeviceService(
        ILogger? logger = null,
        IAudioDeviceEnumerator? enumerator = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _enumerator = enumerator ?? new WasapiDeviceEnumerator();
    }

    public Task<DevicesResponse> GetAsync() => Task.Run(GetDevices);

    public DevicesResponse GetDevices()
    {
        try
        {
            return new DevicesResponse
            {
                Inputs = BuildDevices(AudioEndpointFlow.Capture),
                Outputs = BuildDevices(AudioEndpointFlow.Render),
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Audio device enumeration failed");
            return new DevicesResponse();
        }
    }

    private List<AudioDeviceInfo> BuildDevices(AudioEndpointFlow flow)
    {
        IReadOnlyList<AudioEndpoint> endpoints = _enumerator.Enumerate(flow);
        AudioEndpoint? defaultEndpoint = FindDefault(flow);
        var devices = new List<AudioDeviceInfo>();
        if (endpoints is null)
        {
            return devices;
        }

        for (int index = 0; index < endpoints.Count; index++)
        {
            AudioEndpoint? endpoint = endpoints[index];
            if (WasapiDevices.IsUnusableEndpoint(endpoint))
            {
                continue;
            }

            devices.Add(new AudioDeviceInfo
            {
                Index = index,
                Name = (endpoint!.Name ?? "").Trim(),
                IsDefault = MatchesDefault(endpoint, defaultEndpoint),
            });
        }

        return devices;
    }

    private AudioEndpoint? FindDefault(AudioEndpointFlow flow)
    {
        foreach (AudioEndpointRole role in new[]
                 {
                     AudioEndpointRole.Communications,
                     AudioEndpointRole.Console,
                 })
        {
            try
            {
                AudioEndpoint? endpoint = _enumerator.GetDefault(flow, role);
                if (!WasapiDevices.IsUnusableEndpoint(endpoint))
                {
                    return endpoint;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not query default {Flow} audio endpoint for {Role}", flow, role);
            }
        }

        return null;
    }

    private static bool MatchesDefault(AudioEndpoint endpoint, AudioEndpoint? defaultEndpoint)
    {
        if (defaultEndpoint is null)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(defaultEndpoint.Id) && !string.IsNullOrEmpty(endpoint.Id))
        {
            return string.Equals(defaultEndpoint.Id, endpoint.Id, StringComparison.Ordinal);
        }

        return !string.IsNullOrEmpty(endpoint.Name) &&
               string.Equals(
                   endpoint.Name.Trim(),
                   (defaultEndpoint.Name ?? "").Trim(),
                   StringComparison.OrdinalIgnoreCase);
    }
}
