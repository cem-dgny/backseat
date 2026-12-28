using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Packs;

namespace Backseat.App.ViewModels;

/// <summary>
/// One resolved row inside a declarative <c>keyValueGrid</c> Companion card.
/// </summary>
public sealed class PackCompanionRowViewModel : ObservableObject
{
    private string _value = string.Empty;
    private string _tone = "default";

    public PackCompanionRowViewModel(string label, string value, string tone)
    {
        Label = label ?? string.Empty;
        _value = value ?? string.Empty;
        _tone = PackCompanionViewModel.NormalizeTone(tone);
    }

    public string Label { get; }

    public string Value
    {
        get => _value;
        set => SetProperty(ref _value, value ?? string.Empty);
    }

    public string Tone
    {
        get => _tone;
        set
        {
            string normalized = PackCompanionViewModel.NormalizeTone(value);
            if (SetProperty(ref _tone, normalized))
            {
                OnPropertyChanged(nameof(ToneBrushKey));
            }
        }
    }

    public string ToneBrushKey => PackCompanionViewModel.MapToneToBrushKey(_tone);
}

/// <summary>
/// One native Companion card declared by a Game Pack manifest.
/// </summary>
public sealed class PackCompanionCardViewModel : ObservableObject
{
    private bool _showEmptyState;

    public PackCompanionCardViewModel(
        string id,
        string title,
        string iconKey,
        string layout,
        string emptyText)
    {
        Id = id ?? string.Empty;
        Title = title ?? string.Empty;
        IconKey = PackCompanionViewModel.ResolveIconKey(iconKey);
        Layout = layout ?? string.Empty;
        EmptyText = emptyText ?? string.Empty;
    }

    public string Id { get; }

    public string Title { get; }

    public string IconKey { get; }

    public string Layout { get; }

    public string EmptyText { get; }

    public bool IsKeyValueGrid => string.Equals(Layout, "keyValueGrid", StringComparison.OrdinalIgnoreCase);

    public bool IsBulletList => string.Equals(Layout, "bulletList", StringComparison.OrdinalIgnoreCase);

    public ObservableCollection<PackCompanionRowViewModel> Rows { get; } = [];

    public ObservableCollection<string> Items { get; } = [];

    public bool ShowEmptyState
    {
        get => _showEmptyState;
        set => SetProperty(ref _showEmptyState, value);
    }

    public bool HasItems => Items.Count > 0;
}

/// <summary>
/// ViewModel translating declarative <see cref="CompanionCardSpec"/> entries
/// from an installed Game Pack into native WPF observable rows and bullets.
/// </summary>
public sealed class PackCompanionViewModel : ObservableObject
{
    private static readonly Regex TemplateTokenRegex = new(
        @"\{([A-Za-z0-9_.]+)(?:\|([^{}]*))?\}",
        RegexOptions.CultureInvariant);

    private InstalledGamePack? _pack;
    private PackLiveState? _liveState;
    private StagingState? _staging;
    private string _profileDisplayName = string.Empty;
    private string _overviewTitle = string.Empty;
    private string _overviewIconKey = GamePackLimits.DefaultIconKey;
    private string _overviewSubtitle = string.Empty;

    public ObservableCollection<PackCompanionCardViewModel> Cards { get; } = [];

    public bool HasPack => _pack is not null;

    public bool HasCards => Cards.Count > 0;

    public bool ShowOverviewRow => _pack is not null && _pack.Manifest.CompanionCards.Count > 0;

    public string PackId => _pack?.PackId ?? string.Empty;

    public string PackName => _pack?.Manifest.Name ?? string.Empty;

    public string PackVersion => _pack?.Manifest.Version ?? string.Empty;

    public string ProfileDisplayName => _profileDisplayName;

    public bool HasLogWatcher => _pack?.Manifest.LogWatcher is not null;

    public bool IsLogConnected => _liveState?.IsLogConnected == true;

    public string OverviewTitle
    {
        get => _overviewTitle;
        private set => SetProperty(ref _overviewTitle, value ?? string.Empty);
    }

    public string OverviewIconKey
    {
        get => _overviewIconKey;
        private set => SetProperty(ref _overviewIconKey, value ?? GamePackLimits.DefaultIconKey);
    }

    public string OverviewSubtitle
    {
        get => _overviewSubtitle;
        private set => SetProperty(ref _overviewSubtitle, value ?? string.Empty);
    }

