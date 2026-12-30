using System.Reflection;
using System.Xml.Linq;
using Backseat.Core.Cli;
using Xunit;

namespace Backseat.Core.Tests.Cli;

public sealed class CliParserTests
{
    [Theory]
    [InlineData("--version")]
    [InlineData("-V")]
    public void Parse_recognizes_version_flags_without_a_command(string flag)
    {
        CliParseResult result = CliParser.Parse([flag]);

        Assert.True(result.IsVersion);
        Assert.Null(result.Error);
        Assert.Null(result.Options);
    }

    [Theory]
    [InlineData("0.1.0-alpha.3+abc123", "0.1.0-alpha.3")]
    [InlineData("0.1.0+deadbeef", "0.1.0")]
    [InlineData("0.1.0-alpha.3", "0.1.0-alpha.3")]
    [InlineData("  0.1.0-alpha.3+abc123  ", "0.1.0-alpha.3")]
    [InlineData("0.1.0+meta+extra", "0.1.0")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void NormalizeInformationalVersion_strips_build_metadata(
        string? input,
        string expected)
    {
        Assert.Equal(expected, CliParser.NormalizeInformationalVersion(input));
    }

    [Fact]
    public void VersionText_uses_the_normalized_assembly_informational_version()
    {
        string? informational = typeof(CliParser).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        string expectedVersion = CliParser.NormalizeInformationalVersion(informational);
        Assert.False(string.IsNullOrWhiteSpace(expectedVersion));

        string text = CliParser.VersionText;

        Assert.Equal($"backseat-mem {expectedVersion}\n", text);
        Assert.DoesNotContain('+', text);
        Assert.DoesNotContain('\u2014', text);
    }

    [Fact]
    public void ResolveVersion_matches_the_Directory_Build_props_version()
    {
        string? directory = AppContext.BaseDirectory;
        string? propsPath = null;
        while (!string.IsNullOrEmpty(directory))
        {
            string candidate = Path.Combine(directory, "dotnet", "Directory.Build.props");
            if (File.Exists(candidate))
            {
                propsPath = candidate;
                break;
            }

            string trimmed = directory.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            directory = Path.GetDirectoryName(trimmed);
        }

        if (propsPath is null)
        {
            throw new InvalidOperationException("Could not locate dotnet/Directory.Build.props.");
        }

        XDocument document = XDocument.Load(propsPath);
        string? version = document
            .Descendants("Version")
            .Select(element => element.Value.Trim())
            .FirstOrDefault(value => value.Length > 0);
        Assert.False(string.IsNullOrWhiteSpace(version));

        string resolved = CliParser.ResolveVersion(typeof(CliParser).Assembly);

        Assert.Equal(version, resolved);
        Assert.Matches(@"^v?[0-9]+\.[0-9]+\.[0-9]+", resolved);
        Assert.DoesNotContain('+', resolved);
    }

    [Theory]
    [InlineData("0.1.0-alpha.3+abc123", "0.1.0.0", "0.1.0-alpha.3")]
    [InlineData("0.1.0-alpha.3", "0.1.0.0", "0.1.0-alpha.3")]
    [InlineData(null, "0.1.0.0", "0.1.0.0")]
    [InlineData("   ", "0.1.0.0", "0.1.0.0")]
    [InlineData(null, null, "0.1.0")]
    [InlineData("", "", "0.1.0")]
    public void ResolveVersionFrom_uses_informational_then_assembly_then_fixed_fallback(
        string? informational,
        string? assemblyVersion,
        string expected)
    {
        Assert.Equal(expected, CliParser.ResolveVersionFrom(informational, assemblyVersion));
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-V")]
    public async Task MemCliRunner_prints_the_dynamic_version(string flag)
    {
        CliRunResult result = await CliTestSupport.RunAsync([flag]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(CliParser.VersionText, result.Stdout);
        Assert.Equal("", result.Stderr);
    }
}
