using NAudio.CoreAudioApi;

namespace Backseat.Windows.Audio;

/// <summary>
/// Production <see cref="IAudioDeviceEnumerator"/> backed by the Windows
/// Core Audio <see cref="MMDeviceEnumerator"/> API. WASAPI only reports Core
/// Audio endpoints, which excludes WDM-KS duplicates and MME name truncation.
/// </summary>
public sealed class WasapiDeviceEnumerator : IAudioDeviceEnumerator
{
    public IReadOnlyList<AudioEndpoint> Enumerate(AudioEndpointFlow flow)
    {
        using var enumerator = new MMDeviceEnumerator();
        using MMDeviceCollection collection = enumerator.EnumerateAudioEndPoints(
            ToDataFlow(flow),
            DeviceState.Active);
        var endpoints = new List<AudioEndpoint>(collection.Count);
        foreach (MMDevice device in collection)
        {
            using (device)
            {
                endpoints.Add(Map(device, flow));
            }
        }

        return endpoints;
    }

    public AudioEndpoint? GetDefault(AudioEndpointFlow flow, AudioEndpointRole role)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.TryGetDefaultAudioEndpoint(ToDataFlow(flow), ToRole(role), out MMDevice? device) ||
            device is null)
        {
            return null;
        }

        try
        {
            return Map(device, flow);
        }
        finally
        {
            device.Dispose();
        }
    }

    public void Dispose()
    {
    }

    private static AudioEndpoint Map(MMDevice device, AudioEndpointFlow flow) => new()
    {
        Id = device.ID ?? "",
        Name = (device.FriendlyName ?? "").Trim(),
        HostApiName = WasapiDevices.DefaultHostApiName,
        Flow = flow,
    };

    private static DataFlow ToDataFlow(AudioEndpointFlow flow) =>
        flow == AudioEndpointFlow.Capture ? DataFlow.Capture : DataFlow.Render;

    private static Role ToRole(AudioEndpointRole role) => role switch
    {
        AudioEndpointRole.Console => Role.Console,
        AudioEndpointRole.Multimedia => Role.Multimedia,
        AudioEndpointRole.Communications => Role.Communications,
        _ => Role.Console,
    };
}
