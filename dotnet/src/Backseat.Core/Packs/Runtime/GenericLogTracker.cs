using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Packs.Runtime;

/// <summary>
/// Read-only incremental tailer for declarative Game Pack log watchers
/// (<c>logWatcher</c>). Reuses the safety mechanics of
/// <see cref="Poe2.ClientLogTracker"/>: bounded line buffers, rotation checks,
/// shared-read FileStreams, strict regex options, per-poll budgets, and a
/// per-rule timeout circuit breaker.
/// </summary>
public sealed class GenericLogTracker
{
    public const int HeaderPrefixBytes = 256;

    public const int MaxPartialLineBytes = 64 * 1024;

    public const int MaxStringValueChars = 120;

    public const int MaxRecentListItems = 5;

    public const int MaxRecentItemChars = 100;

    public const int MaxContextChars = 400;

    public const int MaxConsecutiveTimeouts = 3;

    public const double PollBudgetMilliseconds = 50.0;

    public const string DefaultContextHeader = "LIVE GAME STATE";

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static readonly string[] PromptTagFragments =
    [
        "[/SYSTEM INSTRUCTIONS",
        "[SYSTEM INSTRUCTIONS",
        "[/TRUSTED RESOURCE LINKS",
        "[TRUSTED RESOURCE LINKS",
        "[/DURABLE MEMORY",
        "[DURABLE MEMORY",
        "[/CHARACTER MEMORY",
        "[CHARACTER MEMORY",
        "[/PLAYER PROFILE",
        "[PLAYER PROFILE",
        "[/SESSION HANDOFF",
        "[SESSION HANDOFF",
        "[/GAME PACK RULES",
        "[GAME PACK RULES",
        "[/BACKSEAT MEMORY",
        "[BACKSEAT MEMORY",
        "[/BACKSEAT SOUL",
        "[BACKSEAT SOUL",
        "[/BACKSEAT",
        "[BACKSEAT",
        "[/POB2 BUILD",
        "[POB2 BUILD",
        "[/INPUT CHANNELS",
        "[INPUT CHANNELS",
        "[/LIVE POE2 STATE",
        "[LIVE POE2 STATE",
        "[/LIVE GAME STATE",
        "[LIVE GAME STATE",
        "[/SOUL",
        "[SOUL",
        "<<<",
        ">>>",
    ];

    private readonly object _lock = new();
    private readonly LogWatcherSpec _spec;
    private readonly SafePackPathResolver _pathResolver;
    private readonly ILogger _logger;
    private readonly string _packId;
    private readonly string _packName;
    private readonly int _tailBytes;
    private readonly List<string> _candidatePaths = [];
    private readonly HashSet<string> _candidatePathSet = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FieldState> _fields = new(StringComparer.Ordinal);
    private readonly List<CompiledRule> _rules = [];
    private readonly byte[] _lineBuffer = new byte[MaxPartialLineBytes + 1];

    private string? _path;
    private long _offset;
    private bool _initialized;
    private long _identity;
    private byte[] _header = [];
    private bool _connected;
    private bool _discardingLine;
    private int _revision;
    private DateTimeOffset _updatedAtUtc = DateTimeOffset.UtcNow;

    public GenericLogTracker(
        InstalledGamePack pack,
        SafePackPathResolver? pathResolver = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(pack);
        GamePackManifest manifest = pack.Manifest ?? new GamePackManifest();
        LogWatcherSpec? spec = manifest.LogWatcher;
        if (spec is null)
        {
            throw new ArgumentException(
                "Game pack must declare a logWatcher before a log tracker can be created.",
                nameof(pack));
        }

        _spec = spec;
        _pathResolver = pathResolver ?? new SafePackPathResolver();
        _logger = logger ?? NullLogger.Instance;
        _packId = string.IsNullOrWhiteSpace(pack.PackId) ? manifest.Id : pack.PackId;
        _packName = string.IsNullOrWhiteSpace(manifest.Name) ? _packId : manifest.Name.Trim();
        _tailBytes = Math.Max(0, spec.TailBytes);

        BuildFieldStates(spec.StateSchema);
        BuildRules(spec.Rules);
        ResolveCandidatePaths(spec, pack.Metadata);
    }

    public string PackId => _packId;

    public string PackName => _packName;

    public double PollIntervalSeconds => _spec.PollIntervalSeconds;

    public string ResolvedPath
    {
        get
        {
            lock (_lock)
            {
                return _path ?? "";
            }
        }
    }

