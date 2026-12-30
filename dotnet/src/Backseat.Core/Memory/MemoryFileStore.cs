using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;
using Backseat.Core.Sessions;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Memory;

public sealed record MemoryFileEntry
{
    public string RelativePath { get; init; } = "";

    public string Kind { get; init; } = "topic";

    public string DisplayName { get; init; } = "";

    public long SizeBytes { get; init; }

    public int LineCount { get; init; }

    public string UpdatedAt { get; init; } = "";
}

public sealed record MemoryFactLine
{
    public string Date { get; init; } = "";

    public string Text { get; init; } = "";

    public string RawLine => $"- {Date} {Text}";
}

public sealed record MemorySearchHit
{
    public string RelativePath { get; init; } = "";

    public int LineNumber { get; init; }

    public string Snippet { get; init; } = "";

    public string SourceLabel { get; init; } = "";

    public DateOnly? EntryDate { get; init; }

    public double Score { get; init; }
}

public sealed record LegacyMemoryNote(string Text, string? CreatedAt = null);

/// <summary>
/// Two-tier per-profile memory storage strictly confined beneath
/// &lt;ProfilesDirectory&gt;/memory/&lt;safe-key&gt;/.
/// </summary>
public sealed class MemoryFileStore
{
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Regex FactLineRegex = new(
        @"\A- (\d{4}-\d{2}-\d{2}) (.+)\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IAtomicFileStore _fileStore;
    private readonly Func<DateTimeOffset> _utcNow;

    public MemoryFileStore(
        string memoryRoot,
        string profileKey,
        IAtomicFileStore? fileStore = null,
        Func<DateTimeOffset>? utcNow = null,
        ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(memoryRoot))
        {
            throw new ArgumentException("Memory root is required.", nameof(memoryRoot));
        }

        string safeKey = ChatSessionPath.SafeProfileKey(profileKey);
        ProfileDirectory = Path.GetFullPath(Path.Combine(memoryRoot, safeKey));
        IndexPath = Path.Combine(ProfileDirectory, "MEMORY.md");
        JournalDirectory = Path.Combine(ProfileDirectory, "journal");
        _fileStore = fileStore ?? new AtomicFileStore();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _logger = logger ?? NullLogger.Instance;
    }

    private readonly ILogger _logger;

    public string ProfileDirectory { get; }

    public string IndexPath { get; }

    public string JournalDirectory { get; }

    public bool IndexExists() => File.Exists(IndexPath);

    public IReadOnlyList<MemoryFactLine> ReadFacts() => ParseFacts(ReadIndexRaw());

    public string? ReadIndexRaw()
    {
        if (!File.Exists(IndexPath))
        {
            return null;
        }

        return ReadTextFile(Confine(IndexPath, "MEMORY.md"), "MEMORY.md");
    }

    public void WriteIndexRaw(string? content)
    {
        WriteAtomic(Confine(IndexPath, "MEMORY.md"), content ?? "");
    }

