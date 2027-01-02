using System.Numerics;
using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;

namespace Backseat.Core.Imaging;

/// <summary>
/// FIFO queues of staged screenshots and clipboard texts with TTL expiry.
/// Mirrors Python game_copilot.staging.StagingManager, with all operations
/// guarded by a private lock because hotkey and UI commands can arrive from
/// different threads before serialization.
/// </summary>
public sealed class StagingManager : IStagingManager
{
    public const int MaxItemTextBytes = 16 * 1024;

    // Two screenshots whose 64-bit difference hashes differ in at most this many
    // bits show the same scene; sending both only costs tokens and latency.
    internal const int DHashDuplicateBits = 2;

    private readonly object _gate = new();
    private readonly ScreenConfig _cfg;
    private readonly IClock _clock;
    private readonly List<ImageEntry> _images = [];
    private readonly List<ClipEntry> _clips = [];
    private int _nextId;

    public StagingManager(ScreenConfig cfg, IClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        _cfg = cfg;
        _clock = clock ?? new SystemClock();
    }

    public int AddImage(CapturedImage image) => AddImage(image, null);

    public int AddImage(CapturedImage image, string? label)
    {
        ArgumentNullException.ThrowIfNull(image);
        lock (_gate)
        {
            double now = PurgeAll();
            _images.Add(new ImageEntry(
                NewId("img"),
                image,
                now,
                label,
                ImagePreview.FromCapturedImage(image)));
            Cap(_images, _cfg.MaxStagedImages);
            return _images.Count;
        }
    }

    public int AddClipboard(string? text)
    {
        return AddClipboard(text, null, null);
    }

    public int AddClipboard(string? text, string? label, string? detail)
    {
        return AddClipboard(text, label, detail, out _);
    }

    public int AddClipboard(
        string? text,
        string? label,
        string? detail,
        out IReadOnlyList<string> evictedLabels)
    {
        lock (_gate)
        {
            double now = PurgeAll();
            if (string.IsNullOrWhiteSpace(text))
            {
                evictedLabels = [];
                return _clips.Count;
            }

            _clips.Add(new ClipEntry(NewId("clip"), text, now, label, detail));
            int limit = Math.Max(1, _cfg.MaxStagedClips);
            if (_clips.Count > limit)
            {
                int removeCount = _clips.Count - limit;
                var evicted = new List<string>(removeCount);
                for (int index = 0; index < removeCount; index++)
                {
                    evicted.Add(ResolveClipDisplay(_clips[index]).Label ?? string.Empty);
                }

                _clips.RemoveRange(0, removeCount);
                evictedLabels = evicted;
            }
            else
            {
                evictedLabels = [];
            }

            return _clips.Count;
        }
    }

    public bool RemoveItem(string itemId)
    {
        lock (_gate)
        {
            PurgeAll();
            for (int i = 0; i < _images.Count; i++)
            {
                if (string.Equals(_images[i].Id, itemId, StringComparison.Ordinal))
                {
                    _images.RemoveAt(i);
                    return true;
                }
            }

            for (int i = 0; i < _clips.Count; i++)
            {
                if (string.Equals(_clips[i].Id, itemId, StringComparison.Ordinal))
                {
                    _clips.RemoveAt(i);
                    return true;
                }
            }

            return false;
        }
    }

    public int RemoveClipboardByText(string? text)
    {
        string normalized = NormalizeClipboardText(text);
        if (normalized.Length == 0)
        {
            return 0;
        }

        lock (_gate)
        {
            PurgeAll();
            return _clips.RemoveAll(entry =>
                string.Equals(NormalizeClipboardText(entry.Text), normalized, StringComparison.Ordinal));
        }
    }

    public (IReadOnlyList<StagedItemInfo> Images, IReadOnlyList<StagedItemInfo> Clips) ListItems()
    {
        lock (_gate)
        {
            double now = PurgeAll();
            double ttl = _cfg.StagingTtlSeconds;
            double wallNow = _clock.UnixSeconds;

            var images = new List<StagedItemInfo>(_images.Count);
            for (int index = 0; index < _images.Count; index++)
            {
                ImageEntry entry = _images[index];
                CapturedImage image = entry.Image;
                int kb = Math.Max(1, image.Data.Length / 1024);
                string detail = image.Width > 0 && image.Height > 0
                    ? $"{image.Width}x{image.Height} ({kb} KB)"
                    : $"{kb} KB";
                images.Add(new StagedItemInfo
                {
                    Id = entry.Id,
                    Kind = "image",
                    Label = string.IsNullOrWhiteSpace(entry.Label)
                        ? $"Screenshot {index + 1}"
                        : entry.Label,
                    Detail = detail,
                    TtlRemainingS = TtlRemaining(ttl, now - entry.Timestamp),
                    CreatedAt = wallNow - Math.Max(0.0, now - entry.Timestamp),
                    ItemText = "",
                    Preview = entry.Preview,
                });
            }

            var clips = new List<StagedItemInfo>(_clips.Count);
            foreach (ClipEntry entry in _clips)
            {
                (string? label, string detail) = ResolveClipDisplay(entry);

                clips.Add(new StagedItemInfo
                {
                    Id = entry.Id,
                    Kind = "clipboard",
                    Label = label ?? "Clipboard text",
                    Detail = detail,
                    TtlRemainingS = TtlRemaining(ttl, now - entry.Timestamp),
                    CreatedAt = wallNow - Math.Max(0.0, now - entry.Timestamp),
                    ItemText = ExtractItemText(entry.Text),
                });
            }

            return (images, clips);
        }
    }

