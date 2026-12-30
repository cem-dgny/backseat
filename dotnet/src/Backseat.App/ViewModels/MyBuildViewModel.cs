using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Poe2;

namespace Backseat.App.ViewModels;

/// <summary>
/// One intentional deviation recorded in My Build, with a calm origin label so
/// player-stated intent is never presented as an inference.
/// </summary>
public sealed class BuildDeviationViewModel
{
    public BuildDeviationViewModel(BuildDeviationView source, Action<BuildDeviationViewModel> remove)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(remove);
        Source = source;
        Target = source.Target;
        TargetKind = source.TargetKind;
        Reason = source.Reason;
        IntentOrigin = source.IntentOrigin;
        Confidence = source.Confidence;
        Label = string.IsNullOrWhiteSpace(source.Reason)
            ? $"Intentional deviation: {source.Target}"
            : $"Intentional deviation: {source.Reason}";
        OriginLabel = source.IntentOrigin switch
        {
            IntentOrigin.ExplicitPlayer => "Player stated",
            IntentOrigin.Inferred => "Inferred",
            _ => source.Confidence == FactConfidence.Confirmed ? "Confirmed" : "Recorded",
        };
        IsPlayerStated = source.IntentOrigin == IntentOrigin.ExplicitPlayer;
        IsInferred = source.IntentOrigin == IntentOrigin.Inferred;
        Detail = source.Target.Length > 0
            && !string.Equals(source.Target, source.Reason, StringComparison.OrdinalIgnoreCase)
            ? source.Target
            : string.Empty;
        RemoveCommand = new RelayCommand(() => remove(this));
        RemoveAutomationName = string.IsNullOrWhiteSpace(source.Target)
            ? "Remove deviation"
            : $"Remove deviation for {source.Target}";
    }

    public BuildDeviationView Source { get; }

    public string Target { get; }

    public string TargetKind { get; }

    public string Reason { get; }

    public IntentOrigin IntentOrigin { get; }

    public FactConfidence Confidence { get; }

    public string Label { get; }

    public string OriginLabel { get; }

    public string Detail { get; }

    public bool IsPlayerStated { get; }

    public bool IsInferred { get; }

    public string RemoveAutomationName { get; }

    public ICommand RemoveCommand { get; }
}

/// <summary>
/// Consolidated My Build view state: PoB2 sync context, conflict choice,
/// scoped skill-link editing with exact-revision undo, deviations, and
/// collapsible section state. Gear stays untouched in its own tab.
/// </summary>
public sealed class MyBuildViewModel : ObservableObject, IDisposable
{
    private readonly IUiDispatcher _dispatcher;
    private readonly ToastService _toasts;
    private readonly IMemoryService? _memory;
    private readonly Func<string> _profileKey;
    private readonly Pob2BuildViewModel? _pob2;
    private readonly Action _onMemoryChanged;
    private readonly ObservableCollection<SkillItemViewModel> _skills;
    private readonly ObservableCollection<BuildSyncConflictViewModel> _emptyConflicts = [];
    private readonly RelayCommand _undoCommand;
    private readonly RelayCommand _toggleNotablesCommand;
    private readonly RelayCommand _togglePersonalCommand;
    private MemoryView? _lastMemoryView;
    private string _editingSkillName = "";
    private int? _undoRev;
    private string _undoText = "";
    private bool _hasPob2;
    private bool _hasPob2Summary;
    private string _pob2SummaryLine = "";
    private string _provenanceText = "";
    private bool _showStaleness;
    private string _stalenessText = "";
    private int? _liveClientLevel;
    private bool _isNotablesExpanded = true;
    private bool _isPersonalExpanded = true;
    private bool _disposed;

    public MyBuildViewModel(
        IUiDispatcher dispatcher,
        ToastService toasts,
        IMemoryService? memory,
        Func<string> profileKey,
        Pob2BuildViewModel? pob2,
        ObservableCollection<SkillItemViewModel> skills,
        Action onMemoryChanged)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(profileKey);
        ArgumentNullException.ThrowIfNull(skills);
        ArgumentNullException.ThrowIfNull(onMemoryChanged);
        _dispatcher = dispatcher;
        _toasts = toasts;
        _memory = memory;
        _profileKey = profileKey;
        _pob2 = pob2;
        _skills = skills;
        _onMemoryChanged = onMemoryChanged;

