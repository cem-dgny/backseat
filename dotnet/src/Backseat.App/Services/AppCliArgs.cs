using System.Globalization;
using System.Reflection;

namespace Backseat.App.Services;

/// <summary>
/// Parsed command line surface for Backseat.App:
/// <c>--config &lt;path&gt;</c>, <c>--profile &lt;key&gt;</c>,
/// <c>--test-hotkeys [seconds]</c> (also <c>--seconds N</c>),
/// <c>--list-devices</c>, <c>--fresh-onboarding</c>, <c>--help</c>, and <c>--version</c>.
/// </summary>
public sealed class AppCliArgs
{
    public const double DefaultTestHotkeysSeconds = 10.0;

    public const string UsageLine =
        "Usage: Backseat.App [--config <path>] [--profile <key>] [--test-hotkeys [seconds]] [--list-devices] [--fresh-onboarding] [--help] [--version]";

    private const string ParameterArgsSuffix = " (Parameter 'args')";

    public static string UsageText =>
        UsageLine + Environment.NewLine
        + "  --config <path>          Load a specific config.toml" + Environment.NewLine
        + "  --profile <key>          Start on a [profiles.<key>] profile" + Environment.NewLine
        + "  --test-hotkeys [seconds] Hotkey diagnostics window (default 10 s)" + Environment.NewLine
        + "  --list-devices           Print audio input and output devices" + Environment.NewLine
        + "  --fresh-onboarding       Open the full 4-step setup wizard on launch" + Environment.NewLine
        + "  --help                   Show this help" + Environment.NewLine
        + "  --version                Show the application version";

    public IReadOnlyList<string> RawArgs { get; init; } = [];

    public string? ConfigPath { get; init; }

    public string? Profile { get; init; }

    public bool TestHotkeys { get; init; }

    public double TestHotkeysSeconds { get; init; } = DefaultTestHotkeysSeconds;

    public bool ListDevices { get; init; }

    public bool FreshOnboarding { get; init; }

    public bool ShowHelp { get; init; }

    public bool ShowVersion { get; init; }

    public static AppCliArgs Parse(IReadOnlyList<string>? args)
    {
        if (!TryParse(args, out AppCliArgs? parsed, out string? error))
        {
            throw new ArgumentException(error ?? "Invalid command line arguments.");
        }

        return parsed!;
    }

    public static string VersionText()
    {
        Assembly assembly = typeof(AppCliArgs).Assembly;
        string? informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            string text = informational.Trim();
            int metadata = text.IndexOf('+');
            if (metadata >= 0)
            {
                text = text[..metadata].Trim();
            }

            if (text.Length > 0)
            {
                return $"Backseat.App {text}";
            }
        }

        string version = assembly.GetName().Version?.ToString() ?? "0.0.0";
        return $"Backseat.App {version}";
    }

    public static string CleanErrorMessage(string? message)
    {
        string text = message?.Trim() ?? string.Empty;
        if (text.EndsWith(ParameterArgsSuffix, StringComparison.Ordinal))
        {
            text = text[..^ParameterArgsSuffix.Length].TrimEnd();
        }

        return text;
    }

    public static bool TryParse(IReadOnlyList<string>? args, out AppCliArgs? result, out string? error)
    {
        result = null;
        error = null;
        args ??= [];

        string? configPath = null;
        string? profile = null;
        bool testHotkeys = false;
        double testSeconds = DefaultTestHotkeysSeconds;
        bool listDevices = false;
        bool freshOnboarding = false;
        bool showHelp = false;
        bool showVersion = false;

        for (int index = 0; index < args.Count; index++)
        {
            string arg = args[index] ?? string.Empty;

            if (TryReadValue(args, ref index, arg, "--config", out string? configValue, out bool configError))
            {
                if (configError)
                {
                    error = "Missing path after --config.";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(configValue))
                {
                    error = "Missing path after --config.";
                    return false;
                }

                configPath = configValue!;
                continue;
            }

            if (TryReadValue(args, ref index, arg, "--profile", out string? profileValue, out bool profileError))
            {
                if (profileError)
                {
                    error = "Missing profile key after --profile.";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(profileValue))
                {
                    error = "Missing profile key after --profile.";
                    return false;
                }

                profile = profileValue!.Trim();
                continue;
            }

            if (TryReadValue(args, ref index, arg, "--seconds", out string? secondsValue, out bool secondsError))
            {
                if (secondsError)
                {
                    error = "Missing value after --seconds.";
                    return false;
                }

                if (!TryParseSeconds(secondsValue, out testSeconds))
                {
                    error = $"Invalid seconds value: {secondsValue}";
                    return false;
                }

                continue;
            }

            if (string.Equals(arg, "--test-hotkeys", StringComparison.Ordinal))
            {
                testHotkeys = true;
                if (index + 1 < args.Count && !args[index + 1].StartsWith("-", StringComparison.Ordinal))
                {
                    string maybeSeconds = args[index + 1];
                    if (double.TryParse(
                        maybeSeconds,
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out double parsedSeconds)
                        && double.IsFinite(parsedSeconds)
                        && parsedSeconds > 0)
                    {
                        testSeconds = parsedSeconds;
                        index++;
                    }
                }

                continue;
            }

            if (string.Equals(arg, "--list-devices", StringComparison.Ordinal))
            {
                listDevices = true;
                continue;
            }

            if (string.Equals(arg, "--fresh-onboarding", StringComparison.Ordinal))
            {
                freshOnboarding = true;
                continue;
            }

            if (arg is "--help" or "-h")
            {
                showHelp = true;
                continue;
            }

            if (arg is "--version" or "-V")
            {
                showVersion = true;
                continue;
            }

            if (arg.StartsWith("-", StringComparison.Ordinal))
            {
                error = $"Unknown argument: {arg}";
                return false;
            }

            error = $"Unexpected positional argument: {arg}";
            return false;
        }

        result = new AppCliArgs
        {
            RawArgs = [.. args],
            ConfigPath = configPath,
            Profile = profile,
            TestHotkeys = testHotkeys,
            TestHotkeysSeconds = testSeconds,
            ListDevices = listDevices,
            FreshOnboarding = freshOnboarding,
            ShowHelp = showHelp,
            ShowVersion = showVersion,
        };
        return true;
    }

    private static bool TryReadValue(
        IReadOnlyList<string> args,
        ref int index,
        string arg,
        string name,
        out string? value,
        out bool missing)
    {
        value = null;
        missing = false;

        if (string.Equals(arg, name, StringComparison.Ordinal))
        {
            if (index + 1 >= args.Count
                || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                missing = true;
                return true;
            }

            value = args[++index];
            if (value.Length == 0)
            {
                missing = true;
            }

            return true;
        }

        string prefix = name + "=";
        if (arg.StartsWith(prefix, StringComparison.Ordinal))
        {
            value = arg[prefix.Length..];
            if (value.Length == 0)
            {
                missing = true;
            }

            return true;
        }

        return false;
    }

    private static bool TryParseSeconds(string? raw, out double seconds)
    {
        seconds = 0;
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            return false;
        }

        if (!double.IsFinite(parsed) || parsed <= 0)
        {
            return false;
        }

        seconds = parsed;
        return true;
    }
}
