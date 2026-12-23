using System.Reflection;
using System.Runtime.InteropServices;
using Backseat.Core.Contracts;
using Backseat.Windows.Tests.Infrastructure;
using Xunit;

namespace Backseat.Windows.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void Runtime_is_x64()
    {
        Assert.Equal(Architecture.X64, RuntimeInformation.ProcessArchitecture);
    }

    [Fact]
    public void Windows_and_speech_assemblies_are_referenced()
    {
        Assembly windows = Assembly.Load("Backseat.Windows");
        Assembly speech = Assembly.Load("Backseat.Speech");

        Assert.Equal("Backseat.Windows", windows.GetName().Name);
        Assert.Equal("Backseat.Speech", speech.GetName().Name);
        Assert.Equal(SpeechDeviceMode.Cuda, ContractEnumMaps.ParseSpeechDeviceMode("cuda"));
    }

    [Fact]
    public void App_manifest_declares_per_monitor_v2_dpi_awareness()
    {
        string manifestPath = Path.Combine(
            TestEnvironment.RepositoryRoot,
            "dotnet",
            "src",
            "Backseat.App",
            "app.manifest");
        string manifest = File.ReadAllText(manifestPath);

        Assert.Contains("PerMonitorV2", manifest, StringComparison.Ordinal);
        Assert.Contains("dpiAwareness", manifest, StringComparison.Ordinal);
    }
}
