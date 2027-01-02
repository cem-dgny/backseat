using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Media;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;

namespace Backseat.App.ViewModels;

/// <summary>
/// Presents staged images and clipboard items with locally-driven TTL countdowns.
/// TTL baselines are refreshed whenever a staging snapshot arrives; a 1 second UI
/// timer calls <see cref="Tick"/> to update labels and prune expired rows.
/// </summary>
public sealed class StagingViewModel : ObservableObject
{
    private readonly Func<double> _monotonicSeconds;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Dictionary<string, double> _expiresAt = new(StringComparer.Ordinal);
    private bool _hasItems;
    private double _ttlSeconds = 90.0;
    private int _maxStagedClips;
    private string _evictionNotice = string.Empty;

    public StagingViewModel(
        Func<double>? monotonicSeconds = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _monotonicSeconds = monotonicSeconds ?? DefaultMonotonicSeconds;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public ObservableCollection<StagedItemViewModel> Items { get; } = [];

    public bool HasItems
    {
        get => _hasItems;
        private set
        {
            if (SetProperty(ref _hasItems, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public bool IsEmpty => !HasItems;

    public double TtlSeconds
    {
        get => _ttlSeconds;
        private set => SetProperty(ref _ttlSeconds, value);
    }

    public string EmptyHintText => "Stage screenshots or clipboard items for your next question";

    public string EvictionNotice
    {
        get => _evictionNotice;
        private set
        {
            if (SetProperty(ref _evictionNotice, value))
            {
                OnPropertyChanged(nameof(HasEvictionNotice));
            }
        }
    }

    public bool HasEvictionNotice => _evictionNotice.Length > 0;

    public void ApplyStaging(StagingState? staging)
    {
        if (staging is null)
        {
            ClearLocal();
            return;
        }

        TtlSeconds = staging.TtlSeconds;
        _maxStagedClips = Math.Max(1, staging.MaxStagedClips);
        double now = _monotonicSeconds();
        DateTimeOffset wallNow = _utcNow();

        var ordered = new List<StagedItemInfo>(
            (staging.Images?.Count ?? 0) + (staging.Clips?.Count ?? 0));
        if (staging.Images is not null)
        {
            ordered.AddRange(staging.Images);
        }

        if (staging.Clips is not null)
        {
            ordered.AddRange(staging.Clips);
        }

        var previousById = new Dictionary<string, StagedItemViewModel>(StringComparer.Ordinal);
        foreach (StagedItemViewModel existing in Items)
        {
            if (existing.Id.Length > 0)
            {
                previousById[existing.Id] = existing;
            }
        }

        var nextItems = new List<StagedItemViewModel>(ordered.Count);
        var nextDeadlines = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (StagedItemInfo info in ordered)
        {
            string id = info.Id ?? string.Empty;
            double remaining;
            if (info.ExpiresAtUtc is DateTimeOffset expiresAt)
            {
                double wallRemaining = (expiresAt - wallNow).TotalSeconds;
                if (wallRemaining <= 0)
                {
                    continue;
                }

                remaining = wallRemaining;
                if (id.Length > 0 && _expiresAt.TryGetValue(id, out double existingDeadline))
                {
                    remaining = Math.Min(remaining, Math.Max(0, existingDeadline - now));
                }
            }
            else
            {
                remaining = Math.Max(0, info.TtlRemainingS);
                if (id.Length > 0 && _expiresAt.TryGetValue(id, out double existingDeadline))
                {
                    remaining = Math.Min(remaining, Math.Max(0, existingDeadline - now));
                }
            }

            remaining = Math.Max(0, remaining);
            if (remaining <= 0)
            {
                continue;
            }

            if (id.Length > 0)
            {
                nextDeadlines[id] = now + remaining;
            }

            if (id.Length > 0
                && previousById.TryGetValue(id, out StagedItemViewModel? existingItem)
                && existingItem.Matches(info))
            {
                existingItem.UpdateRemaining(remaining);
                nextItems.Add(existingItem);
            }
            else
            {
                nextItems.Add(new StagedItemViewModel(info, remaining));
            }
        }

        _expiresAt.Clear();
        foreach ((string id, double deadline) in nextDeadlines)
        {
            _expiresAt[id] = deadline;
        }

        var desired = new HashSet<StagedItemViewModel>(nextItems);
        for (int index = Items.Count - 1; index >= 0; index--)
        {
            if (!desired.Contains(Items[index]))
            {
                Items.RemoveAt(index);
            }
        }

        for (int index = 0; index < nextItems.Count; index++)
        {
            if (index >= Items.Count)
            {
                Items.Add(nextItems[index]);
                continue;
            }

            if (ReferenceEquals(Items[index], nextItems[index]))
            {
                continue;
            }

            int existingIndex = Items.IndexOf(nextItems[index]);
            if (existingIndex >= 0)
            {
                Items.Move(existingIndex, index);
            }
            else
            {
                Items[index] = nextItems[index];
            }
        }

        HasItems = Items.Count > 0;
        string incomingNotice = (staging.EvictionNotice ?? string.Empty).Trim();
        EvictionNotice = incomingNotice.Length > 0 && ClipCount() >= _maxStagedClips
            ? incomingNotice
            : string.Empty;
    }

    public void Tick()
    {
        if (Items.Count == 0)
        {
            if (HasItems)
            {
                HasItems = false;
            }

            EvictionNotice = string.Empty;
            return;
        }

        double now = _monotonicSeconds();
        for (int index = Items.Count - 1; index >= 0; index--)
        {
            StagedItemViewModel item = Items[index];
            double remaining;
            if (item.Id.Length > 0 && _expiresAt.TryGetValue(item.Id, out double expiresAt))
            {
                remaining = Math.Max(0, expiresAt - now);
            }
            else
            {
                remaining = Math.Max(0, item.RemainingSeconds);
            }

            item.UpdateRemaining(remaining);
            if (remaining <= 0)
            {
                Items.RemoveAt(index);
                if (item.Id.Length > 0)
                {
                    _expiresAt.Remove(item.Id);
                }
            }
        }

        HasItems = Items.Count > 0;
        ClearEvictionNoticeWhenBelowCap();
    }

    public void ClearLocal()
    {
        _expiresAt.Clear();
        Items.Clear();
        HasItems = false;
        EvictionNotice = string.Empty;
    }

    public bool RemoveLocal(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        _expiresAt.Remove(id);
        StagedItemViewModel? match = Items.FirstOrDefault(item =>
            string.Equals(item.Id, id, StringComparison.Ordinal));
        if (match is null)
        {
            return false;
        }

        Items.Remove(match);
        HasItems = Items.Count > 0;
        ClearEvictionNoticeWhenBelowCap();
        return true;
    }

    public StagedItemViewModel? Find(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        return Items.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
    }

    private static double DefaultMonotonicSeconds()
    {
        return (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
    }

    private int ClipCount()
    {
        return Items.Count(item =>
            string.Equals(item.Kind, "clipboard", StringComparison.OrdinalIgnoreCase));
    }

    private void ClearEvictionNoticeWhenBelowCap()
    {
        if (_maxStagedClips > 0 && ClipCount() < _maxStagedClips)
        {
            EvictionNotice = string.Empty;
        }
    }
}

public sealed class StagedItemViewModel : ObservableObject
{
    private double _remainingSeconds;

    public StagedItemViewModel(StagedItemInfo info, double remainingSeconds)
    {
        ArgumentNullException.ThrowIfNull(info);
        Id = info.Id ?? string.Empty;
        Kind = string.IsNullOrWhiteSpace(info.Kind) ? "image" : info.Kind;
        Label = info.Label ?? string.Empty;
        Detail = info.Detail ?? string.Empty;
        Preview = info.Preview;
        _remainingSeconds = Math.Max(0, remainingSeconds);
    }

    public string Id { get; }

    public string Kind { get; }

    public string Label { get; }

    public string Detail { get; }

    public ImagePreview? Preview { get; }

    public bool HasImagePreview => Preview is not null;

    public ImageSource? Thumbnail => ImagePreviewLoader.ToThumbnail(Preview);

    public string OpenImageAutomationName => $"Open staged image {Label}";

    public string Icon => string.Equals(Kind, "image", StringComparison.OrdinalIgnoreCase)
        ? "IconScreen"
        : "IconClipboard";

    public string DetailDisplay => !string.IsNullOrWhiteSpace(Detail)
        ? Detail
        : string.Equals(Kind, "image", StringComparison.OrdinalIgnoreCase)
            ? "Screenshot"
            : "Clipboard item";

    public double RemainingSeconds => _remainingSeconds;

    public string TtlText => RelativeTimeFormatter.FormatClock(_remainingSeconds);

    public bool IsLow => _remainingSeconds <= 15;

    public string RemoveAutomationName => $"Remove {Label}";

    internal bool Matches(StagedItemInfo info)
    {
        string kind = string.IsNullOrWhiteSpace(info.Kind) ? "image" : info.Kind;
        return string.Equals(Kind, kind, StringComparison.Ordinal)
            && string.Equals(Label, info.Label ?? string.Empty, StringComparison.Ordinal)
            && string.Equals(Detail, info.Detail ?? string.Empty, StringComparison.Ordinal)
            && PreviewsMatch(Preview, info.Preview);
    }

    private static bool PreviewsMatch(ImagePreview? left, ImagePreview? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return ReferenceEquals(left.Data, right.Data)
            && left.Width == right.Width
            && left.Height == right.Height
            && string.Equals(left.Mime, right.Mime, StringComparison.Ordinal);
    }

    internal void UpdateRemaining(double remainingSeconds)
    {
        double clamped = Math.Max(0, remainingSeconds);
        if (Math.Abs(clamped - _remainingSeconds) < 0.0001)
        {
            return;
        }

        _remainingSeconds = clamped;
        OnPropertyChanged(nameof(RemainingSeconds));
        OnPropertyChanged(nameof(TtlText));
        OnPropertyChanged(nameof(IsLow));
    }
}