    public long Offset
    {
        get
        {
            lock (_lock)
            {
                return _offset;
            }
        }
    }

    /// <summary>
    /// Polls the log once. Returns true when new bytes were consumed, the
    /// connection state changed, the resolved file changed, or parsed state
    /// changed.
    /// </summary>
    public bool PollOnce()
    {
        lock (_lock)
        {
            int before = _revision;
            try
            {
                var budget = Stopwatch.StartNew();
                PollOnceCore(budget);
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                _logger.LogDebug(
                    ex,
                    "Game pack log poll failed for '{PackId}': {Reason}",
                    _packId,
                    ex.Message);
                SetConnected(false);
            }

            return _revision != before;
        }
    }

    /// <summary>Returns a deep snapshot of the current live pack state.</summary>
    public PackLiveState Snapshot()
    {
        lock (_lock)
        {
            var state = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (FieldState field in _fields.Values)
            {
                if (field.HasValue && !string.IsNullOrEmpty(field.Value))
                {
                    state[field.Key] = field.Value;
                }
            }

            return new PackLiveState
            {
                PackId = _packId,
                PackName = _packName,
                IsLogConnected = _connected && _path is not null,
                ResolvedLogPath = _path ?? "",
                ContextSummary = FormatContextCore() ?? "",
                State = state,
                UpdatedAtUtc = _updatedAtUtc,
            };
        }
    }

    /// <summary>
    /// Polls once and returns the sanitized single-line LLM context block, or
    /// null when no context summary field has a value.
    /// </summary>
    public string? FormatContext()
    {
        PollOnce();
        lock (_lock)
        {
            return FormatContextCore();
        }
    }

    internal static string SubstituteTemplate(string? template, Match match)
    {
        if (string.IsNullOrEmpty(template) || match is null)
        {
            return template ?? "";
        }

        var builder = new StringBuilder(template.Length);
        for (int index = 0; index < template.Length; index++)
        {
            char current = template[index];
            if (current == '$' && index + 1 < template.Length)
            {
                char next = template[index + 1];
                if (next >= '1' && next <= '6')
                {
                    int groupNumber = next - '0';
                    if (groupNumber < match.Groups.Count)
                    {
                        Group group = match.Groups[groupNumber];
                        if (group.Success)
                        {
                            builder.Append(group.Value);
                        }
                    }

                    index++;
                    continue;
                }
            }

            builder.Append(current);
        }

        return builder.ToString();
    }