        _undoCommand = new RelayCommand(Undo, () => ShowUndo);
        _toggleNotablesCommand = new RelayCommand(() => IsNotablesExpanded = !IsNotablesExpanded);
        _togglePersonalCommand = new RelayCommand(() => IsPersonalExpanded = !IsPersonalExpanded);
        Deviations = [];
        if (_pob2 is not null)
        {
            _pob2.PropertyChanged += OnPob2PropertyChanged;
            _pob2.Conflicts.CollectionChanged += OnConflictsChanged;
        }

        ApplyPob2Context(null);
    }

    public ObservableCollection<BuildDeviationViewModel> Deviations { get; }

    public bool HasDeviations => Deviations.Count > 0;

    public bool HasNoDeviations => Deviations.Count == 0;

    public Pob2BuildViewModel? Pob2 => _pob2;

    public bool HasPob2 => _hasPob2;

    public bool HasPob2Summary => _hasPob2Summary;

    public string Pob2SummaryLine => _pob2SummaryLine;

    public string ProvenanceText => _provenanceText;

    public bool ShowStaleness => _showStaleness;

    public string StalenessText => _stalenessText;

    public ObservableCollection<BuildSyncConflictViewModel> Conflicts => _pob2?.Conflicts ?? _emptyConflicts;

    public bool HasPob2Conflicts => Conflicts.Count > 0;

    public bool ShowUndo => _undoRev.HasValue && _undoText.Length > 0;

    public string UndoText => _undoText;

    public int? UndoRev => _undoRev;

    public bool IsNotablesExpanded
    {
        get => _isNotablesExpanded;
        set
        {
            if (SetProperty(ref _isNotablesExpanded, value))
            {
                OnPropertyChanged(nameof(NotablesToggleLabel));
            }
        }
    }

    public string NotablesToggleLabel => IsNotablesExpanded ? "Hide" : "Show";

    public bool IsPersonalExpanded
    {
        get => _isPersonalExpanded;
        set
        {
            if (SetProperty(ref _isPersonalExpanded, value))
            {
                OnPropertyChanged(nameof(PersonalToggleLabel));
            }
        }
    }

    public string PersonalToggleLabel => IsPersonalExpanded ? "Hide" : "Show";

    public string NotablesToggleAutomationName =>
        IsNotablesExpanded ? "Hide notables" : "Show notables";

    public string PersonalToggleAutomationName =>
        IsPersonalExpanded ? "Hide personal build notes" : "Show personal build notes";

    public ICommand UndoCommand => _undoCommand;

    public ICommand ToggleNotablesCommand => _toggleNotablesCommand;

    public ICommand TogglePersonalCommand => _togglePersonalCommand;

    public string SkillsEditHint =>
        "Edit links opens support editing for one skill only. Every other skill stays untouched.";

    public void ApplyMemoryView(MemoryView memory)
    {
        ArgumentNullException.ThrowIfNull(memory);
        _lastMemoryView = memory;
        if (_undoRev is int rev && memory.Rev != rev)
        {
            ClearUndoBanner();
        }

        SyncDeviations(memory.Deviations);
        ApplyEditState();
    }

    public void OnProfileChanged()
    {
        _lastMemoryView = null;
        _editingSkillName = "";
        Deviations.Clear();
        ClearUndoBanner();
        NotifyDeviationsChanged();
        foreach (SkillItemViewModel skill in _skills)
        {
            skill.SetEditingLinks(false);
        }
    }

    public void OnMemoryCleared()
    {
        _lastMemoryView = null;
        _editingSkillName = "";
        Deviations.Clear();
        ClearUndoBanner();
        NotifyDeviationsChanged();
    }

    public void ApplyPob2Context(int? liveClientLevel, Pob2BuildSummary? snapshotBuild = null)
    {
        _liveClientLevel = liveClientLevel;
        Pob2BuildSummary? summary = _pob2?.Summary ?? snapshotBuild;
        bool hasSummary = summary is not null;
        string sourceLine = _pob2 is not null && _pob2.HasSummary
            ? _pob2.SourceLine
            : summary?.SourceLabel ?? "";
        string buildLine = _pob2 is not null && _pob2.HasSummary
            ? _pob2.BuildLine
            : FormatSummaryBuildLine(summary);
        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(buildLine))
        {
            parts.Add(buildLine);
        }

        if (!string.IsNullOrWhiteSpace(sourceLine))
        {
            parts.Add(sourceLine);
        }

        _hasPob2 = _pob2 is not null;
        _hasPob2Summary = hasSummary;
        _pob2SummaryLine = parts.Count > 0
            ? string.Join(" \u00b7 ", parts)
            : hasSummary
                ? "PoB2 build linked"
                : "No PoB2 build linked yet.";
        _provenanceText = hasSummary
            ? "From PoB2 \u00b7 Full passive tree unconfirmed"
            : "Saved in My Build \u00b7 No PoB2 build linked yet";
        BuildSnapshotStaleness staleness = BuildSnapshotReconciler.EvaluateSnapshotStaleness(
            summary?.Level,
            liveClientLevel);
        _showStaleness = staleness.IsStale;
        _stalenessText = staleness.IsStale
            ? $"{staleness.Marker} \u00b7 Refresh when convenient."
            : "";
        NotifyPob2ContextChanged();
    }

    public void ToggleSkillLinks(SkillItemViewModel item)
    {
        if (item is null)
        {
            return;
        }

        bool open = !item.IsEditingLinks;
        foreach (SkillItemViewModel skill in _skills)
        {
            bool editing = open && ReferenceEquals(skill, item);
            skill.SetEditingLinks(editing);
        }

        _editingSkillName = open ? item.Name : "";
        if (open)
        {
            item.PrepareForEditing();
        }
    }

    public void RemoveSupport(SkillItemViewModel item, string support)
    {
        if (item is null || string.IsNullOrWhiteSpace(support))
        {
            return;
        }

        MutateSkill(item, SkillSupportMutationKind.Remove, support.Trim(), null, "");
    }

    public void AddSupport(SkillItemViewModel item)
    {
        if (item is null)
        {
            return;
        }

        string support = CharacterText.CollapseWhitespace(item.NewSupportText);
        if (support.Length == 0)
        {
            FailSkillEdit(item, "Enter a support gem name.");
            return;
        }

        if (support.Length > 80)
        {
            FailSkillEdit(item, "Support gem names must be 80 characters or fewer.");
            return;
        }

        string reason = CharacterText.CollapseWhitespace(item.NewSupportReason);
        if (MutateSkill(item, SkillSupportMutationKind.Add, support, null, reason))
        {
            item.NewSupportText = "";
            item.NewSupportReason = "";
        }
    }

    public void SwapSupport(SkillItemViewModel item)
    {
        if (item is null)
        {
            return;
        }

        string source = (item.SelectedSwapSource ?? string.Empty).Trim();
        if (source.Length == 0)
        {
            FailSkillEdit(item, "Choose a support gem to swap.");
            return;
        }

        string replacement = CharacterText.CollapseWhitespace(item.SwapReplacementText);
        if (replacement.Length == 0)
        {
            FailSkillEdit(item, "Enter the replacement support gem.");
            return;
        }

        if (string.Equals(source, replacement, StringComparison.OrdinalIgnoreCase))
        {
            FailSkillEdit(item, "Replacement must differ from the current support.");
            return;
        }

        if (replacement.Length > 80)
        {
            FailSkillEdit(item, "Support gem names must be 80 characters or fewer.");
            return;
        }

        string reason = CharacterText.CollapseWhitespace(item.NewSupportReason);
        if (MutateSkill(item, SkillSupportMutationKind.Swap, source, replacement, reason))
        {
            item.SwapReplacementText = "";
            item.NewSupportReason = "";
        }
    }

    public void RemoveDeviation(BuildDeviationViewModel deviation)
    {
        if (deviation is null)
        {
            return;
        }

        if (_memory is null)
        {
            _toasts.ShowError("Character memory updates are unavailable");
            return;
        }

        try
        {
            JsonObject? op = BuildRemoveDeviationOp(deviation.Source);
            if (op is null)
            {
                _toasts.ShowError("Could not find that build fact to update.");
                return;
            }

            _memory.Apply(
                _profileKey(),
                new OpsRequest { Ops = [op] },
                MemoryOrigin.Ui);
            string target = string.IsNullOrWhiteSpace(deviation.Target) ? "build" : deviation.Target;
            _toasts.ShowSuccess($"Cleared deviation for {target}");
            _onMemoryChanged();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _toasts.ShowError(
                $"Could not update deviation: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_pob2 is not null)
        {
            _pob2.PropertyChanged -= OnPob2PropertyChanged;
            _pob2.Conflicts.CollectionChanged -= OnConflictsChanged;
        }

        GC.SuppressFinalize(this);
    }

    private bool MutateSkill(
        SkillItemViewModel item,
        SkillSupportMutationKind kind,
        string support,
        string? replacement,
        string reason)
    {
        if (_memory is null)
        {
            _toasts.ShowError("Character memory updates are unavailable");
            return false;
        }

        try
        {
            IntentOrigin? reasonOrigin = reason.Length > 0
                ? IntentOrigin.ExplicitPlayer
                : null;
            SkillSupportMutationResult result = _memory.MutateSkillSupport(
                _profileKey(),
                item.Name,
                kind,
                support,
                replacementGem: replacement,
                reason: reason.Length > 0 ? reason : null,
                confidence: FactConfidence.Confirmed,
                source: "ui",
                reasonOrigin: reasonOrigin,
                origin: MemoryOrigin.Ui);
            if (!result.Succeeded)
            {
                FailSkillEdit(
                    item,
                    string.IsNullOrWhiteSpace(result.Question)
                        ? "Could not update skill links."
                        : result.Question);
                return false;
            }

            int? rev = result.Apply is { NoOp: false, Rev: > 0 } apply ? apply.Rev : null;
            if (result.Apply is { NoOp: true } || rev is null)
            {
                FailSkillEdit(item, "That change was already saved.");
                return false;
            }

            string summary = !string.IsNullOrWhiteSpace(result.Summary)
                ? result.Summary
                : !string.IsNullOrWhiteSpace(result.Apply?.Summary)
                    ? result.Apply!.Summary
                    : FallbackSummary(kind, item.Name, support, replacement);
            item.SetSupportError("");
            SetUndoBanner(summary, rev.Value);
            _onMemoryChanged();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FailSkillEdit(item, RelativeTimeFormatter.ErrorText(ex));
            return false;
        }
    }

    private void Undo()
    {
        if (_memory is null || _undoRev is not int rev)
        {
            return;
        }

        try
        {
            ApplyResult result = _memory.Undo(_profileKey(), rev, MemoryOrigin.Ui);
            string summary = string.IsNullOrWhiteSpace(result.Summary)
                ? "Undid build edit"
                : result.Summary;
            ClearUndoBanner();
            _toasts.ShowSuccess(summary);
            _onMemoryChanged();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _toasts.ShowError(
                $"Could not undo build edit: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    private void SetUndoBanner(string text, int rev)
    {
        _undoRev = rev;
        _undoText = text;
        NotifyUndoChanged();
    }

    private void ClearUndoBanner()
    {
        if (_undoRev is null && _undoText.Length == 0)
        {
            return;
        }

        _undoRev = null;
        _undoText = "";
        NotifyUndoChanged();
    }

    private void NotifyUndoChanged()
    {
        OnPropertyChanged(nameof(ShowUndo));
        OnPropertyChanged(nameof(UndoText));
        OnPropertyChanged(nameof(UndoRev));
        _undoCommand.NotifyCanExecuteChanged();
    }

    private void SyncDeviations(IReadOnlyList<BuildDeviationView>? deviations)
    {
        IReadOnlyList<BuildDeviationView> next = deviations ?? [];
        bool same = Deviations.Count == next.Count;
        if (same)
        {
            for (int index = 0; index < next.Count; index++)
            {
                BuildDeviationView left = Deviations[index].Source;
                BuildDeviationView right = next[index];
                if (!string.Equals(left.Target, right.Target, StringComparison.Ordinal)
                    || !string.Equals(left.TargetKind, right.TargetKind, StringComparison.Ordinal)
                    || !string.Equals(left.Reason, right.Reason, StringComparison.Ordinal)
                    || left.IntentOrigin != right.IntentOrigin
                    || left.Confidence != right.Confidence)
                {
                    same = false;
                    break;
                }
            }
        }

        if (!same)
        {
            Deviations.Clear();
            foreach (BuildDeviationView deviation in next)
            {
                Deviations.Add(new BuildDeviationViewModel(deviation, RemoveDeviation));
            }
        }

        NotifyDeviationsChanged();
    }

    private void NotifyDeviationsChanged()
    {
        OnPropertyChanged(nameof(HasDeviations));
        OnPropertyChanged(nameof(HasNoDeviations));
    }

    private void ApplyEditState()
    {
        if (_editingSkillName.Length == 0)
        {
            foreach (SkillItemViewModel skill in _skills)
            {
                skill.SetEditingLinks(false);
            }

            return;
        }

        bool found = false;
        foreach (SkillItemViewModel skill in _skills)
        {
            bool editing = string.Equals(skill.Name, _editingSkillName, StringComparison.OrdinalIgnoreCase);
            skill.SetEditingLinks(editing);
            found |= editing;
        }

        if (!found)
        {
            _editingSkillName = "";
        }
    }

    private void FailSkillEdit(SkillItemViewModel item, string message)
    {
        string text = message ?? "";
        item.SetSupportError(text);
        if (text.Length > 0)
        {
            _dispatcher.BeginInvoke(() => _toasts.ShowError(text));
        }
    }

    private void OnPob2PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || string.Equals(e.PropertyName, nameof(Pob2BuildViewModel.Summary), StringComparison.Ordinal)
            || string.Equals(e.PropertyName, nameof(Pob2BuildViewModel.HasSummary), StringComparison.Ordinal)
            || string.Equals(e.PropertyName, nameof(Pob2BuildViewModel.SourceLine), StringComparison.Ordinal)
            || string.Equals(e.PropertyName, nameof(Pob2BuildViewModel.BuildLine), StringComparison.Ordinal)
            || string.Equals(e.PropertyName, nameof(Pob2BuildViewModel.IsEmpty), StringComparison.Ordinal))
        {
            ApplyPob2Context(_liveClientLevel);
        }
    }

    private void OnConflictsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Conflicts));
        OnPropertyChanged(nameof(HasPob2Conflicts));
    }

    private void NotifyPob2ContextChanged()
    {
        OnPropertyChanged(nameof(HasPob2));
        OnPropertyChanged(nameof(HasPob2Summary));
        OnPropertyChanged(nameof(Pob2SummaryLine));
        OnPropertyChanged(nameof(ProvenanceText));
        OnPropertyChanged(nameof(ShowStaleness));
        OnPropertyChanged(nameof(StalenessText));
        OnPropertyChanged(nameof(Conflicts));
        OnPropertyChanged(nameof(HasPob2Conflicts));
    }

    private JsonObject? BuildRemoveDeviationOp(BuildDeviationView deviation)
    {
        string kind = (deviation.TargetKind ?? string.Empty).Trim().ToLowerInvariant();
        MemoryView view = _lastMemoryView ?? new MemoryView();
        if (kind == "skill")
        {
            SkillView? skill = view.Skills.FirstOrDefault(
                item => string.Equals(item.Name, deviation.Target, StringComparison.OrdinalIgnoreCase));
            if (skill is null)
            {
                return null;
            }

            return BuildSkillUpsertClearDeviationOp(skill);
        }

        if (kind is "note" or "preference" or "deviation")
        {
            NoteView? note = view.Notes.FirstOrDefault(
                item => string.Equals(item.Text, deviation.Target, StringComparison.OrdinalIgnoreCase));
            if (note is null)
            {
                return null;
            }

            return new JsonObject
            {
                ["op"] = "notes.remove",
                ["id"] = note.Id,
            };
        }

        if (kind is "passive" or "passive_section")
        {
            PassivesView? passives = view.Passives;
            if (passives is null)
            {
                return null;
            }

            return BuildPassivesClearDeviationOp(
                passives,
                clearSectionDeviation: kind == "passive_section",
                clearNodeDeviationFor: kind == "passive" ? deviation.Target : null);
        }

        return null;
    }

    private static JsonObject BuildSkillUpsertClearDeviationOp(SkillView skill)
    {
        var supports = new JsonArray();
        foreach (string support in skill.Supports)
        {
            supports.Add(JsonValue.Create(support));
        }

        var item = new JsonObject
        {
            ["name"] = skill.Name,
            ["kind"] = string.IsNullOrWhiteSpace(skill.Kind) ? "active" : skill.Kind,
            ["level"] = skill.Level.HasValue ? JsonValue.Create(skill.Level.Value) : null,
            ["supports"] = supports,
            ["weapon_set"] = skill.WeaponSet.HasValue ? JsonValue.Create(skill.WeaponSet.Value) : null,
            ["source"] = "manual",
            ["confidence"] = BuildProvenance.WireConfirmed,
            ["updated_at_utc"] = BuildProvenance.FormatTimestamp(DateTimeOffset.UtcNow),
            ["deviation_reason"] = null,
            ["intent_origin"] = BuildProvenance.WireUnspecified,
        };
        return new JsonObject
        {
            ["op"] = "skills.upsert",
            ["skills"] = new JsonArray(item),
        };
    }

    private static JsonObject BuildPassivesClearDeviationOp(
        PassivesView passives,
        bool clearSectionDeviation,
        string? clearNodeDeviationFor)
    {
        var op = new JsonObject
        {
            ["op"] = "passives.set",
            ["keystones"] = PassiveArray(passives.Keystones, clearNodeDeviationFor),
            ["notables"] = PassiveArray(passives.Notables, clearNodeDeviationFor),
            ["ascendancy"] = PassiveArray(passives.Ascendancy, clearNodeDeviationFor),
            ["confidence"] = BuildProvenance.ToWire(passives.Confidence),
        };
        if (IsKnownSource(passives.Source))
        {
            op["source"] = passives.Source.Trim().ToLowerInvariant();
        }

        if (passives.UpdatedAtUtc.HasValue)
        {
            op["updated_at_utc"] = BuildProvenance.FormatTimestamp(passives.UpdatedAtUtc.Value);
        }

        if (passives.Note.Length > 0)
        {
            op["note"] = passives.Note;
        }

        if (clearSectionDeviation)
        {
            op["deviation_reason"] = null;
            op["intent_origin"] = BuildProvenance.WireUnspecified;
        }
        else
        {
            if (passives.DeviationReason.Length > 0)
            {
                op["deviation_reason"] = passives.DeviationReason;
            }

            if (passives.IntentOrigin != IntentOrigin.Unspecified)
            {
                op["intent_origin"] = BuildProvenance.ToWire(passives.IntentOrigin);
            }
        }

        return op;
    }

    private static JsonArray PassiveArray(IReadOnlyList<PassiveNodeView> nodes, string? clearDeviationFor)
    {
        var array = new JsonArray();
        foreach (PassiveNodeView node in nodes)
        {
            bool clear = !string.IsNullOrWhiteSpace(clearDeviationFor)
                && string.Equals(node.Name, clearDeviationFor, StringComparison.OrdinalIgnoreCase);
            var item = new JsonObject
            {
                ["name"] = node.Name,
                ["weapon_set"] = node.WeaponSet.HasValue ? JsonValue.Create(node.WeaponSet.Value) : null,
                ["confidence"] = BuildProvenance.ToWire(node.Confidence),
            };
            if (IsKnownSource(node.Source))
            {
                item["source"] = node.Source.Trim().ToLowerInvariant();
            }

            if (node.UpdatedAtUtc.HasValue)
            {
                item["updated_at_utc"] = BuildProvenance.FormatTimestamp(node.UpdatedAtUtc.Value);
            }

            if (node.Note.Length > 0)
            {
                item["note"] = node.Note;
            }

            if (!clear && node.DeviationReason.Length > 0)
            {
                item["deviation_reason"] = node.DeviationReason;
            }

            if (!clear && node.IntentOrigin != IntentOrigin.Unspecified)
            {
                item["intent_origin"] = BuildProvenance.ToWire(node.IntentOrigin);
            }

            array.Add(item);
        }

        return array;
    }

    private static bool IsKnownSource(string? source)
    {
        string value = (source ?? string.Empty).Trim().ToLowerInvariant();
        return value is "screenshot" or "clipboard" or "voice" or "ui" or "import" or "chat" or "manual" or "pob2";
    }

    private static string FallbackSummary(
        SkillSupportMutationKind kind,
        string skillName,
        string support,
        string? replacement)
    {
        return kind switch
        {
            SkillSupportMutationKind.Add => $"Added {support} to {skillName}",
            SkillSupportMutationKind.Swap => $"Swapped {support} to {replacement} on {skillName}",
            _ => $"Removed {support} from {skillName}",
        };
    }

    private static string FormatSummaryBuildLine(Pob2BuildSummary? summary)
    {
        if (summary is null)
        {
            return "";
        }

        var parts = new List<string>(2);
        if (summary.Level > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"Lv {summary.Level}"));
        }

        string className = (summary.AscendClassName ?? string.Empty).Trim();
        if (className.Length == 0)
        {
            className = (summary.ClassName ?? string.Empty).Trim();
        }

        if (className.Length > 0)
        {
            parts.Add(className);
        }

        return string.Join(" ", parts);
    }
}
