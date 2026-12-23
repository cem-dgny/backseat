using Backseat.Core.Contracts;
using Backseat.Windows.Audio;
using Xunit;

namespace Backseat.Windows.Tests.Audio;

[Trait("Category", "Integration")]
public sealed class WasapiAudioIntegrationTests
{
    [Fact]
    public async Task Enumerates_real_windows_wasapi_devices_without_wdm_ks()
    {
        using var enumerator = new WasapiDeviceEnumerator();
        var service = new WasapiDeviceService(enumerator: enumerator);

        DevicesResponse response = await service.GetAsync();

        Assert.NotNull(response);
        Assert.All(response.Inputs, device =>
            Assert.DoesNotContain("wdm-ks", device.Name, StringComparison.OrdinalIgnoreCase));
        Assert.All(response.Outputs, device =>
            Assert.DoesNotContain("wdm-ks", device.Name, StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(response.Inputs);
        Assert.NotEmpty(response.Outputs);
        Assert.Contains(response.Inputs, device => device.IsDefault);
        Assert.Contains(response.Outputs, device => device.IsDefault);
    }
}