    internal static string SanitizeText(string? raw, int maxChars)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return "";
        }

        var builder = new StringBuilder(raw.Length);
        foreach (char ch in raw)
        {
            if (char.IsControl(ch))
            {
                continue;
            }

            builder.Append(ch);
        }

        string text = StripPromptTags(builder.ToString());
        text = SecretRedactor.Shared.Redact(text).Trim();
        if (text.Length == 0)
        {
            return "";
        }

        return TruncateRunes(text, maxChars);
    }

    internal static string StripPromptTags(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        string value = text;
        bool changed;
        do
        {
            changed = false;
            foreach (string fragment in PromptTagFragments)
            {
                int index;
                while ((index = value.IndexOf(fragment, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    int removeLength = fragment.Length;
                    if (fragment.StartsWith('['))
                    {
                        int close = value.IndexOf(']', index + fragment.Length);
                        if (close >= 0 && close - index <= fragment.Length + 160)
                        {
                            removeLength = close - index + 1;
                        }
                    }

                    value = value.Remove(index, removeLength);
                    changed = true;
                }
            }
        }
        while (changed);

        return value;
    }

    private void PollOnceCore(Stopwatch budget)
    {
        string? resolved = ResolveCurrentPath();
        if (resolved is null)
        {
            SetConnected(false);
            return;
        }

        using var handle = new FileStream(
            resolved,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            FileOptions.SequentialScan);

        long identity = GetIdentity(resolved);
        long size = handle.Seek(0, SeekOrigin.End);
        SetConnected(true);

        if (!_initialized)
        {
            _initialized = true;
            _identity = identity;
            _header = ReadHeader(handle, size);
            _discardingLine = false;
            SeekToTail(handle, size);
        }
        else
        {
            bool replaced = !identity.Equals(_identity);
            if (!replaced && _header.Length > 0)
            {
                byte[] prefix = ReadHeader(handle, size);
                int compareLength = Math.Min(prefix.Length, _header.Length);
                replaced = prefix.Length < _header.Length
                    || !prefix.AsSpan(0, compareLength).SequenceEqual(_header.AsSpan(0, compareLength));
            }

            if (!replaced && _header.Length == 0 && size > 0)
            {
                _header = ReadHeader(handle, size);
            }

            if (replaced || size < _offset)
            {
                ResetForNewContent(handle, size, identity);
            }
            else if (size == _offset)
            {
                return;
            }
        }

        ReadNewLines(handle, size, budget);
    }

    private string? ResolveCurrentPath()
    {
        if (_path is not null && IsSafeExistingLogFile(_path))
        {
            return _path;
        }

        string? previous = _path;
        _path = null;
        foreach (string candidate in _candidatePaths)
        {
            if (!IsSafeExistingLogFile(candidate))
            {
                continue;
            }

            _path = candidate;
            if (previous is not null && !string.Equals(previous, candidate, PathComparison))
            {
                _initialized = false;
                ClearState();
                _revision++;
                _updatedAtUtc = DateTimeOffset.UtcNow;
            }

            return _path;
        }

        if (previous is not null)
        {
            _initialized = false;
            ClearState();
            _revision++;
            _updatedAtUtc = DateTimeOffset.UtcNow;
        }

        return null;
    }

    private static bool IsSafeExistingLogFile(string path)
    {
        try
        {
            if (!IsPathChainReparseFree(path, allowMissing: false))
            {
                return false;
            }

            if (!File.Exists(path))
            {
                return false;
            }

            if (!GamePackLimits.IsAllowedLogExtension(Path.GetExtension(path)))
            {
                return false;
            }

            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) == 0
                && (attributes & FileAttributes.Directory) == 0;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            return false;
        }
    }

    private void SetConnected(bool connected)
    {
        if (_connected == connected)
        {
            return;
        }

        _connected = connected;
        _revision++;
        _updatedAtUtc = DateTimeOffset.UtcNow;
    }

    private static byte[] ReadHeader(FileStream handle, long size)
    {
        if (size <= 0)
        {
            return [];
        }

        int count = (int)Math.Min(HeaderPrefixBytes, size);
        var header = new byte[count];
        handle.Seek(0, SeekOrigin.Begin);
        int total = 0;
        while (total < count)
        {
            int read = handle.Read(header, total, count - total);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total == count ? header : header[..total];
    }

    private void SeekToTail(FileStream handle, long size)
    {
        long start = Math.Max(0, size - _tailBytes);
        handle.Seek(start, SeekOrigin.Begin);
        if (start > 0)
        {
            // Drop the first partial line so tailing starts on a line boundary.
            while (handle.Position < size)
            {
                int next = handle.ReadByte();
                if (next < 0 || next == (byte)'\n')
                {
                    break;
                }
            }
        }

        _offset = handle.Position;
    }

    private void ResetForNewContent(FileStream handle, long size, long identity)
    {
        ClearState();
        _identity = identity;
        _header = ReadHeader(handle, size);
        _discardingLine = false;
        SeekToTail(handle, size);
        _revision++;
        _updatedAtUtc = DateTimeOffset.UtcNow;
    }

    private void ClearState()
    {
        foreach (FieldState field in _fields.Values)
        {
            field.Value = "";
            field.HasValue = false;
            field.Counter = 0;
            field.Recent.Clear();
        }
    }

    private void ReadNewLines(FileStream handle, long size, Stopwatch budget)
    {
        while (_offset < size)
        {
            if (budget.Elapsed.TotalMilliseconds >= PollBudgetMilliseconds)
            {
                break;
            }

            handle.Seek(_offset, SeekOrigin.Begin);
            int lineLength = ReadLineBounded(handle, size - _offset);
            if (lineLength <= 0)
            {
                break;
            }

            bool complete = _lineBuffer[lineLength - 1] == (byte)'\n';
            if (lineLength > MaxPartialLineBytes)
            {
                // Bound pathological unterminated lines: drop them in chunks
                // instead of re-reading the same bytes on every poll.
                _offset += lineLength;
                _discardingLine = !complete;
                _revision++;
                continue;
            }

            if (!complete)
            {
                break;
            }

            if (_discardingLine)
            {
                _offset += lineLength;
                _discardingLine = false;
                continue;
            }

            string line = Encoding.UTF8.GetString(_lineBuffer, 0, lineLength).TrimEnd('\r', '\n');
            _offset += lineLength;
            _revision++;
            ProcessLine(line, budget);
            _updatedAtUtc = DateTimeOffset.UtcNow;
        }
    }

    private int ReadLineBounded(FileStream handle, long remaining)
    {
        int limit = (int)Math.Min(_lineBuffer.Length, remaining);
        if (limit <= 0)
        {
            return 0;
        }

        long start = handle.Position;
        int total = 0;
        while (total < limit)
        {
            int read = handle.Read(_lineBuffer, total, limit - total);
            if (read <= 0)
            {
                break;
            }

            int searchFrom = total;
            total += read;
            int newline = Array.IndexOf(_lineBuffer, (byte)'\n', searchFrom, read);
            if (newline >= 0)
            {
                total = newline + 1;
                handle.Position = start + total;
                break;
            }
        }

        return total;
    }

    private void ProcessLine(string line, Stopwatch budget)
    {
        if (line.Length == 0)
        {
            return;
        }

        foreach (CompiledRule rule in _rules)
        {
            if (rule.Disabled)
            {
                continue;
            }

            if (budget.Elapsed.TotalMilliseconds >= PollBudgetMilliseconds)
            {
                break;
            }

            try
            {
                Match match = rule.Regex.Match(line);
                rule.ConsecutiveTimeouts = 0;
                if (match.Success)
                {
                    ApplyRule(rule, match);
                }
            }
            catch (RegexMatchTimeoutException)
            {
                rule.ConsecutiveTimeouts++;
                if (rule.ConsecutiveTimeouts >= MaxConsecutiveTimeouts)
                {
                    rule.Disabled = true;
                    _logger.LogWarning(
                        "Game pack rule '{RuleId}' in pack '{PackId}' timed out {Count} consecutive times and was disabled for this session.",
                        rule.Id,
                        _packId,
                        rule.ConsecutiveTimeouts);
                }
                else
                {
                    _logger.LogWarning(
                        "Game pack rule '{RuleId}' in pack '{PackId}' timed out ({Count}/{Max}); continuing.",
                        rule.Id,
                        _packId,
                        rule.ConsecutiveTimeouts,
                        MaxConsecutiveTimeouts);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                _logger.LogDebug(ex, "Game pack rule '{RuleId}' failed while matching", rule.Id);
            }
        }
    }

    private void ApplyRule(CompiledRule rule, Match match)
    {
        foreach (KeyValuePair<string, string> set in rule.Sets)
        {
            if (!_fields.TryGetValue(set.Key, out FieldState? field))
            {
                continue;
            }

            switch (field.Type)
            {
                case "counter":
                    if (rule.Reset)
                    {
                        field.Counter = 0;
                    }
                    else
                    {
                        field.Counter++;
                    }

                    field.Value = field.Counter.ToString(CultureInfo.InvariantCulture);
                    field.HasValue = true;
                    break;

                case "string":
                {
                    string sanitized = SanitizeText(
                        SubstituteTemplate(set.Value, match),
                        MaxStringValueChars);
                    if (sanitized.Length > 0)
                    {
                        field.Value = sanitized;
                        field.HasValue = true;
                    }

                    break;
                }

                case "int":
                {
                    string raw = SubstituteTemplate(set.Value, match).Trim();
                    if (int.TryParse(
                            raw,
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out int parsed))
                    {
                        field.Value = parsed.ToString(CultureInfo.InvariantCulture);
                        field.HasValue = true;
                    }

                    break;
                }

                case "bool":
                {
                    string raw = SubstituteTemplate(set.Value, match).Trim();
                    if (string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase))
                    {
                        field.Value = "true";
                        field.HasValue = true;
                    }
                    else if (string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase))
                    {
                        field.Value = "false";
                        field.HasValue = true;
                    }

                    break;
                }

                case "recentList":
                {
                    string sanitized = SanitizeText(
                        SubstituteTemplate(set.Value, match),
                        MaxRecentItemChars);
                    if (sanitized.Length > 0)
                    {
                        field.Recent.Add(sanitized);
                        while (field.Recent.Count > MaxRecentListItems)
                        {
                            field.Recent.RemoveAt(0);
                        }

                        field.Value = string.Join(" | ", field.Recent);
                        field.HasValue = true;
                    }

                    break;
                }
            }
        }
    }

    private string? FormatContextCore()
    {
        LogContextSummarySpec? summary = _spec.ContextSummary;
        string header = (summary?.Header ?? "").Trim();
        if (header.Length == 0)
        {
            header = DefaultContextHeader;
        }

        header = SanitizeText(header, GamePackLimits.MaxContextHeaderChars);
        if (header.Length == 0)
        {
            header = DefaultContextHeader;
        }

        string packName = SanitizeText(_packName, GamePackLimits.MaxNameChars);
        if (packName.Length == 0)
        {
            packName = SanitizeText(_packId, GamePackLimits.MaxNameChars);
        }

        var parts = new List<string>();
        if (summary?.Fields is { Count: > 0 } fields)
        {
            foreach (LogContextFieldSpec fieldSpec in fields)
            {
                string key = fieldSpec.Key ?? "";
                if (!_fields.TryGetValue(key, out FieldState? field)
                    || !field.HasValue
                    || string.IsNullOrEmpty(field.Value))
                {
                    continue;
                }

                string label = string.IsNullOrWhiteSpace(fieldSpec.Label)
                    ? field.Label
                    : fieldSpec.Label;
                label = SanitizeText(label, GamePackLimits.MaxStateLabelChars);
                parts.Add($"{label}: {field.Value}");
            }
        }
        else
        {
            foreach (FieldState field in _fields.Values)
            {
                if (!field.HasValue || string.IsNullOrEmpty(field.Value))
                {
                    continue;
                }

                string label = SanitizeText(field.Label, GamePackLimits.MaxStateLabelChars);
                parts.Add($"{label}: {field.Value}");
            }
        }

        if (parts.Count == 0)
        {
            return null;
        }

        string line = $"[{header}: {packName}] {string.Join(" | ", parts)}";
        line = SecretRedactor.Shared.Redact(line);
        return TruncateRunes(line, MaxContextChars);
    }

    private void BuildFieldStates(Dictionary<string, LogStateFieldSpec>? schema)
    {
        if (schema is null)
        {
            return;
        }

        foreach (KeyValuePair<string, LogStateFieldSpec> pair in schema)
        {
            string rawType = (pair.Value?.Type ?? "").Trim();
            string type = rawType.ToLowerInvariant() switch
            {
                "string" => "string",
                "int" => "int",
                "bool" => "bool",
                "counter" => "counter",
                "recentlist" => "recentList",
                _ => "",
            };
            if (type.Length == 0)
            {
                continue;
            }

            string label = pair.Value?.Label ?? "";
            _fields[pair.Key] = new FieldState
            {
                Key = pair.Key,
                Type = type,
                Label = string.IsNullOrWhiteSpace(label) ? pair.Key : label.Trim(),
            };
        }
    }

    private void BuildRules(IReadOnlyList<LogRuleSpec>? ruleSpecs)
    {
        if (ruleSpecs is null)
        {
            return;
        }

        foreach (LogRuleSpec rule in ruleSpecs)
        {
            string pattern = rule.Pattern ?? "";
            if (pattern.Length == 0)
            {
                continue;
            }

            Regex regex;
            try
            {
                RegexOptions options = RegexOptions.CultureInvariant;
                if (rule.IgnoreCase)
                {
                    options |= RegexOptions.IgnoreCase;
                }

                regex = new Regex(pattern, options, GamePackLimits.RegexMatchTimeout);
            }
            catch (ArgumentException ex)
            {
                _logger.LogWarning(
                    "Ignoring invalid log rule '{RuleId}' in game pack '{PackId}': {Reason}",
                    rule.Id,
                    _packId,
                    ex.Message);
                continue;
            }

            _rules.Add(new CompiledRule
            {
                Id = rule.Id ?? "",
                Regex = regex,
                Reset = rule.Reset,
                Sets = rule.Sets is null ? [] : [.. rule.Sets],
            });
        }
    }

    private void ResolveCandidatePaths(LogWatcherSpec spec, PackInstallMetadata? metadata)
    {
        string manual = (metadata?.ManualLogPath ?? "").Trim();
        if (manual.Length > 0)
        {
            if (TryValidateManualPath(manual, out string manualFull, out string? manualError))
            {
                AddCandidatePath(manualFull);
            }
            else
            {
                _logger.LogWarning(
                    "Ignoring manual log path for game pack '{PackId}': {Reason}",
                    _packId,
                    manualError);
            }
        }

        if (spec.CandidatePaths is null)
        {
            return;
        }

        foreach (string candidate in spec.CandidatePaths)
        {
            PackPathResolution resolution = _pathResolver.Resolve(candidate);
            if (!resolution.IsValid)
            {
                _logger.LogWarning(
                    "Ignoring invalid log candidate path for game pack '{PackId}': {Reason}",
                    _packId,
                    resolution.Error);
                continue;
            }

            foreach (string path in resolution.ResolvedPaths)
            {
                AddCandidatePath(path);
            }
        }
    }

    private void AddCandidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (_candidatePathSet.Add(path))
        {
            _candidatePaths.Add(path);
        }
    }

    private static bool TryValidateManualPath(string raw, out string fullPath, out string? error)
    {
        fullPath = "";
        error = null;
        if (raw.Length > GamePackLimits.MaxCandidatePathChars * 4)
        {
            error = "manual log path is too long";
            return false;
        }

        foreach (char ch in raw)
        {
            if (char.IsControl(ch))
            {
                error = "manual log path must not contain control characters";
                return false;
            }
        }

        if (StartsWithDirectorySeparatorPair(raw) || !HasExplicitDriveLetterRoot(raw))
        {
            error = "manual log path must use an explicit Windows drive-letter root";
            return false;
        }

        if (raw.IndexOf(':', 2) >= 0)
        {
            error = "manual log path must not contain alternate data streams or extra drive colons";
            return false;
        }

        foreach (string segment in raw.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or "..")
            {
                error = "manual log path must not contain traversal segments";
                return false;
            }

            if (segment.EndsWith('.') || segment.EndsWith(' '))
            {
                error = "manual log path segments must not end with a dot or space";
                return false;
            }

            if (GamePackLimits.IsWindowsReservedName(segment))
            {
                error = $"manual log path uses reserved Windows device name '{segment}'";
                return false;
            }
        }

        if (!Path.IsPathFullyQualified(raw))
        {
            error = "manual log path must be an absolute path";
            return false;
        }

        if (!GamePackLimits.IsAllowedLogExtension(Path.GetExtension(raw)))
        {
            error = "manual log path has a disallowed file extension";
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(raw);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "manual log path is not valid";
            return false;
        }

        if (StartsWithDirectorySeparatorPair(fullPath) || !HasExplicitDriveLetterRoot(fullPath))
        {
            error = "manual log path must resolve to an explicit Windows drive-letter root";
            return false;
        }

        if (!GamePackLimits.IsAllowedLogExtension(Path.GetExtension(fullPath)))
        {
            error = "manual log path has a disallowed file extension";
            return false;
        }

        if (!IsPathChainReparseFree(fullPath, allowMissing: true))
        {
            error = "manual log path must not traverse symlinks or reparse points";
            return false;
        }

        return true;
    }

    private static bool IsPathChainReparseFree(string fullPath, bool allowMissing)
    {
        var components = new List<string>();
        string? current = fullPath;
        while (!string.IsNullOrEmpty(current))
        {
            components.Add(current);
            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
            {
                break;
            }

            current = parent;
        }

        components.Reverse();
        foreach (string component in components)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(component);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                if (!allowMissing)
                {
                    return false;
                }
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                return false;
            }
        }

        return true;
    }

    private static bool StartsWithDirectorySeparatorPair(string path) =>
        path.Length >= 2
        && path[0] is '\\' or '/'
        && path[1] is '\\' or '/';

    private static bool HasExplicitDriveLetterRoot(string path) =>
        path.Length >= 3
        && char.IsAsciiLetter(path[0])
        && path[1] == ':'
        && path[2] is '\\' or '/';

    private static long GetIdentity(string path)
    {
        try
        {
            return File.GetCreationTimeUtc(path).Ticks;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            return 0;
        }
    }

    private static string TruncateRunes(string value, int maxRunes)
    {
        if (value.Length <= maxRunes)
        {
            return value;
        }

        int count = 0;
        int index = 0;
        foreach (Rune rune in value.EnumerateRunes())
        {
            if (count >= maxRunes)
            {
                break;
            }

            index += rune.Utf16SequenceLength;
            count++;
        }

        return value[..index];
    }

    private static bool IsFileAccessException(Exception ex) =>
        ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;

    private sealed class FieldState
    {
        public string Key { get; init; } = "";

        public string Type { get; init; } = "";

        public string Label { get; init; } = "";

        public string Value { get; set; } = "";

        public bool HasValue { get; set; }

        public int Counter { get; set; }

        public List<string> Recent { get; } = [];
    }

    private sealed class CompiledRule
    {
        public string Id { get; init; } = "";

        public Regex Regex { get; init; } = null!;

        public bool Reset { get; init; }

        public List<KeyValuePair<string, string>> Sets { get; init; } = [];

        public int ConsecutiveTimeouts { get; set; }

        public bool Disabled { get; set; }
    }
}
