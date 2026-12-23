using System.Collections.ObjectModel;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;

namespace Backseat.App.ViewModels;

public sealed class GearStatDeltaRowViewModel
{
    public string Label { get; init; } = "";

    public string EquippedText { get; init; } = "";

    public string CandidateText { get; init; } = "";

    public string DeltaText { get; init; } = "";

    public GearDiffDirection Direction { get; init; }

    public string DetailText => $"{EquippedText} -> {CandidateText}";
}

/// <summary>
/// Side-by-side comparison of the newest parseable staged PoE2 item against the
/// primary equipped item in the resolved slot. Owns the collapse/expand state
/// and the save-to-gear action using the staged item text (never the clipboard).
/// </summary>
public sealed class GearDiffViewModel : ObservableObject
{
    private const int CompactInlineDeltaLimit = 3;

    private readonly IOrchestrator _orchestrator;
    private readonly ToastService _toasts;
    private readonly IGearDiffCalculator? _calculator;
    private readonly RelayCommand _toggleCompareCommand;
    private readonly RelayCommand _dismissCommand;

    private GearComparisonResult? _comparison;
    private bool _isExpanded;
    private bool _isSaving;
    private string? _candidateId;
    private string? _dismissedItemId;
    private string _candidateItemText = string.Empty;
    private string _candidateName = string.Empty;
    private string _candidateRarity = string.Empty;
    private string _equippedTitle = string.Empty;
    private string _equippedRarity = string.Empty;
    private string _slotLabel = string.Empty;
    private string _headerText = string.Empty;
    private bool _isCompact;

    public GearDiffViewModel(
        IOrchestrator orchestrator,
        ToastService toasts,
        IGearDiffCalculator? calculator = null)
    {
        ArgumentNullException.ThrowIfNull(orchestrator);
        ArgumentNullException.ThrowIfNull(toasts);
        _orchestrator = orchestrator;
        _toasts = toasts;
        _calculator = calculator;
        _toggleCompareCommand = new RelayCommand(ToggleCompare, () => HasComparison);
        _dismissCommand = new RelayCommand(Dismiss, () => HasComparison);
        ToggleCompareCommand = _toggleCompareCommand;
        DismissCommand = _dismissCommand;
        SaveToGearCommand = new AsyncRelayCommand(ExecuteSaveToGearAsync, () => HasComparison && !IsSaving);
    }

    public GearComparisonResult? Comparison => _comparison;

    public bool HasComparison => _comparison is not null;

    public bool IsVisible => HasComparison;

    public bool IsExpanded => _isExpanded;

    public bool ShowExpanded => HasComparison && _isExpanded;

    public string CandidateName => _candidateName;

    public string CandidateRarity => _candidateRarity;

    public string EquippedTitle => _equippedTitle;

    public string EquippedRarity => _equippedRarity;

    public string SlotLabel => _slotLabel;

    public string HeaderText => _headerText;

    public string CompareButtonText => _isExpanded ? "Hide" : "Compare";

    public string ToggleCompareIcon => _isExpanded ? "IconChevronUp" : "IconChevronDown";

    public bool IsCompact
    {
        get => _isCompact;
        set
        {
            if (!SetProperty(ref _isCompact, value))
            {
                return;
            }

            RebuildInlineDeltas();
            NotifyCompactLayout();
        }
    }

    public ObservableCollection<GearStatDeltaRowViewModel> Deltas { get; } = [];

    public ObservableCollection<GearStatDeltaRowViewModel> InlineDeltas { get; } = [];

    public ObservableCollection<string> AddedMods { get; } = [];

    public ObservableCollection<string> RemovedMods { get; } = [];

    public bool HasAddedMods => AddedMods.Count > 0;

    public bool HasRemovedMods => RemovedMods.Count > 0;

    public bool ShowAddedMods => !_isCompact && HasAddedMods;

    public bool ShowRemovedMods => !_isCompact && HasRemovedMods;

    public bool HasDeltas => Deltas.Count > 0;

    public int HiddenDeltaCount => Math.Max(0, Deltas.Count - CompactInlineDeltaLimit);

    public bool ShowCompactOverflow => _isCompact && HiddenDeltaCount > 0;

    public string CompactOverflowText => $"+{HiddenDeltaCount} more in Character";

    public bool IsSaving => _isSaving;

    public ICommand ToggleCompareCommand { get; }

    public ICommand DismissCommand { get; }

    public AsyncRelayCommand SaveToGearCommand { get; }

