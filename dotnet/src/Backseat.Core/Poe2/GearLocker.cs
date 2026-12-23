using System.Text;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;

namespace Backseat.Core.Poe2;

/// <summary>
/// Stores the last-equipped PoE2 item per slot in a readable Markdown file.
/// Mirrors Python game_copilot.poe2.gear_locker.GearLocker.
/// </summary>
public sealed partial class GearLocker
{
    public const string MarkdownHeader = "# Equipped PoE2 Gear Snapshot";

    private static readonly HashSet<string> FlaskCharmSlots = new(StringComparer.Ordinal)
    {
        "Life Flask",
        "Mana Flask",
        "Charm 1",
        "Charm 2",
        "Charm 3",
    };

    private readonly object _lock = new();
    private readonly string _path;
    private readonly IAtomicFileStore? _fileStore;
    private readonly Dictionary<string, string> _slots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _writeSeq = new(StringComparer.Ordinal);
    private int _seq;
    private (long MtimeTicks, long Size)? _stat;

    public GearLocker(string path, IAtomicFileStore? fileStore = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Gear file path is required.", nameof(path));
        }

        _path = path;
        _fileStore = fileStore;
        Load();
    }

    internal GearLocker(string path, GearLocker source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(source);

        _path = path;
        _fileStore = null;
        lock (source._lock)
        {
            foreach (KeyValuePair<string, string> pair in source._slots)
            {
                _slots[pair.Key] = pair.Value;
            }

            foreach (KeyValuePair<string, int> pair in source._writeSeq)
            {
                _writeSeq[pair.Key] = pair.Value;
            }

            _seq = source._seq;
        }
    }

    public string FilePath => _path;

    [GeneratedRegex(@"^###\s*Slot:\s*(.+?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownSlotRegex();

    [GeneratedRegex(@"(?m)^-{8,}\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex SummarySeparatorRegex();

    public void SyncStat()
    {
        lock (_lock)
        {
            _stat = FileStat();
        }
    }

    internal void CopyStateFrom(GearLocker source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(this, source))
        {
            return;
        }

        Dictionary<string, string> slots;
        Dictionary<string, int> writeSeq;
        int seq;
        lock (source._lock)
        {
            slots = new Dictionary<string, string>(source._slots, StringComparer.Ordinal);
            writeSeq = new Dictionary<string, int>(source._writeSeq, StringComparer.Ordinal);
            seq = source._seq;
        }

        lock (_lock)
        {
            _slots.Clear();
            foreach (KeyValuePair<string, string> pair in slots)
            {
                _slots[pair.Key] = pair.Value;
            }

            _writeSeq.Clear();
            foreach (KeyValuePair<string, int> pair in writeSeq)
            {
                _writeSeq[pair.Key] = pair.Value;
            }

            _seq = seq;
        }
    }

    public ParsedPoe2Item SetItem(string rawText, string? slot = null)
    {
        lock (_lock)
        {
            ParsedPoe2Item resolved = StoreItem(rawText, slot);
            Write();
            return resolved;
        }
    }

    public ParsedPoe2Item SaveFromClipboard(string clipboardText)
    {
        return SetItem(clipboardText);
    }

    public bool ReloadIfChanged()
    {
        lock (_lock)
        {
            (long MtimeTicks, long Size)? before = _stat;
            if (FileStat() == before)
            {
                return false;
            }

            Load();
            return _stat != before;
        }
    }

    public string RenderBytes()
    {
        lock (_lock)
        {
            return RenderMarkdown();
        }
    }

    public Dictionary<string, string> Slots()
    {
        lock (_lock)
        {
            return new Dictionary<string, string>(_slots, StringComparer.Ordinal);
        }
    }

    public bool RemoveSlot(string slot)
    {
        lock (_lock)
        {
            if (!_slots.Remove(slot))
            {
                return false;
            }

            _writeSeq.Remove(slot);
            if (_slots.Count > 0)
            {
                Write();
            }
            else
            {
                DeleteFileIfPresent();
                _stat = null;
            }

            return true;
        }
    }

    public IReadOnlyList<GearSlotInfo> ListSlotDetails()
    {
        Dictionary<string, string> snapshot;
        lock (_lock)
        {
            snapshot = new Dictionary<string, string>(_slots, StringComparer.Ordinal);
        }

        var ordered = new List<string>(ItemParser.SlotOrder);
        ordered.AddRange(snapshot.Keys
            .Where(slot => !ItemParser.SlotOrder.Contains(slot, StringComparer.Ordinal))
            .OrderBy(slot => slot, StringComparer.Ordinal));

        var details = new List<GearSlotInfo>(ordered.Count);
        foreach (string slot in ordered)
        {
            string group = FlaskCharmSlots.Contains(slot) ? "flasks_charms" : "equipment";
            if (!snapshot.TryGetValue(slot, out string? raw) || string.IsNullOrEmpty(raw))
            {
                details.Add(new GearSlotInfo
                {
                    Slot = slot,
                    Group = group,
                    Occupied = false,
                });
                continue;
            }

            string name = slot;
            string baseType = "";
            string itemClass = "";
            string rarity = "";
            try
            {
                ParsedPoe2Item parsed = ItemParser.Parse(raw);
                name = parsed.Name.Length > 0 ? parsed.Name : slot;
                baseType = parsed.BaseType;
                itemClass = parsed.ItemClass;
                rarity = parsed.Rarity;
            }
            catch (FormatException)
            {
                // Preserve raw text for malformed or hand-edited blocks.
            }

            details.Add(new GearSlotInfo
            {
                Slot = slot,
                Group = group,
                Occupied = true,
                Name = name,
                BaseType = baseType,
                ItemClass = itemClass,
                Rarity = rarity,
                RawText = raw,
                SummaryLines = ExtractSummaryLines(raw),
            });
        }

        return details;
    }

    public string FormatUpdateContext(ParsedPoe2Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return $"[EQUIPPED GEAR UPDATED - {item.Slot}: {item.Name}]\n{item.RawText}";
    }

    public void Clear()
    {
        lock (_lock)
        {
            _slots.Clear();
            _writeSeq.Clear();
            _seq = 0;
            DeleteFileIfPresent();
            _stat = null;
        }
    }

    private static Dictionary<string, string> ParseSavedMarkdown(string text)
    {
        string normalized = ItemParser.NormalizeLineEndings(text);
        string[] lines = normalized.Split('\n');
        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
        int idx = 0;
        while (idx < lines.Length)
        {
            Match match = MarkdownSlotRegex().Match(lines[idx].Trim());
            if (!match.Success)
            {
                idx++;
                continue;
            }

            string slot = match.Groups[1].Value.Trim();
            idx++;
            while (idx < lines.Length && !lines[idx].TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                idx++;
            }

            if (idx >= lines.Length)
            {
                break;
            }

            // Skip the opening fence and collect until the closing fence.
            idx++;
            var contentLines = new List<string>();
            while (idx < lines.Length && !lines[idx].TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                contentLines.Add(lines[idx]);
                idx++;
            }

            idx++; // skip closing fence
            if (slot.Length > 0)
            {
                slots[slot] = string.Join("\n", contentLines).Trim();
            }
        }

        return slots;
    }

    private static List<string> OrderedSlotNames(IEnumerable<string> slots)
    {
        var present = new HashSet<string>(slots, StringComparer.Ordinal);
        var ordered = new List<string>();
        foreach (string slot in ItemParser.SlotOrder)
        {
            if (present.Contains(slot))
            {
                ordered.Add(slot);
            }
        }

        ordered.AddRange(present
            .Where(slot => !ItemParser.SlotOrder.Contains(slot, StringComparer.Ordinal))
            .OrderBy(slot => slot, StringComparer.Ordinal));
        return ordered;
    }

    private static List<string> ExtractSummaryLines(string rawText)
    {
        string normalized = rawText.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] sections = SummarySeparatorRegex().Split(normalized);
        var summary = new List<string>();

        // Skip section 0 (Item Class / Rarity / Name).
        for (int s = 1; s < sections.Length; s++)
        {
            var section = new List<string>();
            using (var reader = new StringReader(sections[s]))
            {
                while (reader.ReadLine() is { } line)
                {
                    string stripped = line.Trim();
                    if (stripped.Length > 0)
                    {
                        section.Add(stripped);
                    }
                }
            }

            if (section.Count == 0)
            {
                continue;
            }

            if (section.All(line =>
                    line.StartsWith("item level:", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("requirements:", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("level:", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("int:", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("str:", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("dex:", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            foreach (string line in section)
            {
                if (line.StartsWith("note:", StringComparison.OrdinalIgnoreCase) || line.StartsWith('('))
                {
                    continue;
                }

                summary.Add(line);
                if (summary.Count >= 8)
                {
                    return summary;
                }
            }
        }

        return summary;
    }

    private (long MtimeTicks, long Size)? FileStat()
    {
        try
        {
            var info = new FileInfo(_path);
            if (!info.Exists)
            {
                return null;
            }

            return (info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            return null;
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
        {
            _slots.Clear();
            _writeSeq.Clear();
            _seq = 0;
            _stat = null;
            return;
        }

        string text;
        try
        {
            text = File.ReadAllText(_path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            // Keep the previous in-memory slots so the next reload retries.
            return;
        }

        _slots.Clear();
        _writeSeq.Clear();
        _seq = 0;
        Dictionary<string, string> loaded = ParseSavedMarkdown(text);
        foreach (string slot in OrderedSlotNames(loaded.Keys))
        {
            if (!loaded.TryGetValue(slot, out string? raw))
            {
                continue;
            }

            _slots[slot] = raw;
            _seq++;
            _writeSeq[slot] = _seq;
        }

        _stat = FileStat();
    }

    private string ResolveSlot(ParsedPoe2Item item)
    {
        if (!TryGetFamily(item.Slot, out string[] family))
        {
            return item.Slot;
        }

        // 1. Overwrite the same slot if the same item is already equipped.
        foreach (string slot in family)
        {
            if (!_slots.TryGetValue(slot, out string? existing))
            {
                continue;
            }

            if (string.Equals(existing, item.RawText, StringComparison.Ordinal))
            {
                return slot;
            }

            ParsedPoe2Item existingItem;
            try
            {
                existingItem = ItemParser.Parse(existing);
            }
            catch (FormatException)
            {
                continue;
            }

            if (existingItem.Name.Length > 0 && string.Equals(existingItem.Name, item.Name, StringComparison.Ordinal))
            {
                return slot;
            }
        }

        // 2. Pick the first empty slot.
        foreach (string slot in family)
        {
            if (!_slots.ContainsKey(slot))
            {
                return slot;
            }
        }

        // 3. Rotate: replace the oldest-written slot in the family.
        string oldestSlot = family[0];
        int oldestSeq = _writeSeq.GetValueOrDefault(oldestSlot, -1);
        for (int i = 1; i < family.Length; i++)
        {
            int seq = _writeSeq.GetValueOrDefault(family[i], -1);
            if (seq < oldestSeq)
            {
                oldestSeq = seq;
                oldestSlot = family[i];
            }
        }

        return oldestSlot;
    }

    private static bool TryGetFamily(string defaultSlot, out string[] family)
    {
        switch (defaultSlot)
        {
            case "Ring":
                family = ["Ring 1", "Ring 2"];
                return true;
            case "Charm":
                family = ["Charm 1", "Charm 2", "Charm 3"];
                return true;
            default:
                family = [];
                return false;
        }
    }

    private ParsedPoe2Item StoreItem(string rawText, string? slot)
    {
        ParsedPoe2Item parsed = ItemParser.Parse(rawText);
        if (ItemParser.HasReservedPromptMarkers(parsed.RawText))
        {
            throw new FormatException("Item text must not contain reserved prompt markers");
        }

        string resolvedSlot = slot is not null
            ? ItemParser.ValidateExplicitSlot(parsed, slot)
            : ResolveSlot(parsed);
        ParsedPoe2Item resolved = parsed with { Slot = resolvedSlot };
        _slots[resolvedSlot] = resolved.RawText;
        _seq++;
        _writeSeq[resolvedSlot] = _seq;
        return resolved;
    }

    private string RenderMarkdown()
    {
        var blocks = new List<string>();
        foreach (string slot in OrderedSlotNames(_slots.Keys))
        {
            string raw = _slots[slot];
            blocks.Add($"### Slot: {slot}\n```text\n{raw}\n```");
        }

        string body = string.Join("\n\n", blocks);
        if (body.Length > 0)
        {
            return $"{MarkdownHeader}\n\n{body}\n";
        }

        return $"{MarkdownHeader}\n";
    }

    private void Write()
    {
        string? parent = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        string content = RenderMarkdown();
        if (_fileStore is not null)
        {
            _fileStore.WriteText(_path, content);
        }
        else
        {
            WriteAtomically(content);
        }

        _stat = FileStat();
    }

    private void WriteAtomically(string content)
    {
        string? parent = System.IO.Path.GetDirectoryName(_path);
        string directory = string.IsNullOrEmpty(parent) ? "." : parent;
        string fileName = System.IO.Path.GetFileName(_path);
        string tempPath = System.IO.Path.Combine(
            directory,
            $".{fileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, utf8))
            {
                writer.Write(content);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            MoveWithRetry(tempPath, _path);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                // Best-effort temp cleanup.
            }

            throw;
        }
    }

    private static void MoveWithRetry(string sourcePath, string targetPath)
    {
        int[] delays = [0, 50, 100, 200];
        for (int attempt = 0; attempt < delays.Length; attempt++)
        {
            try
            {
                if (delays[attempt] > 0)
                {
                    Thread.Sleep(delays[attempt]);
                }

                File.Move(sourcePath, targetPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == delays.Length - 1)
                {
                    throw;
                }
            }
        }
    }

    private void DeleteFileIfPresent()
    {
        try
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }
        }
        catch (FileNotFoundException)
        {
            // Already gone.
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