    public void Update(
        InstalledGamePack? pack,
        PackLiveState? liveState,
        StagingState? staging,
        string? profileDisplayName)
    {
        bool packChanged = !string.Equals(_pack?.PackId, pack?.PackId, StringComparison.Ordinal)
            || !string.Equals(_pack?.Manifest?.Version, pack?.Manifest?.Version, StringComparison.Ordinal)
            || !string.Equals(_pack?.Metadata?.Sha256, pack?.Metadata?.Sha256, StringComparison.Ordinal)
            || _pack?.Metadata?.InstalledAtUtc != pack?.Metadata?.InstalledAtUtc;

        _pack = pack;
        if (pack is not null
            && liveState is not null
            && (string.IsNullOrWhiteSpace(liveState.PackId)
                || string.Equals(liveState.PackId, pack.PackId, StringComparison.Ordinal)))
        {
            _liveState = liveState;
        }
        else
        {
            _liveState = null;
        }

        _staging = staging;
        _profileDisplayName = !string.IsNullOrWhiteSpace(profileDisplayName)
            ? profileDisplayName.Trim()
            : pack?.Manifest?.Name ?? string.Empty;

        if (packChanged)
        {
            RebuildCards();
        }
        else
        {
            RefreshValues();
        }

        NotifyPackState();
    }

    public void UpdateLiveState(PackLiveState? liveState)
    {
        if (_pack is null)
        {
            _liveState = liveState;
            return;
        }

        if (liveState is not null
            && !string.IsNullOrWhiteSpace(liveState.PackId)
            && !string.Equals(liveState.PackId, _pack.PackId, StringComparison.Ordinal))
        {
            return;
        }

        _liveState = liveState;
        RefreshValues();
        OnPropertyChanged(nameof(IsLogConnected));
    }

    public void UpdateStaging(StagingState? staging)
    {
        _staging = staging;
        if (_pack is not null)
        {
            RefreshValues();
        }
    }

    public void Clear()
    {
        _pack = null;
        _liveState = null;
        _staging = null;
        _profileDisplayName = string.Empty;
        Cards.Clear();
        OverviewTitle = string.Empty;
        OverviewIconKey = GamePackLimits.DefaultIconKey;
        OverviewSubtitle = string.Empty;
        NotifyPackState();
    }

    public static string NormalizeTone(string? tone)
    {
        string normalized = (tone ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "muted" => "muted",
            "accent" => "accent",
            "ready" => "ready",
            "warning" => "warning",
            "error" => "error",
            _ => "default",
        };
    }

    public static string MapToneToBrushKey(string? tone) => NormalizeTone(tone) switch
    {
        "muted" => "TextMutedBrush",
        "accent" => "AccentInkBrush",
        "ready" => "StateReadyBrush",
        "warning" => "StateThinkingBrush",
        "error" => "StateErrorBrush",
        _ => "TextPrimaryBrush",
    };

    public static string ResolveIconKey(string? iconKey) =>
        GamePackLimits.IsAllowedIconKey(iconKey) ? iconKey! : GamePackLimits.DefaultIconKey;

    public static string ResolveBinding(
        string? bindKey,
        InstalledGamePack pack,
        PackLiveState? liveState,
        StagingState? staging,
        string? profileDisplayName,
        string fallback = "")
    {
        ArgumentNullException.ThrowIfNull(pack);
        string key = (bindKey ?? string.Empty).Trim();
        if (key.Length == 0)
        {
            return fallback;
        }

        if (string.Equals(key, "state.connected", StringComparison.Ordinal))
        {
            return liveState?.IsLogConnected == true ? "Connected" : "Waiting for log";
        }

        if (string.Equals(key, "clipboard.lastLabel", StringComparison.Ordinal))
        {
            string label = ResolveClipboardLabel(liveState, staging);
            return string.IsNullOrWhiteSpace(label) ? fallback : label;
        }

        if (string.Equals(key, "clipboard.lastDetail", StringComparison.Ordinal))
        {
            string detail = ResolveClipboardDetail(liveState, staging);
            return string.IsNullOrWhiteSpace(detail) ? fallback : detail;
        }

        if (string.Equals(key, "clipboard.stagedCount", StringComparison.Ordinal))
        {
            int count = staging?.Clips?.Count ?? 0;
            if (count == 0 && liveState is not null)
            {
                count = Math.Max(0, liveState.ClipboardStagedCount);
            }

            return count.ToString(CultureInfo.InvariantCulture);
        }

        if (string.Equals(key, "pack.name", StringComparison.Ordinal))
        {
            return string.IsNullOrWhiteSpace(pack.Manifest.Name) ? fallback : pack.Manifest.Name;
        }

        if (string.Equals(key, "pack.version", StringComparison.Ordinal))
        {
            return string.IsNullOrWhiteSpace(pack.Manifest.Version) ? fallback : pack.Manifest.Version;
        }

        if (string.Equals(key, "profile.displayName", StringComparison.Ordinal))
        {
            string name = !string.IsNullOrWhiteSpace(profileDisplayName)
                ? profileDisplayName.Trim()
                : pack.Manifest.Name;
            return string.IsNullOrWhiteSpace(name) ? fallback : name;
        }

        if (key.StartsWith("state.", StringComparison.Ordinal))
        {
            string stateKey = key["state.".Length..];
            string value = liveState?.GetValue(stateKey, string.Empty) ?? string.Empty;
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }

        return fallback;
    }