    public IReadOnlyList<CapturedImage> DrainImages(CapturedImage? live)
    {
        lock (_gate)
        {
            PurgeAll();
            var staged = new List<CapturedImage>(_images.Count + 1);
            foreach (ImageEntry entry in _images)
            {
                staged.Add(entry.Image);
            }

            _images.Clear();
            if (live is not null
                && !(_cfg.DedupeLiveCapture
                    && staged.Count > 0
                    && SameScene(live, staged[^1])))
            {
                staged.Add(live);
            }

            return staged;
        }
    }

    public IReadOnlyList<string> DrainClips(string? live)
    {
        lock (_gate)
        {
            PurgeAll();
            var staged = new List<string>(_clips.Count + 1);
            foreach (ClipEntry entry in _clips)
            {
                staged.Add(entry.Text);
            }

            _clips.Clear();
            if (!string.IsNullOrWhiteSpace(live))
            {
                bool duplicate = _cfg.DedupeLiveCapture
                    && staged.Count > 0
                    && string.Equals(staged[^1].Trim(), live.Trim(), StringComparison.Ordinal);
                if (!duplicate)
                {
                    staged.Add(live);
                }
            }

            return staged;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _images.Clear();
            _clips.Clear();
        }
    }

    public int ImageCount
    {
        get
        {
            lock (_gate)
            {
                PurgeAll();
                return _images.Count;
            }
        }
    }

    public int ClipCount
    {
        get
        {
            lock (_gate)
            {
                PurgeAll();
                return _clips.Count;
            }
        }
    }

    private string NewId(string prefix)
    {
        _nextId++;
        return $"{prefix}-{_nextId}";
    }

    private void PurgeList<T>(List<T> items, double now, Func<T, double> timestamp)
        where T : class
    {
        int ttl = _cfg.StagingTtlSeconds;
        if (ttl <= 0)
        {
            return;
        }

        items.RemoveAll(item => now - timestamp(item) > ttl);
    }

    private double PurgeAll()
    {
        double now = _clock.MonotonicSeconds;
        PurgeList(_images, now, entry => entry.Timestamp);
        PurgeList(_clips, now, entry => entry.Timestamp);
        return now;
    }

    private static void Cap<T>(List<T> items, int limit)
    {
        limit = Math.Max(1, limit);
        if (items.Count > limit)
        {
            items.RemoveRange(0, items.Count - limit);
        }
    }

    private static (string? Label, string Detail) ResolveClipDisplay(ClipEntry entry)
    {
        List<string> lines = SplitNonEmptyLines(entry.Text);
        string? label = null;
        string detail = "";
        if (lines.Count > 0)
        {
            // For PoE2 item blocks, pick the item name line after Rarity.
            if (lines[0].StartsWith("item class:", StringComparison.OrdinalIgnoreCase) && lines.Count >= 3)
            {
                label = TruncateRunes(lines[2], 60);
                int colon = lines[0].IndexOf(':', StringComparison.Ordinal);
                detail = colon >= 0 ? lines[0][(colon + 1)..].Trim() : lines[0].Trim();
            }
            else
            {
                label = TruncateRunes(lines[0], 60);
                detail = $"{CountRunes(entry.Text)} chars";
            }
        }

        if (!string.IsNullOrWhiteSpace(entry.Label))
        {
            label = TruncateRunes(entry.Label.Trim(), 60);
        }

        if (!string.IsNullOrWhiteSpace(entry.Detail))
        {
            detail = entry.Detail.Trim();
        }

        return (label, detail);
    }

    private static double TtlRemaining(double ttl, double age)
    {
        if (ttl <= 0)
        {
            return 0.0;
        }

        return Math.Max(0.0, Math.Round(ttl - age, 1));
    }

    private static bool SameScene(CapturedImage a, CapturedImage b)
    {
        // A zero hash means "not computed", never "identical".
        if (a.DHash == 0 || b.DHash == 0)
        {
            return false;
        }

        return BitOperations.PopCount(a.DHash ^ b.DHash) <= DHashDuplicateBits;
    }

    private static string ExtractItemText(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) > MaxItemTextBytes)
        {
            return "";
        }

        try
        {
            ItemParser.Parse(text);
            return text;
        }
        catch (FormatException)
        {
            return "";
        }
    }

    private static string NormalizeClipboardText(string? text)
    {
        return string.IsNullOrEmpty(text)
            ? string.Empty
            : ItemParser.NormalizeLineEndings(text).Trim();
    }

    private static List<string> SplitNonEmptyLines(string text)
    {
        var lines = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                lines.Add(trimmed);
            }
        }

        return lines;
    }

    private static int CountRunes(string value)
    {
        int count = 0;
        foreach (Rune _ in value.EnumerateRunes())
        {
            count++;
        }

        return count;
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

    private sealed record ImageEntry(
        string Id,
        CapturedImage Image,
        double Timestamp,
        string? Label = null,
        ImagePreview? Preview = null);

    private sealed record ClipEntry(
        string Id,
        string Text,
        double Timestamp,
        string? Label = null,
        string? Detail = null);
}
