using System.Globalization;
using System.Reflection;
using System.Text;

namespace Backseat.Core.Cli;

public sealed class CliOptions
{
    public string Command { get; set; } = "";

    public string SessionCommand { get; set; } = "";

    public string? Profile { get; set; }

    public bool Offline { get; set; }

    public string ConfigPath { get; set; } = "./config.toml";

    public string Section { get; set; } = "all";

    public bool Raw { get; set; }

    public string Format { get; set; } = "json";

    public string? File { get; set; }

    public string? OpsJson { get; set; }

    public bool Confirm { get; set; }

    public bool DryRun { get; set; }

    public string? Reason { get; set; }

    public int? Rev { get; set; }

    public int Limit { get; set; } = 20;

    public string When { get; set; } = "after_turn";

    public string MemoryCommand { get; set; } = "";

    public string? MemoryTarget { get; set; }

    public string? MemoryQuery { get; set; }

    public string SoulCommand { get; set; } = "";

    public string? Tone { get; set; }

    public string? ReplyLength { get; set; }

    public string? SpoilerGuard { get; set; }

    public List<string> AddFocusAreas { get; } = [];

    public List<string> RemoveFocusAreas { get; } = [];

    public string? AddInstruction { get; set; }

    public string? RemoveInstruction { get; set; }

    public string? SetInstructions { get; set; }
}

public sealed class CliParseResult
{
    public bool IsHelp { get; init; }

    public bool IsVersion { get; init; }

    public string? Error { get; init; }

    public CliOptions? Options { get; init; }
}

/// <summary>
/// Python argparse-compatible parser for the backseat-mem CLI surface.
/// </summary>
public static class CliParser
{
    public static string VersionText => $"backseat-mem {ResolveVersion()}\n";

    public static string ResolveVersion(Assembly? assembly = null)
    {
        Assembly target = assembly ?? typeof(CliParser).Assembly;
        return ResolveVersionFrom(
            target.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            target.GetName().Version?.ToString());
    }

    internal static string ResolveVersionFrom(string? informationalVersion, string? assemblyVersion)
    {
        string normalized = NormalizeInformationalVersion(informationalVersion);
        if (normalized.Length > 0)
        {
            return normalized;
        }

        if (!string.IsNullOrWhiteSpace(assemblyVersion))
        {
            return assemblyVersion.Trim();
        }

        return "0.1.0";
    }

    public static string NormalizeInformationalVersion(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
        {
            return string.Empty;
        }

        string text = informationalVersion.Trim();
        int metadata = text.IndexOf('+');
        if (metadata >= 0)
        {
            text = text[..metadata].Trim();
        }

        return text;
    }

    public const string UsageText =
        "usage: backseat-mem [-h] [-V|--version] [--profile PROFILE] [--offline] [--config CONFIG]\n"
        + "                    {show,apply,validate,undo,history,session,memory,soul} ...\n";

    public const string HelpText =
        UsageText
        + "\n"
        + "Backseat memory helper CLI.\n"
        + "\n"
        + "positional arguments:\n"
        + "  {show,apply,validate,undo,history,session,memory,soul}\n"
        + "\n"
        + "options:\n"
        + "  -h, --help            show this help message and exit\n"
        + "  --version, -V         show program version and exit\n"
        + "  --profile PROFILE     Profile key for offline mode or validation.\n"
        + "  --offline             Force direct-file mode instead of the loopback RPC.\n"
        + "  --config CONFIG       Path to config.toml for offline mode (default ./config.toml).\n"
        + "\n"
        + "commands:\n"
        + "  show [--section SECTION] [--raw] [--format json|text]\n"
        + "  apply [FILE] [--file FILE] [--ops-json JSON] [--confirm] [--dry-run] [--reason REASON]\n"
        + "  validate FILE [--file FILE] [--ops-json JSON]\n"
        + "  undo [--rev REV]\n"
        + "  history [--limit LIMIT]\n"
        + "  session compact [--when now|after_turn]\n"
        + "  memory list|read TARGET|search QUERY [--limit LIMIT]\n"
        + "  soul show\n"
        + "  soul update [--tone VALUE] [--reply-length VALUE] [--spoiler-guard VALUE]\n"
        + "              [--add-focus AREA]... [--remove-focus AREA]...\n"
        + "              [--add-instruction TEXT] [--remove-instruction TEXT]\n"
        + "              [--set-instructions TEXT] [--reason TEXT]\n"
        + "  soul undo [--rev REV]\n"
        + "\n"
        + "sections:\n"
        + "  all, gear, character, skills, passives, loadout, goals, notes, handoff, player_profile\n";