    internal Task CurrentSaveTask { get; private set; } = Task.CompletedTask;

    public void Update(StagingState? staging, IReadOnlyList<GearSlotInfo>? gearSlots)
    {
        StagedItemInfo? candidate = FindCandidate(staging);
        if (candidate is null)
        {
            ResetAll();
            return;
        }

        GearComparisonResult? result = null;
        if (_calculator is not null
            && PoE2ItemParser.TryParse(candidate.ItemText, out ParsedPoe2Item? parsed)
            && parsed is not null)
        {
            result = _calculator.Compare(parsed, gearSlots ?? []);
        }

        if (result is null)
        {
            ResetAll();
            return;
        }

        bool candidateChanged = !string.Equals(_candidateId, candidate.Id, StringComparison.Ordinal);
        _candidateId = candidate.Id;
        _candidateItemText = candidate.ItemText;
        if (candidateChanged)
        {
            _isExpanded = false;
            _dismissedItemId = null;
        }

        if (string.Equals(candidate.Id, _dismissedItemId, StringComparison.Ordinal))
        {
            ResetVisibleState();
            return;
        }

        if (!candidateChanged && Equals(_comparison, result))
        {
            return;
        }

        ApplyComparison(result);
    }

    public bool HandleEscape()
    {
        if (!_isExpanded)
        {
            return false;
        }

        _isExpanded = false;
        OnPropertyChanged(nameof(IsExpanded));
        OnPropertyChanged(nameof(ShowExpanded));
        OnPropertyChanged(nameof(CompareButtonText));
        OnPropertyChanged(nameof(ToggleCompareIcon));
        return true;
    }

    private static StagedItemInfo? FindCandidate(StagingState? staging)
    {
        IReadOnlyList<StagedItemInfo>? clips = staging?.Clips;
        if (clips is null)
        {
            return null;
        }

        for (int index = clips.Count - 1; index >= 0; index--)
        {
            StagedItemInfo clip = clips[index];
            if (string.Equals(clip.Kind, "clipboard", StringComparison.Ordinal)
                && !string.IsNullOrEmpty(clip.ItemText))
            {
                return clip;
            }
        }

        return null;
    }

    private void ToggleCompare()
    {
        if (!HasComparison)
        {
            return;
        }

        _isExpanded = !_isExpanded;
        OnPropertyChanged(nameof(IsExpanded));
        OnPropertyChanged(nameof(ShowExpanded));
        OnPropertyChanged(nameof(CompareButtonText));
        OnPropertyChanged(nameof(ToggleCompareIcon));
    }

    private void Dismiss()
    {
        if (!HasComparison)
        {
            return;
        }

        _dismissedItemId = _candidateId;
        _isExpanded = false;
        ResetVisibleState();
    }

    private void ResetAll()
    {
        _candidateId = null;
        _candidateItemText = string.Empty;
        _dismissedItemId = null;
        _isExpanded = false;
        ResetVisibleState();
    }

    private void ResetVisibleState()
    {
        bool changed = _comparison is not null
            || _isExpanded
            || Deltas.Count > 0
            || InlineDeltas.Count > 0
            || AddedMods.Count > 0
            || RemovedMods.Count > 0
            || _candidateName.Length > 0
            || _candidateRarity.Length > 0
            || _equippedTitle.Length > 0
            || _equippedRarity.Length > 0
            || _slotLabel.Length > 0
            || _headerText.Length > 0;
        if (!changed)
        {
            return;
        }

        _comparison = null;
        _isExpanded = false;
        _candidateName = string.Empty;
        _candidateRarity = string.Empty;
        _equippedTitle = string.Empty;
        _equippedRarity = string.Empty;
        _slotLabel = string.Empty;
        _headerText = string.Empty;
        Deltas.Clear();
        InlineDeltas.Clear();
        AddedMods.Clear();
        RemovedMods.Clear();
        NotifyComparisonState();
    }

    private void ApplyComparison(GearComparisonResult result)
    {
        _comparison = result;
        _candidateName = result.CandidateName;
        _candidateRarity = result.CandidateRarity;
        _equippedTitle = string.IsNullOrWhiteSpace(result.EquippedName) ? "Empty slot" : result.EquippedName;
        _equippedRarity = result.EquippedRarity ?? string.Empty;
        _slotLabel = result.Slot;
        _headerText = $"{_candidateName} vs {_equippedTitle}";

        Deltas.Clear();
        foreach (GearStatDelta delta in result.StatDeltas)
        {
            Deltas.Add(new GearStatDeltaRowViewModel
            {
                Label = delta.Label,
                EquippedText = delta.EquippedText,
                CandidateText = delta.CandidateText,
                DeltaText = delta.DeltaText,
                Direction = delta.Direction,
            });
        }

        AddedMods.Clear();
        foreach (string mod in result.AddedMods)
        {
            AddedMods.Add(mod);
        }

        RemovedMods.Clear();
        foreach (string mod in result.RemovedMods)
        {
            RemovedMods.Add(mod);
        }

        RebuildInlineDeltas();
        NotifyComparisonState();
    }

