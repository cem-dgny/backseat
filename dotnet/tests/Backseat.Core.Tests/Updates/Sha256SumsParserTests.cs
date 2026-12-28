using Backseat.Core.Updates;
using Xunit;

namespace Backseat.Core.Tests.Updates;

public sealed class Sha256SumsParserTests
{
    private const string HashA = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string HashB = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

    [Fact]
    public void TryGetExpectedSha256_parses_standard_checksum_file()
    {
        string content =
            $"{HashA.ToUpperInvariant()}  Backseat-v0.2.0-Setup.exe\n"
            + $"{HashB}  Backseat-v0.2.0-win-x64.zip\n";

        Assert.True(Sha256SumsParser.TryGetExpectedSha256(content, "Backseat-v0.2.0-Setup.exe", out string setupHash));
        Assert.True(Sha256SumsParser.TryGetExpectedSha256(content, "Backseat-v0.2.0-win-x64.zip", out string zipHash));
        Assert.Equal(HashA, setupHash);
        Assert.Equal(HashB, zipHash);
    }

    [Fact]
    public void TryGetExpectedSha256_handles_bom_crlf_blank_lines_and_binary_marker()
    {
        string content =
            "\uFEFF" + $"{HashA} *Backseat-v0.2.0-Setup.exe\r\n"
            + "\r\n"
            + $"   \n"
            + $"{HashB}\tBackseat-v0.2.0-win-x64.zip\r\n";

        Assert.True(Sha256SumsParser.TryGetExpectedSha256(content, "Backseat-v0.2.0-Setup.exe", out string setupHash));
        Assert.True(Sha256SumsParser.TryGetExpectedSha256(content, "Backseat-v0.2.0-win-x64.zip", out string zipHash));
        Assert.Equal(HashA, setupHash);
        Assert.Equal(HashB, zipHash);
    }

    [Fact]
    public void TryGetExpectedSha256_returns_false_for_missing_file()
    {
        string content = $"{HashA}  Backseat-v0.2.0-Setup.exe\n";

        Assert.False(Sha256SumsParser.TryGetExpectedSha256(content, "Backseat-v0.3.0-Setup.exe", out string hash));
        Assert.Equal(string.Empty, hash);
    }

    [Fact]
    public void TryGetExpectedSha256_returns_false_for_null_empty_or_whitespace_content()
    {
        Assert.False(Sha256SumsParser.TryGetExpectedSha256(null!, "Backseat-v0.2.0-Setup.exe", out _));
        Assert.False(Sha256SumsParser.TryGetExpectedSha256(string.Empty, "Backseat-v0.2.0-Setup.exe", out _));
        Assert.False(Sha256SumsParser.TryGetExpectedSha256("   \n\n", "Backseat-v0.2.0-Setup.exe", out _));
    }

    [Fact]
    public void TryGetExpectedSha256_returns_false_for_empty_asset_name()
    {
        string content = $"{HashA}  Backseat-v0.2.0-Setup.exe\n";

        Assert.False(Sha256SumsParser.TryGetExpectedSha256(content, string.Empty, out _));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde  Backseat-v0.2.0-Setup.exe")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0  Backseat-v0.2.0-Setup.exe")]
    [InlineData("g123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  Backseat-v0.2.0-Setup.exe")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdefBackseat-v0.2.0-Setup.exe")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  ../Backseat-v0.2.0-Setup.exe")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  sub/Backseat-v0.2.0-Setup.exe")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  sub\\Backseat-v0.2.0-Setup.exe")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  C:Backseat-v0.2.0-Setup.exe")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  Backseat\u0001.exe")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  .")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  ..")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  ")]
    [InlineData(" 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  Backseat-v0.2.0-Setup.exe")]
    public void TryGetExpectedSha256_fails_closed_on_malformed_lines(string line)
    {
        string content = $"{line}\n{HashB}  Backseat-v0.2.0-win-x64.zip\n";

        Assert.False(Sha256SumsParser.TryGetExpectedSha256(content, "Backseat-v0.2.0-win-x64.zip", out _));
        Assert.False(Sha256SumsParser.TryGetExpectedSha256(content, "Backseat-v0.2.0-Setup.exe", out _));
    }

    [Fact]
    public void TryGetExpectedSha256_accepts_duplicate_identical_entries()
    {
        string content = $"{HashA}  Backseat-v0.2.0-Setup.exe\n{HashA.ToUpperInvariant()}  Backseat-v0.2.0-Setup.exe\n";

        Assert.True(Sha256SumsParser.TryGetExpectedSha256(content, "Backseat-v0.2.0-Setup.exe", out string hash));
        Assert.Equal(HashA, hash);
    }

    [Fact]
    public void TryGetExpectedSha256_fails_closed_on_conflicting_duplicate_entries()
    {
        string content = $"{HashA}  Backseat-v0.2.0-Setup.exe\n{HashB}  Backseat-v0.2.0-Setup.exe\n";

        Assert.False(Sha256SumsParser.TryGetExpectedSha256(content, "Backseat-v0.2.0-Setup.exe", out string hash));
        Assert.Equal(string.Empty, hash);
    }

    [Fact]
    public void TryParse_returns_all_entries_with_lowercase_hashes()
    {
        string content = $"{HashA.ToUpperInvariant()}  first.exe\n{HashB} *second.exe\n";

        Assert.True(Sha256SumsParser.TryParse(content, out IReadOnlyDictionary<string, string> entries));
        Assert.Equal(2, entries.Count);
        Assert.Equal(HashA, entries["first.exe"]);
        Assert.Equal(HashB, entries["second.exe"]);
    }

    [Fact]
    public void TryParse_handles_filename_with_spaces()
    {
        string content = $"{HashA}  Backseat setup file.exe\n";

        Assert.True(Sha256SumsParser.TryGetExpectedSha256(content, "Backseat setup file.exe", out string hash));
        Assert.Equal(HashA, hash);
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("NUL.txt")]
    [InlineData("COM1.exe")]
    [InlineData("LPT9")]
    [InlineData("aux.tar.gz")]
    [InlineData("prn.")]
    [InlineData("con ")]
    public void TryGetExpectedSha256_rejects_windows_reserved_device_names(string fileName)
    {
        string content = $"{HashA}  {fileName}\n";

        Assert.False(Sha256SumsParser.TryGetExpectedSha256(content, fileName, out string hash));
        Assert.Equal(string.Empty, hash);
    }

    [Fact]
    public void TryGetExpectedSha256_rejects_trailing_whitespace_on_filename()
    {
        string fileName = "Backseat-v0.2.0-Setup.exe";
        string content = $"{HashA}  {fileName} \n{HashB}\tBackseat-v0.2.0-win-x64.zip\t\n";

        Assert.False(Sha256SumsParser.TryGetExpectedSha256(content, fileName, out string hash));
        Assert.Equal(string.Empty, hash);
        Assert.False(Sha256SumsParser.TryGetExpectedSha256(content, "Backseat-v0.2.0-win-x64.zip", out _));
    }

    [Fact]
    public void TryGetExpectedSha256_accepts_names_that_only_contain_reserved_substrings()
    {
        string content = $"{HashA}  console.exe\n{HashB}  COM10.exe\n";

        Assert.True(Sha256SumsParser.TryGetExpectedSha256(content, "console.exe", out _));
        Assert.True(Sha256SumsParser.TryGetExpectedSha256(content, "COM10.exe", out _));
    }
}