    private static readonly Dictionary<string, string> CommandChoices = new(StringComparer.Ordinal)
    {
        ["show"] = "show",
        ["apply"] = "apply",
        ["validate"] = "validate",
        ["undo"] = "undo",
        ["history"] = "history",
        ["session"] = "session",
        ["memory"] = "memory",
        ["soul"] = "soul",
    };

    private static readonly HashSet<string> SectionChoices = new(StringComparer.Ordinal)
    {
        "all", "gear", "character", "skills", "passives", "loadout", "goals", "notes", "handoff",
        "player_profile",
    };

    private static readonly HashSet<string> FormatChoices = new(StringComparer.Ordinal) { "json", "text" };

    private static readonly HashSet<string> WhenChoices = new(StringComparer.Ordinal) { "now", "after_turn" };

    public static CliParseResult Parse(IReadOnlyList<string> args)
    {
        var options = new CliOptions();
        var positionals = new List<string>();
        var usedOptions = new HashSet<string>(StringComparer.Ordinal);
        string? command = null;
        bool help = false;
        bool version = false;

        for (int index = 0; index < args.Count; index++)
        {
            string token = args[index];
            if (token == "--")
            {
                for (int rest = index + 1; rest < args.Count; rest++)
                {
                    if (command is null)
                    {
                        if (!CommandChoices.ContainsKey(args[rest]))
                        {
                            return CommandChoiceError(args[rest]);
                        }

                        command = args[rest];
                    }
                    else
                    {
                        positionals.Add(args[rest]);
                    }
                }

                break;
            }

            if (token.Length > 1 && token.StartsWith('-'))
            {
                string name = token;
                string? inlineValue = null;
                bool hasInline = false;
                int equals = token.IndexOf('=');
                if (equals > 0)
                {
                    name = token[..equals];
                    inlineValue = token[(equals + 1)..];
                    hasInline = true;
                }

                if (name is "-h" or "--help")
                {
                    if (hasInline)
                    {
                        return Error($"argument {name}: ignored explicit argument '{inlineValue}'");
                    }

                    help = true;
                    continue;
                }

                if (name is "--version" or "-V")
                {
                    if (hasInline)
                    {
                        return Error($"argument {name}: ignored explicit argument '{inlineValue}'");
                    }

                    version = true;
                    continue;
                }

                if (name == "--offline")
                {
                    if (hasInline)
                    {
                        return Error($"argument {name}: ignored explicit argument '{inlineValue}'");
                    }

                    options.Offline = true;
                    usedOptions.Add(name);
                    continue;
                }

                if (name == "--raw")
                {
                    if (hasInline)
                    {
                        return Error($"argument {name}: ignored explicit argument '{inlineValue}'");
                    }

                    options.Raw = true;
                    usedOptions.Add(name);
                    continue;
                }

                if (name == "--confirm")
                {
                    if (hasInline)
                    {
                        return Error($"argument {name}: ignored explicit argument '{inlineValue}'");
                    }

                    options.Confirm = true;
                    usedOptions.Add(name);
                    continue;
                }

                if (name == "--dry-run")
                {
                    if (hasInline)
                    {
                        return Error($"argument {name}: ignored explicit argument '{inlineValue}'");
                    }

                    options.DryRun = true;
                    usedOptions.Add(name);
                    continue;
                }

                if (name is not ("--profile" or "--config" or "--section" or "--format"
                    or "--rev" or "--limit" or "--when" or "--reason" or "--file" or "--ops-json"
                    or "--tone" or "--reply-length" or "--spoiler-guard"
                    or "--add-focus" or "--remove-focus"
                    or "--add-instruction" or "--remove-instruction" or "--set-instructions"))
                {
                    return Error($"unrecognized arguments: {token}");
                }

                string value;
                if (hasInline)
                {
                    value = inlineValue ?? "";
                }
                else
                {
                    if (index + 1 >= args.Count)
                    {
                        return Error($"argument {name}: expected one argument");
                    }

                    index++;
                    value = args[index];
                }

                usedOptions.Add(name);
                switch (name)
                {
                    case "--profile":
                        options.Profile = value;
                        break;
                    case "--config":
                        options.ConfigPath = value;
                        break;
                    case "--section":
                        if (!SectionChoices.Contains(value))
                        {
                            return Error(
                                $"argument --section: invalid choice: '{value}' "
                                + "(choose from 'all', 'gear', 'character', 'skills', 'passives', "
                                + "'loadout', 'goals', 'notes', 'handoff', 'player_profile')");
                        }

                        options.Section = value;
                        break;
                    case "--format":
                        if (!FormatChoices.Contains(value))
                        {
                            return Error(
                                $"argument --format: invalid choice: '{value}' (choose from 'json', 'text')");
                        }

                        options.Format = value;
                        break;
                    case "--rev":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rev))
                        {
                            return Error($"argument --rev: invalid int value: '{value}'");
                        }

                        options.Rev = rev;
                        break;
                    case "--limit":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int limit))
                        {
                            return Error($"argument --limit: invalid int value: '{value}'");
                        }