    /// <summary>
    /// One-time, non-destructive migration of legacy profile bullets and character.json
    /// notes into MEMORY.md. Never writes or resurrects entries when MEMORY.md already
    /// exists on disk (even as a 0-byte cleared file).
    /// </summary>
    public bool MigrateLegacyEntries(
        IReadOnlyList<string>? profileBullets,
        IReadOnlyList<LegacyMemoryNote>? legacyNotes = null)
    {
        if (IndexExists())
        {
            return false;
        }

        string today = TodayUtc();
        var candidates = new List<(string Date, string Text, int GroupOrder, int Sequence)>();

        if (profileBullets is not null)
        {
            for (int index = 0; index < profileBullets.Count; index++)
            {
                string bullet = profileBullets[index];
                if (bullet is null)
                {
                    continue;
                }

                candidates.Add((today, bullet, 0, index));
            }
        }

        if (legacyNotes is not null)
        {
            int count = legacyNotes.Count;
            for (int index = 0; index < count; index++)
            {
                LegacyMemoryNote note = legacyNotes[index];
                if (note is null || note.Text is null)
                {
                    continue;
                }

                string date = ParseIsoDateOrFallback(note.CreatedAt, today);
                // Reverse sequence so later-added notes appear first when dates tie.
                candidates.Add((date, note.Text, 1, count - 1 - index));
            }
        }

        if (candidates.Count == 0)
        {
            return false;
        }

        var ordered = candidates
            .OrderByDescending(item => item.Date, StringComparer.Ordinal)
            .ThenBy(item => item.GroupOrder)
            .ThenBy(item => item.Sequence);

        var facts = new List<MemoryFactLine>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string date, string rawText, int groupOrder, int _) in ordered)
        {
            if (facts.Count >= MemoryGuardrails.MaxMemoryLines)
            {
                _logger.LogWarning(
                    "Legacy memory entries for '{ProfileDirectory}' exceed {MaxLines} lines; extra entries were skipped",
                    ProfileDirectory,
                    MemoryGuardrails.MaxMemoryLines);
                break;
            }

            string fieldName = groupOrder == 0 ? "player_profile" : "legacy_note";
            string normalized;
            try
            {
                normalized = MemoryGuardrails.ValidateFactText(rawText, fieldName);
            }
            catch (MemoryOpError ex)
            {
                _logger.LogWarning(
                    "Skipping invalid {Field} entry during migration: {Reason}",
                    fieldName,
                    ex.Message);
                continue;
            }

            if (!seen.Add(normalized))
            {
                continue;
            }

            facts.Add(new MemoryFactLine
            {
                Date = date,
                Text = normalized,
            });
        }

        if (facts.Count == 0)
        {
            return false;
        }

        string content;
        while (true)
        {
            content = SerializeFacts(facts);
            if (Encoding.UTF8.GetByteCount(content) <= MemoryGuardrails.MaxMemoryBytes)
            {
                break;
            }

            if (facts.Count <= 1)
            {
                _logger.LogWarning(
                    "Legacy memory entries for '{ProfileDirectory}' exceed the MEMORY.md byte cap; migration skipped",
                    ProfileDirectory);
                return false;
            }

            facts.RemoveAt(facts.Count - 1);
        }

        try
        {
            WriteIndexRaw(content);
        }
        catch (MemoryOpError ex)
        {
            _logger.LogWarning(
                "Could not migrate legacy memory entries into MEMORY.md: {Reason}",
                ex.Message);
            return false;
        }

        _logger.LogInformation(
            "Migrated {Count} legacy memory entry/entries into {Path}",
            facts.Count,
            IndexPath);
        return true;
    }

    private static string ParseIsoDateOrFallback(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        string trimmed = raw.Trim();
        if (trimmed.Length >= 10)
        {
            string prefix = trimmed[..10];
            if (DateTime.TryParseExact(
                    prefix,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out _))
            {
                return prefix;
            }
        }

        if (DateTimeOffset.TryParse(
                trimmed,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsed))
        {
            return parsed.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return fallback;
    }

    public string ResolveConfinedTarget(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            throw Normalization.ValidationError("target", "is required");
        }

        string raw = target.Trim();
        if (raw.IndexOfAny(['\\', ':', '\0']) >= 0
            || raw.StartsWith('/')
            || raw.StartsWith('.'))
        {
            throw Normalization.ValidationError(
                "target",
                "must be a confined memory path");
        }

        if (string.Equals(raw, "MEMORY.md", StringComparison.OrdinalIgnoreCase))
        {
            return Confine(IndexPath, target);
        }

        if (raw.StartsWith("journal/", StringComparison.OrdinalIgnoreCase))
        {
            string rest = raw["journal/".Length..];
            if (rest.EndsWith(".md", StringComparison.Ordinal))
            {
                rest = rest[..^3];
            }

            string month = MemoryGuardrails.ValidateMonth(rest, "target");
            return Confine(Path.Combine(JournalDirectory, month + ".md"), target);
        }

        string slugPart = raw;
        if (slugPart.EndsWith(".md", StringComparison.Ordinal))
        {
            slugPart = slugPart[..^3];
        }

        string slug = MemoryGuardrails.ValidateSlug(slugPart, "target");
        return Confine(Path.Combine(ProfileDirectory, slug + ".md"), target);
    }

    public IReadOnlyList<MemoryFileEntry> ListFiles()
    {
        var entries = new List<MemoryFileEntry>();
        AddEntryIfExists(entries, IndexPath, "MEMORY.md", "index", "MEMORY.md");

        if (Directory.Exists(ProfileDirectory))
        {
            List<string> topicFiles;
            try
            {
                topicFiles = Directory.EnumerateFiles(ProfileDirectory, "*.md")
                    .Select(Path.GetFileName)
                    .Where(name => name is not null)
                    .Select(name => name!)
                    .Where(name => name.Length > 0 && name[0] != '.')
                    .Where(name => !string.Equals(name, "MEMORY.md", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToList();
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                _logger.LogWarning("Could not list memory topics in {Path}: {Reason}", ProfileDirectory, ex.Message);
                topicFiles = [];
            }

            foreach (string name in topicFiles)
            {
                if (!name.EndsWith(".md", StringComparison.Ordinal))
                {
                    continue;
                }

                string slug = name[..^3];
                if (!MemoryGuardrails.IsValidSlug(slug) || MemoryGuardrails.IsReservedSlug(slug))
                {
                    continue;
                }

                AddEntryIfExists(
                    entries,
                    Path.Combine(ProfileDirectory, name),
                    name,
                    "topic",
                    slug);
            }
        }

        if (Directory.Exists(JournalDirectory))
        {
            List<string> journalFiles;
            try
            {
                journalFiles = Directory.EnumerateFiles(JournalDirectory, "*.md")
                    .Select(Path.GetFileName)
                    .Where(name => name is not null)
                    .Select(name => name!)
                    .Where(name => name.Length > 0 && name[0] != '.')
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToList();
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                _logger.LogWarning("Could not list memory journals in {Path}: {Reason}", JournalDirectory, ex.Message);
                journalFiles = [];
            }

            foreach (string name in journalFiles)
            {
                if (!name.EndsWith(".md", StringComparison.Ordinal))
                {
                    continue;
                }

                string month = name[..^3];
                if (!IsValidMonth(month))
                {
                    continue;
                }

                AddEntryIfExists(
                    entries,
                    Path.Combine(JournalDirectory, name),
                    "journal/" + name,
                    "journal",
                    month);
            }
        }

        return entries;
    }

    public string ReadFile(string target)
    {
        string path = ResolveConfinedTarget(target);
        if (!File.Exists(path))
        {
            throw Normalization.ValidationError("target", $"memory file '{target}' does not exist");
        }

        return ReadTextFile(path, target);
    }

    public IReadOnlyList<MemorySearchHit> Search(string query, int limit = 20)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw Normalization.ValidationError("query", "must not be empty");
        }

        if (limit < 1)
        {
            throw Normalization.ValidationError("limit", "must be at least 1");
        }

        int clampedLimit = Math.Min(limit, MemoryGuardrails.MaxSearchLimit);
        string needle = query.Trim();
        var hits = new List<MemorySearchHit>();
        foreach (MemoryFileEntry entry in ListFiles())
        {
            string path;
            try
            {
                path = ResolveConfinedTarget(entry.RelativePath);
            }
            catch (MemoryOpError)
            {
                continue;
            }

            string[] lines;
            try
            {
                lines = ReadTextFile(path, entry.RelativePath)
                    .Split('\n');
            }
            catch (MemoryOpError)
            {
                continue;
            }

            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index].TrimEnd('\r');
                if (!line.Contains(needle, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string trimmed = line.Trim();
                hits.Add(new MemorySearchHit
                {
                    RelativePath = entry.RelativePath,
                    LineNumber = index + 1,
                    Snippet = Normalization.TakeRunes(trimmed, MemoryGuardrails.MaxSnippetChars),
                });
                if (hits.Count >= clampedLimit)
                {
                    return hits;
                }
            }
        }

        return hits;
    }

    public void WriteTopic(string slug, string content)
    {
        string validSlug = MemoryGuardrails.ValidateSlug(slug);
        string validContent = MemoryGuardrails.ValidateTopicContent(content);
        if (!File.Exists(TopicPath(validSlug)))
        {
            int topicCount = ListFiles().Count(entry =>
                string.Equals(entry.Kind, "topic", StringComparison.Ordinal));
            if (topicCount >= MemoryGuardrails.MaxTopicsPerProfile)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"At most {MemoryGuardrails.MaxTopicsPerProfile} topic files are allowed per profile",
                    hint: "Remove an unused topic first.");
            }
        }

        WriteAtomic(TopicPath(validSlug), validContent);
    }

    public bool RemoveTopic(string slug)
    {
        string validSlug = MemoryGuardrails.ValidateSlug(slug);
        string path = TopicPath(validSlug);
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Could not remove memory topic '{validSlug}': {ex.Message}");
        }
    }

    public string? ReadTopic(string slug)
    {
        string validSlug = MemoryGuardrails.ValidateSlug(slug);
        string path = TopicPath(validSlug);
        return File.Exists(path) ? ReadTextFile(path, validSlug + ".md") : null;
    }

    public string? ReadJournalRaw(string yearMonth)
    {
        string month = MemoryGuardrails.ValidateMonth(yearMonth);
        string path = JournalPath(month);
        return File.Exists(path) ? ReadTextFile(path, "journal/" + month + ".md") : null;
    }

    public void WriteJournalRaw(string yearMonth, string? content)
    {
        string month = MemoryGuardrails.ValidateMonth(yearMonth);
        string path = JournalPath(month);
        if (content is null)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not remove journal '{month}': {ex.Message}");
            }

            return;
        }

        WriteAtomic(path, content);
    }

    public (bool Changed, string YearMonth, string CanonicalContent) AppendJournalEntry(
        string entry,
        string? date = null)
    {
        string normalizedEntry = MemoryGuardrails.ValidateFactText(entry, "entry");
        string resolvedDate = date is null
            ? TodayUtc()
            : MemoryGuardrails.ValidateDate(date, "date");
        string yearMonth = resolvedDate[..7];
        string existing = ReadJournalRaw(yearMonth) ?? "";
        string line = $"- {resolvedDate} {normalizedEntry}";
        string[] existingLines = existing
            .Split('\n')
            .Select(item => item.TrimEnd('\r').Trim())
            .Where(item => item.Length > 0)
            .ToArray();
        if (existingLines.Contains(line, StringComparer.Ordinal))
        {
            return (false, yearMonth, existing);
        }

        var builder = new StringBuilder(existing);
        if (builder.Length > 0 && builder[^1] != '\n')
        {
            builder.Append('\n');
        }

        builder.Append(line).Append('\n');
        string updated = builder.ToString();
        if (existingLines.Length + 1 > MemoryGuardrails.MaxJournalEntriesPerMonth)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"Journal {yearMonth} would exceed {MemoryGuardrails.MaxJournalEntriesPerMonth} entries",
                hint: "Keep at most 500 journal entries per month.");
        }

        if (Encoding.UTF8.GetByteCount(updated) > MemoryGuardrails.MaxJournalBytes)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"Journal {yearMonth} would exceed the {MemoryGuardrails.MaxJournalBytes} byte limit",
                hint: "Archive or shorten older journal entries first.");
        }

        WriteAtomic(JournalPath(yearMonth), updated);
        return (true, yearMonth, updated);
    }

    public static IReadOnlyList<MemoryFactLine> ParseFacts(string? raw)
    {
        var facts = new List<MemoryFactLine>();
        if (string.IsNullOrEmpty(raw))
        {
            return facts;
        }

        foreach (string rawLine in raw.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r').Trim();
            if (line.Length == 0)
            {
                continue;
            }

            Match match = FactLineRegex.Match(line);
            if (!match.Success)
            {
                continue;
            }

            string date = match.Groups[1].Value;
            if (!DateTime.TryParseExact(
                    date,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out _))
            {
                continue;
            }

            string text = match.Groups[2].Value.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            facts.Add(new MemoryFactLine
            {
                Date = date,
                Text = text,
            });
        }

        return facts;
    }

    public static string SerializeFacts(IReadOnlyList<MemoryFactLine> facts)
    {
        if (facts.Count == 0)
        {
            return "";
        }

        var builder = new StringBuilder();
        foreach (MemoryFactLine fact in facts)
        {
            builder.Append("- ").Append(fact.Date).Append(' ').Append(fact.Text).Append('\n');
        }

        return builder.ToString();
    }

    internal void WriteTopicSnapshot(string slug, string content)
    {
        string validSlug = MemoryGuardrails.ValidateSlug(slug);
        WriteAtomic(TopicPath(validSlug), content);
    }

    internal string? ReadIndexForHistory() => ReadIndexRaw();

    internal string? ReadTopicForHistory(string slug) => ReadTopic(slug);

    internal string? ReadJournalForHistory(string month) => ReadJournalRaw(month);

    private static bool IsValidMonth(string month) =>
        MemoryGuardrails.IsValidMonth(month);

    private string TodayUtc() =>
        _utcNow().UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private string TopicPath(string slug) =>
        Confine(Path.Combine(ProfileDirectory, slug + ".md"), slug);

    private string JournalPath(string month) =>
        Confine(Path.Combine(JournalDirectory, month + ".md"), month);

    private string Confine(string candidate, string target)
    {
        string full = Path.GetFullPath(candidate);
        EnsureNoReparsePoint(ProfileDirectory, target);
        if (IsUnderDirectory(full, JournalDirectory))
        {
            EnsureNoReparsePoint(JournalDirectory, target);
        }

        string prefix = ProfileDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!full.StartsWith(prefix, comparison))
        {
            throw Normalization.ValidationError("target", $"path escapes memory directory: {target}");
        }

        EnsureNoReparsePoint(full, target);
        return full;
    }

    private static bool IsUnderDirectory(string fullPath, string directory)
    {
        string prefix = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return fullPath.StartsWith(prefix, comparison);
    }

    private static void EnsureNoReparsePoint(string path, string target)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            throw Normalization.ValidationError(
                "target",
                $"could not verify memory path is not a reparse point: {target}");
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw Normalization.ValidationError(
                "target",
                $"memory path must not traverse symlinks or reparse points: {target}");
        }
    }

    private void AddEntryIfExists(
        List<MemoryFileEntry> entries,
        string path,
        string relativePath,
        string kind,
        string displayName)
    {
        try
        {
            string confined = Confine(path, relativePath);
            var info = new FileInfo(confined);
            if (!info.Exists)
            {
                return;
            }

            string? content = ReadTextFile(confined, relativePath);
            entries.Add(new MemoryFileEntry
            {
                RelativePath = relativePath,
                Kind = kind,
                DisplayName = displayName,
                SizeBytes = info.Length,
                LineCount = CountLines(content),
                UpdatedAt = info.LastWriteTimeUtc
                    .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            });
        }
        catch (Exception ex) when (ex is MemoryOpError || IsFileAccessException(ex))
        {
            _logger.LogWarning("Could not stat memory file {Path}: {Reason}", path, ex.Message);
        }
    }

    private static int CountLines(string? content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return 0;
        }

        int lines = 0;
        foreach (char ch in content)
        {
            if (ch == '\n')
            {
                lines++;
            }
        }

        if (content[^1] != '\n')
        {
            lines++;
        }

        return lines;
    }

    private string ReadTextFile(string path, string label)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            string text = StrictUtf8.GetString(bytes);
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text[1..];
            }

            return text;
        }
        catch (Exception ex) when (IsFileAccessException(ex) || ex is DecoderFallbackException)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Could not read memory file '{label}': {ex.Message}");
        }
    }

    private void WriteAtomic(string path, string content)
    {
        try
        {
            _fileStore.WriteText(path, content);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Could not write memory file '{Path.GetFileName(path)}': {ex.Message}");
        }
    }

    private static bool IsFileAccessException(Exception ex)
    {
        return ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;
    }
}
