using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Updates;
using Xunit;

namespace Backseat.Core.Tests.Updates;

public sealed class InstallModeDetectorTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose()
    {
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData("C:\\Users\\player\\AppData\\Local\\Backseat", "C:\\Users\\player\\AppData\\Local\\Backseat")]
    [InlineData("C:\\Users\\player\\AppData\\Local\\Backseat\\", "C:\\Users\\player\\AppData\\Local\\Backseat")]
    [InlineData("C:\\Users\\player\\AppData\\Local\\Backseat/", "C:\\USERS\\PLAYER\\APPDATA\\LOCAL\\BACKSEAT\\")]
    [InlineData("C:\\Users\\player\\AppData\\Local\\Backseat", "c:\\users\\player\\appdata\\local\\backseat")]
    public void Detect_returns_InnoSetupPerUser_when_app_base_matches_install_location(
        string installLocation,
        string appBaseDirectory)
    {
        var detector = new InstallModeDetector(() => installLocation, () => appBaseDirectory);

        Assert.Equal(UpdateInstallMode.InnoSetupPerUser, detector.Detect());
    }

    [Theory]
    [InlineData("C:\\Users\\player\\AppData\\Local\\Backseat", "C:\\Users\\player\\AppData\\Local\\Backseat\\sub")]
    [InlineData("C:\\Users\\player\\AppData\\Local\\Backseat", "C:\\Users\\player\\AppData\\Local\\Backseat2")]
    [InlineData("C:\\Users\\player\\AppData\\Local\\Backseat", "C:\\Users\\player\\AppData\\Local\\Other")]
    [InlineData("C:\\Users\\player\\AppData\\Local\\Backseat", "C:\\Users\\player\\AppData\\Local\\Backseat\\..\\Other")]
    public void Detect_returns_PortableOrDev_when_app_base_is_not_install_location(
        string installLocation,
        string appBaseDirectory)
    {
        var detector = new InstallModeDetector(() => installLocation, () => appBaseDirectory);

        Assert.Equal(UpdateInstallMode.PortableOrDev, detector.Detect());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Backseat")]
    [InlineData(".\\Backseat")]
    [InlineData("C:Backseat")]
    [InlineData("\\Backseat")]
    [InlineData("\\\\server\\share\\Backseat")]
    [InlineData("//server/share/Backseat")]
    [InlineData("\\/server/share/Backseat")]
    [InlineData("/\\server/share/Backseat")]
    [InlineData("\\\\?\\C:\\Backseat")]
    [InlineData("\\\\.\\C:\\Backseat")]
    [InlineData("C:\\Users\\player\\AppData\\Local\\Backseat:ads")]
    [InlineData("C:\\Users\\player\\AppData\\Local\\Backseat\\stream:ads")]
    public void Detect_never_returns_InnoSetupPerUser_for_untrusted_install_locations(string? installLocation)
    {
        var detector = new InstallModeDetector(
            () => installLocation,
            () => "C:\\Users\\player\\AppData\\Local\\Backseat");

        Assert.Equal(UpdateInstallMode.PortableOrDev, detector.Detect());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative")]
    [InlineData("\\\\server\\share\\Backseat")]
    [InlineData("\\/server/share/Backseat")]
    [InlineData("/\\server/share/Backseat")]
    [InlineData("\\\\?\\C:\\Backseat")]
    [InlineData("C:\\Users\\player\\AppData\\Local\\Backseat:ads")]
    public void Detect_never_returns_InnoSetupPerUser_for_untrusted_app_base(string appBaseDirectory)
    {
        var detector = new InstallModeDetector(
            () => "C:\\Users\\player\\AppData\\Local\\Backseat",
            () => appBaseDirectory);

        Assert.Equal(UpdateInstallMode.PortableOrDev, detector.Detect());
    }

    [Fact]
    public void Detect_returns_PortableOrDev_when_registry_seam_throws_access_denied()
    {
        var detector = new InstallModeDetector(
            () => throw new UnauthorizedAccessException("denied"),
            () => "C:\\Users\\player\\AppData\\Local\\Backseat");

        Assert.Equal(UpdateInstallMode.PortableOrDev, detector.Detect());
    }

    [Fact]
    public void Detect_uses_temp_paths_case_insensitively()
    {
        string installDir = _temp.CreateDirectory("Backseat");
        var detector = new InstallModeDetector(
            () => installDir,
            () => installDir + Path.DirectorySeparatorChar);

        Assert.Equal(UpdateInstallMode.InnoSetupPerUser, detector.Detect());
    }

    [Fact]
    public void UninstallRegistrySubKey_uses_exact_inno_app_id_suffix()
    {
        // Inno Setup unescapes the doubled opening brace in AppId={{GUID}
        // to a braced AppId and appends "_is1" for the uninstall subkey.
        Assert.Equal("{7B6E8C4A-9D1F-4E2B-8A53-2C1D9F4E6B80}", InstallModeDetector.InnoAppId);
        Assert.EndsWith("\\" + InstallModeDetector.InnoAppId + "_is1", InstallModeDetector.UninstallRegistrySubKey, StringComparison.Ordinal);
        Assert.StartsWith(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\", InstallModeDetector.UninstallRegistrySubKey, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_detector_does_not_throw()
    {
        var detector = new InstallModeDetector();

        UpdateInstallMode mode = detector.Detect();

        Assert.True(Enum.IsDefined(mode));
    }

    [Fact]
    public void Detect_rejects_reparse_point_install_and_app_directories()
    {
        string target = _temp.CreateDirectory("install-target");
        string installChild = Path.Combine(target, "Backseat");
        Directory.CreateDirectory(installChild);
        string link = Path.Combine(_temp.Root, "install-link");
        if (!UpdateTestData.TryCreateJunction(link, target))
        {
            return;
        }

        try
        {
            string linkedInstall = Path.Combine(link, "Backseat");
            var junctionInstall = new InstallModeDetector(() => linkedInstall, () => linkedInstall);
            Assert.Equal(UpdateInstallMode.PortableOrDev, junctionInstall.Detect());

            var junctionAppBase = new InstallModeDetector(() => installChild, () => linkedInstall);
            Assert.Equal(UpdateInstallMode.PortableOrDev, junctionAppBase.Detect());

            var control = new InstallModeDetector(() => installChild, () => installChild);
            Assert.Equal(UpdateInstallMode.InnoSetupPerUser, control.Detect());
        }
        finally
        {
            UpdateTestData.TryDeleteJunction(link);
        }
    }

    [Fact]
    public void Detect_rejects_reparse_point_ancestor()
    {
        string target = _temp.CreateDirectory("ancestor-target");
        string targetBackseat = Path.Combine(target, "Backseat");
        Directory.CreateDirectory(targetBackseat);
        string link = Path.Combine(_temp.Root, "ancestor-link");
        if (!UpdateTestData.TryCreateJunction(link, target))
        {
            return;
        }

        try
        {
            string viaJunction = Path.Combine(link, "Backseat");
            var detector = new InstallModeDetector(() => viaJunction, () => viaJunction);

            Assert.Equal(UpdateInstallMode.PortableOrDev, detector.Detect());
        }
        finally
        {
            UpdateTestData.TryDeleteJunction(link);
        }
    }
}