                        options.Limit = limit;
                        break;
                    case "--when":
                        if (!WhenChoices.Contains(value))
                        {
                            return Error(
                                $"argument --when: invalid choice: '{value}' (choose from 'now', 'after_turn')");
                        }

                        options.When = value;
                        break;
                    case "--reason":
                        options.Reason = value;
                        break;
                    case "--file":
                        options.File = value;
                        break;
                    case "--ops-json":
                        options.OpsJson = value;
                        break;
                    case "--tone":
                        options.Tone = value;
                        break;
                    case "--reply-length":
                        options.ReplyLength = value;
                        break;
                    case "--spoiler-guard":
                        options.SpoilerGuard = value;
                        break;
                    case "--add-focus":
                        options.AddFocusAreas.Add(value);
                        break;
                    case "--remove-focus":
                        options.RemoveFocusAreas.Add(value);
                        break;
                    case "--add-instruction":
                        options.AddInstruction = value;
                        break;
                    case "--remove-instruction":
                        options.RemoveInstruction = value;
                        break;
                    case "--set-instructions":
                        options.SetInstructions = value;
                        break;
                }

                continue;
            }

            if (command is null)
            {
                if (!CommandChoices.ContainsKey(token))
                {
                    return CommandChoiceError(token);
                }

                command = token;
            }
            else
            {
                positionals.Add(token);
            }
        }

        if (help)
        {
            return new CliParseResult { IsHelp = true };
        }

        if (version)
        {
            return new CliParseResult { IsVersion = true };
        }

        if (command is null)
        {
            return Error("the following arguments are required: command");
        }

        options.Command = command;
        string[] generic = ["--profile", "--offline", "--config"];

        switch (command)
        {
            case "show":
                if (positionals.Count > 0)
                {
                    return Error($"unrecognized arguments: {string.Join(" ", positionals)}");
                }

                string? showInvalid = FindDisallowed(usedOptions, generic, ["--section", "--raw", "--format"]);
                if (showInvalid is not null)
                {
                    return Error($"unrecognized arguments: {showInvalid}");
                }

                break;

            case "apply":
            {
                if (positionals.Count > 1)
                {
                    return Error($"unrecognized arguments: {string.Join(" ", positionals.Skip(1))}");
                }

                string? applyInvalid = FindDisallowed(
                    usedOptions,
                    generic,
                    ["--confirm", "--dry-run", "--reason", "--file", "--ops-json"]);
                if (applyInvalid is not null)
                {
                    return Error($"unrecognized arguments: {applyInvalid}");
                }

                if (positionals.Count == 1)
                {
                    if (options.File is not null)
                    {
                        return Error("apply accepts either a positional FILE or --file, not both");
                    }

                    options.File = positionals[0];
                }

                if (options.File is not null && options.OpsJson is not null)
                {
                    return Error("apply accepts either --file or --ops-json, not both");
                }

                break;
            }

            case "validate":
            {
                if (positionals.Count > 1)
                {
                    return Error($"unrecognized arguments: {string.Join(" ", positionals.Skip(1))}");
                }

                string? validateInvalid = FindDisallowed(usedOptions, generic, ["--file", "--ops-json"]);
                if (validateInvalid is not null)
                {
                    return Error($"unrecognized arguments: {validateInvalid}");
                }

                if (positionals.Count == 1)
                {
                    if (options.File is not null)
                    {
                        return Error("validate accepts either a positional FILE or --file, not both");
                    }

                    options.File = positionals[0];
                }

                if (options.File is not null && options.OpsJson is not null)
                {
                    return Error("validate accepts either --file or --ops-json, not both");
                }

                if (options.File is null && options.OpsJson is null)
                {
                    return Error("the following arguments are required: file");
                }

                break;
            }

            case "undo":
            {
                if (positionals.Count > 0)
                {
                    return Error($"unrecognized arguments: {string.Join(" ", positionals)}");
                }

                string? undoInvalid = FindDisallowed(usedOptions, generic, ["--rev"]);
                if (undoInvalid is not null)
                {
                    return Error($"unrecognized arguments: {undoInvalid}");
                }

                break;
            }

            case "history":
            {
                if (positionals.Count > 0)
                {
                    return Error($"unrecognized arguments: {string.Join(" ", positionals)}");
                }

                string? historyInvalid = FindDisallowed(usedOptions, generic, ["--limit"]);
                if (historyInvalid is not null)
                {
                    return Error($"unrecognized arguments: {historyInvalid}");
                }

                break;
            }

            case "session":
            {
                if (positionals.Count == 0)
                {
                    return Error("the following arguments are required: session_command");
                }

                if (!string.Equals(positionals[0], "compact", StringComparison.Ordinal))
                {
                    return Error(
                        $"argument session_command: invalid choice: '{positionals[0]}' (choose from 'compact')");
                }

                if (positionals.Count > 1)
                {
                    return Error($"unrecognized arguments: {string.Join(" ", positionals.Skip(1))}");
                }

                string? sessionInvalid = FindDisallowed(usedOptions, generic, ["--when"]);
                if (sessionInvalid is not null)
                {
                    return Error($"unrecognized arguments: {sessionInvalid}");
                }

                options.SessionCommand = "compact";
                break;
            }

            case "memory":
            {
                if (positionals.Count == 0)
                {
                    return Error("the following arguments are required: memory_command");
                }

                string memoryCommand = positionals[0];
                if (memoryCommand is not ("list" or "read" or "search"))
                {
                    return Error(
                        $"argument memory_command: invalid choice: '{memoryCommand}' (choose from 'list', 'read', 'search')");
                }

                string[] rest = [.. positionals.Skip(1)];
                string? memoryInvalid;
                switch (memoryCommand)
                {
                    case "list":
                        if (rest.Length > 0)
                        {
                            return Error($"unrecognized arguments: {string.Join(" ", rest)}");
                        }

                        memoryInvalid = FindDisallowed(usedOptions, generic, []);
                        break;
                    case "read":
                        if (rest.Length == 0)
                        {
                            return Error("the following arguments are required: target");
                        }

                        if (rest.Length > 1)
                        {
                            return Error($"unrecognized arguments: {string.Join(" ", rest.Skip(1))}");
                        }

                        options.MemoryTarget = rest[0];
                        memoryInvalid = FindDisallowed(usedOptions, generic, []);
                        break;
                    default:
                        if (rest.Length == 0)
                        {
                            return Error("the following arguments are required: query");
                        }

                        if (rest.Length > 1)
                        {
                            return Error($"unrecognized arguments: {string.Join(" ", rest.Skip(1))}");
                        }

                        options.MemoryQuery = rest[0];
                        memoryInvalid = FindDisallowed(usedOptions, generic, ["--limit"]);
                        break;
                }

                if (memoryInvalid is not null)
                {
                    return Error($"unrecognized arguments: {memoryInvalid}");
                }

                options.MemoryCommand = memoryCommand;
                break;
            }

            case "soul":
            {
                if (positionals.Count == 0)
                {
                    return Error("the following arguments are required: soul_command");
                }

                string soulCommand = positionals[0];
                if (soulCommand is not ("show" or "update" or "undo"))
                {
                    return Error(
                        $"argument soul_command: invalid choice: '{soulCommand}' (choose from 'show', 'update', 'undo')");
                }

                if (positionals.Count > 1)
                {
                    return Error($"unrecognized arguments: {string.Join(" ", positionals.Skip(1))}");
                }

                string? soulInvalid = soulCommand switch
                {
                    "show" => FindDisallowed(usedOptions, generic, []),
                    "update" => FindDisallowed(
                        usedOptions,
                        generic,
                        [
                            "--tone",
                            "--reply-length",
                            "--spoiler-guard",
                            "--add-focus",
                            "--remove-focus",
                            "--add-instruction",
                            "--remove-instruction",
                            "--set-instructions",
                            "--reason",
                        ]),
                    _ => FindDisallowed(usedOptions, generic, ["--rev"]),
                };
                if (soulInvalid is not null)
                {
                    return Error($"unrecognized arguments: {soulInvalid}");
                }

                options.SoulCommand = soulCommand;
                break;
            }
        }

        return new CliParseResult { Options = options };
    }

    private static string? FindDisallowed(
        HashSet<string> used,
        string[] generic,
        string[] allowed)
    {
        foreach (string option in used)
        {
            if (generic.Contains(option, StringComparer.Ordinal))
            {
                continue;
            }

            if (!allowed.Contains(option, StringComparer.Ordinal))
            {
                return option;
            }
        }

        return null;
    }

    private static CliParseResult CommandChoiceError(string value) =>
        Error(
            $"argument command: invalid choice: '{value}' "
            + "(choose from 'show', 'apply', 'validate', 'undo', 'history', 'session', 'memory', 'soul')");

    private static CliParseResult Error(string message) => new() { Error = message };
}
