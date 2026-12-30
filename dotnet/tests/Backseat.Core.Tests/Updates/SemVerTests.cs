using System.Reflection;
using System.Reflection.Emit;
using Backseat.Core.Updates;
using Xunit;

namespace Backseat.Core.Tests.Updates;

public sealed class SemVerTests
{
    [Theory]
    [InlineData("0.0.0", 0, 0, 0, false)]
    [InlineData("1.2.3", 1, 2, 3, false)]
    [InlineData("v1.2.3", 1, 2, 3, false)]
    [InlineData("V1.2.3", 1, 2, 3, false)]
    [InlineData("v0.1.0-alpha.1", 0, 1, 0, true)]
    [InlineData("1.0.0-alpha", 1, 0, 0, true)]
    [InlineData("1.0.0-0.3.7", 1, 0, 0, true)]
    [InlineData("1.0.0-x.7.z.92", 1, 0, 0, true)]
    [InlineData("1.0.0-alpha-1", 1, 0, 0, true)]
    [InlineData("1.0.0-0A.is.legal", 1, 0, 0, true)]
    [InlineData("1.0.0--", 1, 0, 0, true)]
    [InlineData("10.20.30", 10, 20, 30, false)]
    [InlineData("1.0.0-alpha+001", 1, 0, 0, true)]
    [InlineData("1.0.0+20130313144700", 1, 0, 0, false)]
    [InlineData("1.0.0-beta+exp.sha.5114f85", 1, 0, 0, true)]
    [InlineData("v1.0.0-rc.1+build.5", 1, 0, 0, true)]
    public void TryParse_accepts_valid_semver_strings(
        string input,
        int major,
        int minor,
        int patch,
        bool isPrerelease)
    {
        Assert.True(SemVer.TryParse(input, out SemVer version));
        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(patch, version.Patch);
        Assert.Equal(isPrerelease, version.IsPrerelease);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("v")]
    [InlineData("V")]
    [InlineData("1")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("01.2.3")]
    [InlineData("1.02.3")]
    [InlineData("1.2.03")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3+")]
    [InlineData("1.2.3-+build")]
    [InlineData("1.2.3-alpha..1")]
    [InlineData("1.2.3-.alpha")]
    [InlineData("1.2.3-alpha.")]
    [InlineData("1.2.3-alpha+")]
    [InlineData("1.2.3-alpha+build..x")]
    [InlineData("1.2.3-01")]
    [InlineData("1.2.3-alpha.01")]
    [InlineData("1.0.0-00")]
    [InlineData("1.0.0-0.00")]
    [InlineData("vv1.2.3")]
    [InlineData("vV1.2.3")]
    [InlineData(" 1.2.3")]
    [InlineData("1.2.3 ")]
    [InlineData("1.2.3\n")]
    [InlineData("1.2.3\r\n")]
    [InlineData("1.2.3-alpha_1")]
    [InlineData("1.2.3-alpha/1")]
    [InlineData("1.2.3-\u00e4")]
    [InlineData("1.2.3+build_1")]
    [InlineData("1.2.3+build+more")]
    [InlineData("-1.2.3")]
    [InlineData("1.-2.3")]
    [InlineData("1.2.-3")]
    [InlineData("99999999999999999999.0.0")]
    [InlineData("v1.2.3\u0000")]
    public void TryParse_rejects_invalid_semver_strings(string? input)
    {
        Assert.False(SemVer.TryParse(input, out SemVer version));
        Assert.Equal(default(SemVer), version);
    }

    [Fact]
    public void Parse_throws_for_null_and_invalid_values()
    {
        Assert.Throws<ArgumentNullException>(() => SemVer.Parse(null!));
        Assert.Throws<FormatException>(() => SemVer.Parse("not-a-version"));
    }

    [Fact]
    public void CompareTo_follows_semver_precedence_chain()
    {
        string[] ordered =
        [
            "1.0.0-alpha",
            "1.0.0-alpha.1",
            "1.0.0-alpha.beta",
            "1.0.0-beta",
            "1.0.0-beta.2",
            "1.0.0-beta.11",
            "1.0.0-rc.1",
            "1.0.0",
            "1.0.1",
            "1.1.0",
            "2.0.0",
        ];

        for (int i = 0; i < ordered.Length - 1; i++)
        {
            SemVer lower = SemVer.Parse(ordered[i]);
            SemVer higher = SemVer.Parse(ordered[i + 1]);
            Assert.True(lower.CompareTo(higher) < 0, $"{lower} should be less than {higher}");
            Assert.True(higher.CompareTo(lower) > 0, $"{higher} should be greater than {lower}");
            Assert.True(higher.IsNewerThan(lower));
            Assert.False(lower.IsNewerThan(higher));
        }
    }

    [Fact]
    public void CompareTo_compares_numeric_prerelease_identifiers_numerically()
    {
        SemVer alpha2 = SemVer.Parse("1.0.0-alpha.2");
        SemVer alpha10 = SemVer.Parse("1.0.0-alpha.10");
        Assert.True(alpha2.CompareTo(alpha10) < 0);

        SemVer huge1 = SemVer.Parse("1.0.0-1");
        SemVer huge2 = SemVer.Parse("1.0.0-999999999999999999999999999999");
        Assert.True(huge1.CompareTo(huge2) < 0);

        SemVer numeric = SemVer.Parse("1.0.0-1");
        SemVer nonNumeric = SemVer.Parse("1.0.0-alpha");
        Assert.True(numeric.CompareTo(nonNumeric) < 0);
        Assert.True(nonNumeric.CompareTo(numeric) > 0);
    }

    [Fact]
    public void CompareTo_and_equality_ignore_build_metadata()
    {
        SemVer left = SemVer.Parse("1.2.3-beta.1+sha.aaaa");
        SemVer right = SemVer.Parse("v1.2.3-beta.1+sha.bbbb");

        Assert.Equal(0, left.CompareTo(right));
        Assert.True(left.Equals(right));
        Assert.True(left == right);
        Assert.False(left != right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
        Assert.Equal("sha.aaaa", left.BuildMetadata);
        Assert.Equal("sha.bbbb", right.BuildMetadata);
    }

    [Fact]
    public void Equality_compares_prerelease_identifiers_ordinally()
    {
        SemVer lower = SemVer.Parse("1.0.0-alpha");
        SemVer upper = SemVer.Parse("1.0.0-ALPHA");
        Assert.False(lower.Equals(upper));
        Assert.NotEqual(0, lower.CompareTo(upper));
    }

    [Fact]
    public void ToTagString_and_ToString_format_expected_values()
    {
        SemVer release = SemVer.Parse("1.2.3+build.9");
        Assert.Equal("v1.2.3", release.ToTagString());
        Assert.Equal("1.2.3", release.ToString());

        SemVer prerelease = SemVer.Parse("0.1.0-alpha.1+sha");
        Assert.Equal("v0.1.0-alpha.1", prerelease.ToTagString());
        Assert.Equal("0.1.0-alpha.1", prerelease.ToString());
    }

    [Fact]
    public void Constructor_validates_components()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemVer(-1, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemVer(0, -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SemVer(0, 0, -1));
        Assert.Throws<ArgumentException>(() => new SemVer(1, 0, 0, ["01"]));
        Assert.Throws<ArgumentException>(() => new SemVer(1, 0, 0, [""]));
        Assert.Throws<ArgumentException>(() => new SemVer(1, 0, 0, null, "bad_meta"));
        Assert.Throws<ArgumentException>(() => new SemVer(1, 0, 0, null, ""));
    }

    [Fact]
    public void GetCurrentAppVersion_reads_informational_version_prerelease()
    {
        Assembly assembly = CreateAssembly("0.2.0-beta.2+abcdef1", new Version(0, 2, 0, 0));

        SemVer version = SemVer.GetCurrentAppVersion(assembly);

        Assert.Equal(0, version.Major);
        Assert.Equal(2, version.Minor);
        Assert.Equal(0, version.Patch);
        Assert.Equal("beta", version.PreRelease[0]);
        Assert.Equal("2", version.PreRelease[1]);
        Assert.True(version.IsPrerelease);
        Assert.Equal("abcdef1", version.BuildMetadata);
        Assert.Equal("v0.2.0-beta.2", version.ToTagString());
    }

    [Fact]
    public void GetCurrentAppVersion_falls_back_to_assembly_version()
    {
        Assembly noInfo = CreateAssembly(null, new Version(1, 2, 3, 4));
        Assembly invalidInfo = CreateAssembly("not-a-semver", new Version(2, 3, 4, 0));

        SemVer fromNoInfo = SemVer.GetCurrentAppVersion(noInfo);
        SemVer fromInvalidInfo = SemVer.GetCurrentAppVersion(invalidInfo);

        Assert.Equal("1.2.3", fromNoInfo.ToString());
        Assert.Equal("2.3.4", fromInvalidInfo.ToString());
        Assert.False(fromInvalidInfo.IsPrerelease);
    }

    [Fact]
    public void GetCurrentAppVersion_defaults_to_alpha_when_unreadable()
    {
        Assembly assembly = CreateAssembly(null, null);

        SemVer version = SemVer.GetCurrentAppVersion(assembly);

        Assert.Equal("0.1.0-alpha.4", version.ToString());
        Assert.True(version.IsPrerelease);
    }

    private static Assembly CreateAssembly(string? informationalVersion, Version? assemblyVersion)
    {
        var name = new AssemblyName($"Backseat.SemVerTest.{Guid.NewGuid():N}");
        if (assemblyVersion is not null)
        {
            name.Version = assemblyVersion;
        }

        AssemblyBuilder builder = AssemblyBuilder.DefineDynamicAssembly(name, AssemblyBuilderAccess.Run);
        if (informationalVersion is not null)
        {
            ConstructorInfo constructor = typeof(AssemblyInformationalVersionAttribute)
                .GetConstructor([typeof(string)])!;
            builder.SetCustomAttribute(new CustomAttributeBuilder(constructor, [informationalVersion]));
        }

        return builder;
    }
}
