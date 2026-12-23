using Backseat.App.Services;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class AppCliArgsTests
{
    [Fact]
    public void Parse_reads_config_profile_devices_and_test_hotkeys()
    {
        AppCliArgs args = AppCliArgs.Parse(
            ["--config", "C:\\repo\\config.toml", "--profile", "general", "--test-hotkeys", "5", "--list-devices"]);

        Assert.Equal("C:\\repo\\config.toml", args.ConfigPath);
        Assert.Equal("general", args.Profile);
        Assert.True(args.TestHotkeys);
        Assert.Equal(5, args.TestHotkeysSeconds);
        Assert.True(args.ListDevices);
        Assert.False(args.ShowHelp);
        Assert.False(args.ShowVersion);
    }

    [Fact]
    public void Parse_supports_equals_forms_and_seconds_option()
    {
        AppCliArgs args = AppCliArgs.Parse(
            ["--config=C:\\repo\\config.toml", "--profile=poe2", "--test-hotkeys", "--seconds=2.5"]);

        Assert.Equal("C:\\repo\\config.toml", args.ConfigPath);
        Assert.Equal("poe2", args.Profile);
        Assert.True(args.TestHotkeys);
        Assert.Equal(2.5, args.TestHotkeysSeconds);
        Assert.False(args.ListDevices);
    }

    [Fact]
    public void Parse_defaults_test_hotkeys_duration_to_ten_seconds()
    {
        AppCliArgs args = AppCliArgs.Parse(["--test-hotkeys"]);

        Assert.True(args.TestHotkeys);
        Assert.Equal(10, args.TestHotkeysSeconds);
        Assert.Null(args.ConfigPath);
        Assert.Null(args.Profile);
    }

    [Theory]
    [InlineData("--config")]
    [InlineData("--config=")]
    [InlineData("--profile")]
    [InlineData("--profile=")]
    [InlineData("--unknown")]
    [InlineData("positional")]
    [InlineData("--seconds=abc")]
    public void Parse_rejects_invalid_arguments(string argument)
    {
        Assert.False(AppCliArgs.TryParse([argument], out AppCliArgs? parsed, out string? error));
        Assert.Null(parsed);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TryParse_reports_error_for_missing_profile_value()
    {
        Assert.False(AppCliArgs.TryParse(["--profile", "--list-devices"], out _, out string? error));
        Assert.Contains("profile", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-V")]
    public void Parse_reads_version_flag(string argument)
    {
        AppCliArgs args = AppCliArgs.Parse([argument]);

        Assert.True(args.ShowVersion);
        Assert.False(args.ShowHelp);
    }

    [Fact]
    public void Parse_accepts_help_and_version_together()
    {
        AppCliArgs args = AppCliArgs.Parse(["--help", "--version"]);

        Assert.True(args.ShowHelp);
        Assert.True(args.ShowVersion);
    }

    [Fact]
    public void Parse_invalid_arguments_do_not_include_parameter_name_suffix()
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => AppCliArgs.Parse(["--bogus"]));

        Assert.Equal("Unknown argument: --bogus", error.Message);
        Assert.DoesNotContain("Parameter 'args'", error.Message, StringComparison.Ordinal);
        Assert.Null(error.ParamName);
    }

    [Theory]
    [InlineData("Unknown argument: --bogus (Parameter 'args')", "Unknown argument: --bogus")]
    [InlineData("  Missing path after --config. (Parameter 'args')  ", "Missing path after --config.")]
    [InlineData("Unknown argument: --bogus", "Unknown argument: --bogus")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void CleanErrorMessage_strips_parameter_suffix_and_trims(string? raw, string expected)
    {
        Assert.Equal(expected, AppCliArgs.CleanErrorMessage(raw));
    }

    [Fact]
    public void Usage_text_lists_every_supported_flag()
    {
        string usage = AppCliArgs.UsageText;

        Assert.StartsWith(AppCliArgs.UsageLine, usage, StringComparison.Ordinal);
        Assert.Contains("--config", usage, StringComparison.Ordinal);
        Assert.Contains("--profile", usage, StringComparison.Ordinal);
        Assert.Contains("--test-hotkeys", usage, StringComparison.Ordinal);
        Assert.Contains("--list-devices", usage, StringComparison.Ordinal);
        Assert.Contains("--help", usage, StringComparison.Ordinal);
        Assert.Contains("--version", usage, StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter 'args')", usage, StringComparison.Ordinal);
    }

    [Fact]
    public void Version_text_starts_with_app_name_and_has_a_version()
    {
        string text = AppCliArgs.VersionText();

        Assert.StartsWith("Backseat.App ", text, StringComparison.Ordinal);
        Assert.True(text.Length > "Backseat.App ".Length);
    }
}