    public static string ResolveTemplate(
        string? template,
        InstalledGamePack pack,
        PackLiveState? liveState,
        StagingState? staging,
        string? profileDisplayName)
    {
        ArgumentNullException.ThrowIfNull(pack);
        if (string.IsNullOrWhiteSpace(template))
        {
            return string.Empty;
        }

        return TemplateTokenRegex.Replace(template, match =>
        {
            string bindKey = match.Groups[1].Value;
            string fallback = match.Groups[2].Success ? match.Groups[2].Value : string.Empty;
            return ResolveBinding(bindKey, pack, liveState, staging, profileDisplayName, fallback);
        }).Trim();
    }

    private void RebuildCards()
    {
        Cards.Clear();
        if (_pack is null)
        {
            OverviewTitle = string.Empty;
            OverviewIconKey = GamePackLimits.DefaultIconKey;
            OverviewSubtitle = string.Empty;
            return;
        }

        foreach (CompanionCardSpec spec in _pack.Manifest.CompanionCards)
        {
            if (string.Equals(spec.Layout, "statusRow", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string layout = string.IsNullOrWhiteSpace(spec.Layout) ? "keyValueGrid" : spec.Layout;
            var card = new PackCompanionCardViewModel(
                spec.Id,
                spec.Title,
                spec.Icon,
                layout,
                spec.EmptyText);
            PopulateCard(card, spec, _pack);
            Cards.Add(card);
        }

        RefreshOverview();
    }

    private void RefreshValues()
    {
        if (_pack is null)
        {
            return;
        }

        var specById = _pack.Manifest.CompanionCards
            .Where(static spec => !string.IsNullOrWhiteSpace(spec.Id))
            .ToDictionary(static spec => spec.Id, StringComparer.Ordinal);

        foreach (PackCompanionCardViewModel card in Cards)
        {
            if (specById.TryGetValue(card.Id, out CompanionCardSpec? spec))
            {
                PopulateCard(card, spec, _pack);
            }
        }

        RefreshOverview();
    }

    private void PopulateCard(
        PackCompanionCardViewModel card,
        CompanionCardSpec spec,
        InstalledGamePack pack)
    {
        if (card.IsKeyValueGrid)
        {
            bool anyDynamicValue = false;
            bool hasStateBinding = false;
            int rowIndex = 0;

            foreach (CompanionCardRowSpec rowSpec in spec.Rows)
            {
                string resolvedRaw = ResolveBinding(
                    rowSpec.Bind,
                    pack,
                    _liveState,
                    _staging,
                    _profileDisplayName,
                    fallback: string.Empty);

                if (rowSpec.Bind.StartsWith("state.", StringComparison.Ordinal)
                    && !string.Equals(rowSpec.Bind, "state.connected", StringComparison.Ordinal))
                {
                    hasStateBinding = true;
                    if (!string.IsNullOrWhiteSpace(resolvedRaw))
                    {
                        anyDynamicValue = true;
                    }
                }

                string display = string.IsNullOrWhiteSpace(resolvedRaw)
                    ? rowSpec.Fallback ?? string.Empty
                    : resolvedRaw;
                if (rowIndex < card.Rows.Count)
                {
                    card.Rows[rowIndex].Value = display;
                    card.Rows[rowIndex].Tone = rowSpec.Tone;
                }
                else
                {
                    card.Rows.Add(new PackCompanionRowViewModel(rowSpec.Label, display, rowSpec.Tone));
                }

                rowIndex++;
            }

            while (card.Rows.Count > rowIndex)
            {
                card.Rows.RemoveAt(card.Rows.Count - 1);
            }

            card.ShowEmptyState = hasStateBinding
                && !anyDynamicValue
                && _liveState?.IsLogConnected != true
                && !string.IsNullOrWhiteSpace(spec.EmptyText);
            return;
        }

        if (card.IsBulletList)
        {
            var resolvedItems = new List<string>();
            foreach (string rawItem in spec.Items)
            {
                if (string.IsNullOrWhiteSpace(rawItem))
                {
                    continue;
                }

                string resolved = ResolveTemplate(rawItem, pack, _liveState, _staging, _profileDisplayName);
                if (string.IsNullOrWhiteSpace(resolved))
                {
                    continue;
                }

                if (TryExpandRecentList(rawItem, resolved, pack, out IReadOnlyList<string> expanded))
                {
                    resolvedItems.AddRange(expanded);
                }
                else
                {
                    resolvedItems.Add(resolved);
                }
            }

            card.Items.Clear();
            foreach (string item in resolvedItems)
            {
                card.Items.Add(item);
            }

            card.ShowEmptyState = card.Items.Count == 0 && !string.IsNullOrWhiteSpace(spec.EmptyText);
        }
    }

    private bool TryExpandRecentList(
        string rawTemplate,
        string resolved,
        InstalledGamePack pack,
        out IReadOnlyList<string> expanded)
    {
        expanded = [];
        Match singleToken = TemplateTokenRegex.Match(rawTemplate.Trim());
        if (!singleToken.Success || singleToken.Length != rawTemplate.Trim().Length)
        {
            return false;
        }

        string bindKey = singleToken.Groups[1].Value;
        if (!bindKey.StartsWith("state.", StringComparison.Ordinal))
        {
            return false;
        }

        string stateKey = bindKey["state.".Length..];
        if (pack.Manifest.LogWatcher?.StateSchema.TryGetValue(stateKey, out LogStateFieldSpec? field) != true
            || field is null
            || !string.Equals(field.Type, "recentList", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] parts = resolved.Split(" | ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length <= 1)
        {
            return false;
        }

        expanded = parts;
        return true;
    }

    private void RefreshOverview()
    {
        if (_pack is null)
        {
            OverviewTitle = string.Empty;
            OverviewIconKey = GamePackLimits.DefaultIconKey;
            OverviewSubtitle = string.Empty;
            return;
        }

        CompanionCardSpec? overviewSpec = _pack.Manifest.CompanionCards
            .FirstOrDefault(static card => card.ShowInOverview)
            ?? _pack.Manifest.CompanionCards.FirstOrDefault();

        OverviewTitle = !string.IsNullOrWhiteSpace(overviewSpec?.Title)
            ? overviewSpec!.Title
            : _pack.Manifest.Name;
        OverviewIconKey = ResolveIconKey(
            !string.IsNullOrWhiteSpace(overviewSpec?.Icon)
                ? overviewSpec!.Icon
                : _pack.Manifest.Icon);

        string subtitle = ResolveTemplate(
            overviewSpec?.OverviewSubtitleTemplate,
            _pack,
            _liveState,
            _staging,
            _profileDisplayName);
        if (string.IsNullOrWhiteSpace(subtitle))
        {
            subtitle = _pack.Manifest.LogWatcher is not null
                ? (IsLogConnected ? "Connected" : "Waiting for log")
                : $"Pack v{_pack.Manifest.Version}";
        }

        OverviewSubtitle = subtitle;
    }

    private static string ResolveClipboardLabel(PackLiveState? liveState, StagingState? staging)
    {
        if (!string.IsNullOrWhiteSpace(liveState?.LastClipboardLabel))
        {
            return liveState!.LastClipboardLabel.Trim();
        }

        StagedItemInfo? lastClip = staging?.Clips is { Count: > 0 } clips ? clips[^1] : null;
        return lastClip?.Label?.Trim() ?? string.Empty;
    }

    private static string ResolveClipboardDetail(PackLiveState? liveState, StagingState? staging)
    {
        if (!string.IsNullOrWhiteSpace(liveState?.LastClipboardDetail))
        {
            return liveState!.LastClipboardDetail.Trim();
        }

        StagedItemInfo? lastClip = staging?.Clips is { Count: > 0 } clips ? clips[^1] : null;
        return lastClip?.Detail?.Trim() ?? string.Empty;
    }

    private void NotifyPackState()
    {
        OnPropertyChanged(nameof(HasPack));
        OnPropertyChanged(nameof(HasCards));
        OnPropertyChanged(nameof(ShowOverviewRow));
        OnPropertyChanged(nameof(PackId));
        OnPropertyChanged(nameof(PackName));
        OnPropertyChanged(nameof(PackVersion));
        OnPropertyChanged(nameof(ProfileDisplayName));
        OnPropertyChanged(nameof(HasLogWatcher));
        OnPropertyChanged(nameof(IsLogConnected));
    }
}