    private void RebuildInlineDeltas()
    {
        InlineDeltas.Clear();
        int limit = _isCompact ? CompactInlineDeltaLimit : Deltas.Count;
        for (int index = 0; index < Deltas.Count && index < limit; index++)
        {
            InlineDeltas.Add(Deltas[index]);
        }
    }

    private void NotifyCompactLayout()
    {
        OnPropertyChanged(nameof(InlineDeltas));
        OnPropertyChanged(nameof(HiddenDeltaCount));
        OnPropertyChanged(nameof(ShowCompactOverflow));
        OnPropertyChanged(nameof(CompactOverflowText));
        OnPropertyChanged(nameof(ShowAddedMods));
        OnPropertyChanged(nameof(ShowRemovedMods));
    }

    private void NotifyComparisonState()
    {
        OnPropertyChanged(nameof(Comparison));
        OnPropertyChanged(nameof(HasComparison));
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(IsExpanded));
        OnPropertyChanged(nameof(ShowExpanded));
        OnPropertyChanged(nameof(CandidateName));
        OnPropertyChanged(nameof(CandidateRarity));
        OnPropertyChanged(nameof(EquippedTitle));
        OnPropertyChanged(nameof(EquippedRarity));
        OnPropertyChanged(nameof(SlotLabel));
        OnPropertyChanged(nameof(HeaderText));
        OnPropertyChanged(nameof(CompareButtonText));
        OnPropertyChanged(nameof(ToggleCompareIcon));
        OnPropertyChanged(nameof(Deltas));
        OnPropertyChanged(nameof(InlineDeltas));
        OnPropertyChanged(nameof(HasDeltas));
        OnPropertyChanged(nameof(HiddenDeltaCount));
        OnPropertyChanged(nameof(ShowCompactOverflow));
        OnPropertyChanged(nameof(CompactOverflowText));
        OnPropertyChanged(nameof(AddedMods));
        OnPropertyChanged(nameof(HasAddedMods));
        OnPropertyChanged(nameof(ShowAddedMods));
        OnPropertyChanged(nameof(RemovedMods));
        OnPropertyChanged(nameof(HasRemovedMods));
        OnPropertyChanged(nameof(ShowRemovedMods));
        _toggleCompareCommand.NotifyCanExecuteChanged();
        _dismissCommand.NotifyCanExecuteChanged();
        SaveToGearCommand.NotifyCanExecuteChanged();
    }

    private Task ExecuteSaveToGearAsync()
    {
        Task task = SaveToGearAsync();
        CurrentSaveTask = task;
        return task;
    }

    private async Task SaveToGearAsync()
    {
        if (!HasComparison || _isSaving)
        {
            return;
        }

        string itemText = _candidateItemText;
        string? savedId = _candidateId;
        _isSaving = true;
        OnPropertyChanged(nameof(IsSaving));
        SaveToGearCommand.NotifyCanExecuteChanged();
        try
        {
            GearSaveResult? result;
            try
            {
                result = await _orchestrator.SaveGearFromTextAsync(itemText).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _toasts.ShowError($"Could not save this item: {RelativeTimeFormatter.ErrorText(ex)}");
                return;
            }

            if (result is not null && result.Saved)
            {
                string message = string.IsNullOrWhiteSpace(result.Slot)
                    ? "Saved item to Gear Locker"
                    : $"Saved item to {result.Slot}";
                _toasts.ShowSuccess(message);
                if (string.Equals(_candidateId, savedId, StringComparison.Ordinal))
                {
                    Dismiss();
                }
            }
            else
            {
                string error = result?.Error ?? string.Empty;
                string message = string.IsNullOrWhiteSpace(error)
                    ? "Could not save this item"
                    : $"Could not save this item: {error}";
                _toasts.ShowError(message);
            }
        }
        finally
        {
            _isSaving = false;
            OnPropertyChanged(nameof(IsSaving));
            SaveToGearCommand.NotifyCanExecuteChanged();
        }
    }
}
