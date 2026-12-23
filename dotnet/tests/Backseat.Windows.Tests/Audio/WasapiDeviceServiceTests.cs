using Backseat.Core.Contracts;
using Backseat.Windows.Audio;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Audio;

public sealed class WasapiDeviceServiceTests
{
    private static AudioEndpoint Input(string id, string name, string hostApi = WasapiDevices.DefaultHostApiName) =>
        new()
        {
            Id = id,
            Name = name,
            HostApiName = hostApi,
            Flow = AudioEndpointFlow.Capture,
        };

    private static AudioEndpoint Output(string id, string name, string hostApi = WasapiDevices.DefaultHostApiName) =>
        new()
        {
            Id = id,
            Name = name,
            HostApiName = hostApi,
            Flow = AudioEndpointFlow.Render,
        };

    [Fact]
    public void Enumerates_inputs_and_outputs_and_marks_communications_defaults()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Input("mic-1", "USB Microphone"));
        devices.Endpoints.Add(Input("mic-2", "Monitor Mic"));
        devices.Endpoints.Add(Output("spk-1", "Desk Speakers"));
        devices.Endpoints.Add(Output("spk-2", "HDMI Output"));
        devices.Defaults[(AudioEndpointFlow.Capture, AudioEndpointRole.Communications)] = devices.Endpoints[0];
        devices.Defaults[(AudioEndpointFlow.Render, AudioEndpointRole.Communications)] = devices.Endpoints[3];

        var service = new WasapiDeviceService(enumerator: devices);
        DevicesResponse response = service.GetDevices();

        Assert.Equal(2, response.Inputs.Count);
        Assert.Equal("USB Microphone", response.Inputs[0].Name);
        Assert.True(response.Inputs[0].IsDefault);
        Assert.False(response.Inputs[1].IsDefault);
        Assert.Equal(2, response.Outputs.Count);
        Assert.Equal("HDMI Output", response.Outputs[1].Name);
        Assert.True(response.Outputs[1].IsDefault);
        Assert.False(response.Outputs[0].IsDefault);
    }

    [Fact]
    public void Falls_back_to_console_default_when_communications_is_missing()
    {
        var devices = new FakeAudioDeviceEnumerator();
        AudioEndpoint mic = Input("mic-1", "USB Microphone");
        devices.Endpoints.Add(mic);
        devices.Defaults[(AudioEndpointFlow.Capture, AudioEndpointRole.Console)] = mic;

        var service = new WasapiDeviceService(enumerator: devices);
        DevicesResponse response = service.GetDevices();

        AudioDeviceInfo info = Assert.Single(response.Inputs);
        Assert.True(info.IsDefault);
        Assert.Equal(0, info.Index);
    }

    [Fact]
    public void Falls_back_to_console_default_when_communications_query_throws()
    {
        var devices = new FakeAudioDeviceEnumerator();
        AudioEndpoint mic = Input("mic-1", "USB Microphone");
        devices.Endpoints.Add(mic);
        devices.DefaultErrors[(AudioEndpointFlow.Capture, AudioEndpointRole.Communications)] =
            new InvalidOperationException("no communications endpoint");
        devices.Defaults[(AudioEndpointFlow.Capture, AudioEndpointRole.Console)] = mic;

        var logger = new TestListLogger();
        var service = new WasapiDeviceService(logger, devices);
        DevicesResponse response = service.GetDevices();

        Assert.True(Assert.Single(response.Inputs).IsDefault);
        Assert.True(logger.HasEntry(LogLevel.Debug, "default"));
    }

    [Fact]
    public void Excludes_wdm_ks_endpoints_by_host_api_and_name()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Input("mic-1", "USB Microphone"));
        devices.Endpoints.Add(Input("mic-wdm", "USB Microphone", "Windows WDM-KS"));
        devices.Endpoints.Add(Input("mic-wdm-name", "Speakers (WDM-KS)"));
        devices.Endpoints.Add(Output("spk-1", "Desk Speakers"));
        devices.Endpoints.Add(Output("spk-wdm", "Desk Speakers", "windows wdm-ks"));

        var service = new WasapiDeviceService(enumerator: devices);
        DevicesResponse response = service.GetDevices();

        AudioDeviceInfo input = Assert.Single(response.Inputs);
        Assert.Equal("USB Microphone", input.Name);
        Assert.Equal(0, input.Index);
        AudioDeviceInfo output = Assert.Single(response.Outputs);
        Assert.Equal("Desk Speakers", output.Name);
        Assert.Equal(0, output.Index);
    }

    [Fact]
    public void Enumeration_failure_logs_and_returns_empty_lists()
    {
        var devices = new FakeAudioDeviceEnumerator
        {
            EnumerateError = new InvalidOperationException("COM failed"),
        };
        var logger = new TestListLogger();
        var service = new WasapiDeviceService(logger, devices);

        DevicesResponse response = service.GetDevices();

        Assert.Empty(response.Inputs);
        Assert.Empty(response.Outputs);
        Assert.True(logger.HasEntry(LogLevel.Error, "Audio device enumeration failed"));
    }

    [Fact]
    public async Task GetAsync_returns_devices_response()
    {
        var devices = new FakeAudioDeviceEnumerator();
        devices.Endpoints.Add(Input("mic-1", "USB Microphone"));
        var service = new WasapiDeviceService(enumerator: devices);

        DevicesResponse response = await service.GetAsync();

        Assert.Single(response.Inputs);
    }

    [Fact]
    public void Resolution_prefers_exact_case_insensitive_match_over_substring()
    {
        var endpoints = new[]
        {
            Input("mic-1", "USB Microphone"),
            Input("mic-2", "USB Microphone Pro"),
        };

        AudioDeviceSelection exact = WasapiDevices.Resolve(endpoints, "  usb microphone  ", AudioEndpointFlow.Capture);
        AudioDeviceSelection substring = WasapiDevices.Resolve(endpoints, "pro", AudioEndpointFlow.Capture);

        Assert.False(exact.IsDefault);
        Assert.Equal("mic-1", exact.Endpoint?.Id);
        Assert.Equal("mic-2", substring.Endpoint?.Id);
    }

    [Fact]
    public void Resolution_ignores_wdm_ks_and_reports_sorted_unique_available_names()
    {
        var endpoints = new[]
        {
            Input("mic-1", "USB Microphone"),
            Input("mic-wdm", "USB Microphone", "Windows WDM-KS"),
            Input("mic-2", "Aux Mic"),
            Input("mic-3", "USB Microphone"),
        };

        var error = Assert.Throws<AudioDeviceNotFoundException>(
            () => WasapiDevices.Resolve(endpoints, "missing", AudioEndpointFlow.Capture));
        Assert.Equal(
            "No input audio device matching 'missing'. Available input devices: Aux Mic, USB Microphone",
            error.Message);

        AudioDeviceSelection resolved = WasapiDevices.Resolve(endpoints, "usb microphone", AudioEndpointFlow.Capture);
        Assert.Equal("mic-1", resolved.Endpoint?.Id);
    }

    [Fact]
    public void Resolution_throws_clear_message_when_device_is_missing()
    {
        var endpoints = new[]
        {
            Output("spk-1", "Desk Speakers"),
            Output("spk-2", "HDMI Output", "Windows WDM-KS"),
        };

        var error = Assert.Throws<AudioDeviceNotFoundException>(
            () => WasapiDevices.Resolve(endpoints, "headset", AudioEndpointFlow.Render));

        Assert.Equal(
            "No output audio device matching 'headset'. Available output devices: Desk Speakers",
            error.Message);
    }

    [Fact]
    public void Resolution_uses_none_when_no_usable_devices_exist()
    {
        var endpoints = new[]
        {
            Output("spk-1", "Desk Speakers", "WDM-KS"),
        };

        var error = Assert.Throws<AudioDeviceNotFoundException>(
            () => WasapiDevices.Resolve(endpoints, "desk", AudioEndpointFlow.Render));

        Assert.Equal(
            "No output audio device matching 'desk'. Available output devices: none",
            error.Message);
    }

    [Fact]
    public void Resolution_ranks_default_host_api_then_preference_then_index()
    {
        var endpoints = new[]
        {
            Output("spk-wasm", "Desk Speakers", "Windows WASAPI"),
            Output("spk-mme", "Desk Speakers", "MME"),
            Output("spk-ds", "Desk Speakers", "Windows DirectSound"),
            Output("spk-mme-2", "Desk Speakers", "MME"),
        };

        AudioDeviceSelection defaultRank = WasapiDevices.Resolve(endpoints, "desk", AudioEndpointFlow.Render);
        Assert.Equal("spk-wasm", defaultRank.Endpoint?.Id);

        AudioDeviceSelection mmeRank = WasapiDevices.Resolve(
            endpoints,
            "desk",
            AudioEndpointFlow.Render,
            defaultHostApiName: "MME");
        Assert.Equal("spk-mme", mmeRank.Endpoint?.Id);

        var preferenceOnly = new[]
        {
            Output("spk-ds", "Desk Speakers", "Windows DirectSound"),
            Output("spk-mme", "Desk Speakers", "MME"),
        };
        AudioDeviceSelection preference = WasapiDevices.Resolve(preferenceOnly, "desk", AudioEndpointFlow.Render);
        Assert.Equal("spk-mme", preference.Endpoint?.Id);
    }

    [Fact]
    public void Resolution_empty_query_selects_default_endpoint()
    {
        AudioEndpoint defaultEndpoint = Output("spk-1", "Desk Speakers");

        AudioDeviceSelection selection = WasapiDevices.Resolve(
            [defaultEndpoint],
            "   ",
            AudioEndpointFlow.Render,
            defaultEndpoint);

        Assert.True(selection.IsDefault);
        Assert.Same(defaultEndpoint, selection.Endpoint);
    }

    [Theory]
    [InlineData("Windows WDM-KS", true)]
    [InlineData("windows wdm-ks", true)]
    [InlineData("Windows WASAPI", false)]
    [InlineData("MME", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Host_api_filter_matches_wdm_ks_case_insensitively(string? hostApi, bool expected)
    {
        Assert.Equal(expected, WasapiDevices.IsUnusableHostApiName(hostApi));
    }
}
