using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Poe2;
using Microsoft.Win32;

namespace Backseat.App.ViewModels;

/// <summary>
/// One player-facing conflict between a Confirmed My Build edit and a fresh
/// PoB2 snapshot. Offers two calm choices: keep the player's edit or take PoB2.
/// </summary>
public sealed class BuildSyncConflictViewModel : ObservableObject
{
    public BuildSyncConflictViewModel(
        BuildSyncConflict conflict,
        Action<BuildSyncConflictViewModel> keepMyEdit,
        Action<BuildSyncConflictViewModel> usePob2)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        ArgumentNullException.ThrowIfNull(keepMyEdit);
        ArgumentNullException.ThrowIfNull(usePob2);
        Conflict = conflict;
        Target = conflict.Target;
        Kind = conflict.Kind;
        KindLabel = conflict.Kind switch
        {
            "skill_supports" => "Supports",
            "skill_level" => "Gem level",
            "passive_count" => "Passives",
            _ => "Build fact",
        };
        Message = string.IsNullOrWhiteSpace(conflict.Message)
            ? $"PoB2 has a different value for {Target}."
            : conflict.Message;
        ConfirmedDisplay = FormatValue(conflict.Kind, conflict.ConfirmedValue);
        ObservedDisplay = FormatValue(conflict.Kind, conflict.ObservedValue);
        ComparisonText = $"Your edit: {ConfirmedDisplay} \u00b7 PoB2: {ObservedDisplay}";
        AutomationName = $"{KindLabel} conflict for {Target}";
        IsCountOnlyPassiveConflict = string.Equals(Kind, "passive_count", StringComparison.Ordinal);
        ShowUsePob2 = !IsCountOnlyPassiveConflict;
        KeepMyEditLabel = IsCountOnlyPassiveConflict
            ? "Keep my passives & update baseline"
            : "Keep my edit";
        KeepMyEditToolTip = IsCountOnlyPassiveConflict
            ? "Keep your confirmed passives and refresh their confirmation time so this PoB2 snapshot stops asking."
            : "Keep your confirmed My Build value and refresh its confirmation time.";
        KeepMyEditCommand = new RelayCommand(() => keepMyEdit(this));
        UsePob2Command = new RelayCommand(() => usePob2(this), () => ShowUsePob2);
    }

    public BuildSyncConflict Conflict { get; }

    public string Target { get; }

    public string Kind { get; }

    public string KindLabel { get; }

    public string Message { get; }

    public string ConfirmedDisplay { get; }

    public string ObservedDisplay { get; }

    public string ComparisonText { get; }

    public string AutomationName { get; }

    public bool IsCountOnlyPassiveConflict { get; }

    public bool ShowUsePob2 { get; }

    public string KeepMyEditLabel { get; }

    public string KeepMyEditToolTip { get; }

    public RelayCommand KeepMyEditCommand { get; }

    public RelayCommand UsePob2Command { get; }

    private static string FormatValue(string kind, string raw)
    {
        string value = (raw ?? string.Empty).Trim();
        if (kind == "skill_level")
        {
            return value.Length == 0 ? "No level" : $"Lv {value}";
        }

        if (kind == "passive_count")
        {
            return value.Length == 0 ? "Unknown" : $"{value} passives";
        }

        return value.Length == 0 ? "None" : value;
    }
}

/// <summary>
/// UI state for the Path of Building 2 build card shown on PoE2 profiles.
/// Wraps <see cref="IPob2BuildService"/> with inline paste-code and two-step
/// clear flows, preserving the last valid summary when an import fails.
/// </summary>
public sealed class Pob2BuildViewModel : ObservableObject
{
    private const string MissingServiceMessage = "PoB2 build sync is unavailable.";
    private const string EmptyShareCodeMessage = "Paste a PoB2 export code or pobb.in link to import.";
    private const string NoBuildsFolderMessage = "No local Path of Building 2 builds folder found yet.";
    private const string NoBuildFilesFoundMessage = "No Path of Building 2 build files found in your local Builds folder yet.";
    private const string DefaultSourceLabel = "Synced build";
    private const string SharedCodeSourceLabel = "Shared code";
    private const string PobbInSourceLabel = "pobb.in";

    private readonly IPob2BuildService? _service;
    private readonly IMemoryService? _memory;
    private readonly Func<string?> _pickXmlFile;
    private readonly IClock _clock;
    private readonly IPob2BuildDiscovery _buildDiscovery;
    private string _profileKey;
    private int _profileGeneration;
    private Pob2BuildSummary? _summary;
    private bool _isSyncing;
    private string _statusMessage = string.Empty;
    private string _errorMessage = string.Empty;
    private bool _isPasteCodeOpen;
    private string _shareCodeText = string.Empty;
    private bool _isConfirmingClear;

    public event Action? MemoryChanged;

    public Pob2BuildViewModel(
        IPob2BuildService? service = null,
        string profileKey = "poe2",
        Func<string?>? pickXmlFile = null,
        IClock? clock = null,
        IPob2BuildDiscovery? buildDiscovery = null,
        IMemoryService? memory = null)
    {
        _service = service;
        _memory = memory;
        _profileKey = NormalizeProfileKey(profileKey);
        _buildDiscovery = buildDiscovery ?? new Pob2BuildDiscovery();
        _pickXmlFile = pickXmlFile ?? PickXmlFileWithDialog;
        _clock = clock ?? new SystemClock();
        DetectLatestBuildCommand = new AsyncRelayCommand(DetectLatestBuildAsync, () => !IsSyncing, OnCommandError);
        ImportXmlCommand = new AsyncRelayCommand(ImportXmlAsync, () => !IsSyncing, OnCommandError);
        TogglePasteCodeCommand = new RelayCommand(TogglePasteCode, () => !IsSyncing);
        SubmitShareCodeCommand = new AsyncRelayCommand(SubmitShareCodeAsync, () => !IsSyncing, OnCommandError);
        CancelPasteCodeCommand = new RelayCommand(CancelPasteCode);
        SyncNowCommand = new AsyncRelayCommand(SyncNowAsync, () => !IsSyncing && HasSourcePath, OnCommandError);
        RequestClearCommand = new RelayCommand(RequestClear, () => !IsSyncing && HasSummary);
        ConfirmClearCommand = new AsyncRelayCommand(ConfirmClearAsync, () => !IsSyncing && IsConfirmingClear, OnCommandError);
        CancelClearCommand = new RelayCommand(CancelClear);
        Conflicts = [];
        Conflicts.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasConflicts));
        LoadSummaryFromService();
    }

    public string ProfileKey => _profileKey;

    public Pob2BuildSummary? Summary => _summary;

    public bool HasSummary => _summary is not null;

    public bool IsEmpty => _summary is null;

    public ObservableCollection<BuildSyncConflictViewModel> Conflicts { get; }

    public bool HasConflicts => Conflicts.Count > 0;

    public bool HasSourcePath => !string.IsNullOrWhiteSpace(_summary?.SourcePath);

    public bool IsSyncing
    {
        get => _isSyncing;
        private set
        {
            if (SetProperty(ref _isSyncing, value))
            {
                OnPropertyChanged(nameof(StatusText));
                NotifyCommandStates();
            }
        }
    }

    public string StatusText => IsSyncing ? "Syncing..." : _statusMessage;

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(_errorMessage);

    public bool IsPasteCodeOpen
    {
        get => _isPasteCodeOpen;
        private set
        {
            if (SetProperty(ref _isPasteCodeOpen, value))
            {
                NotifyCommandStates();
            }
        }
    }

    public string ShareCodeText
    {
        get => _shareCodeText;
        set => SetProperty(ref _shareCodeText, value ?? string.Empty);
    }

    public bool IsConfirmingClear
    {
        get => _isConfirmingClear;
        private set
        {
            if (SetProperty(ref _isConfirmingClear, value))
            {
                NotifyCommandStates();
            }
        }
    }

    public string SourceLine
    {
        get
        {
            if (_summary is not { } summary)
            {
                return string.Empty;
            }

            string label = (summary.SourceLabel ?? string.Empty).Trim();
            if (label.Length == 0)
            {
                label = FileNameOrEmpty(summary.SourcePath);
            }

            if (label.Length == 0)
            {
                label = string.Equals(summary.SourceKind, "pobb_in", StringComparison.OrdinalIgnoreCase)
                    ? PobbInSourceLabel
                    : string.Equals(summary.SourceKind, "share_code", StringComparison.OrdinalIgnoreCase)
                        ? SharedCodeSourceLabel
                        : DefaultSourceLabel;
            }

            if (summary.SyncedAtUtc == default)
            {
                return label;
            }

            string relative = RelativeTimeFormatter.FormatRelative(summary.SyncedAtUtc, _clock.UtcNow);
            return relative.Length > 0 ? $"{label} \u00B7 {relative}" : label;
        }
    }

    public string BuildLine
    {
        get
        {
            if (_summary is not { } summary)
            {
                return string.Empty;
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

    public string PoolsLine
    {
        get
        {
            if (_summary?.Stats is not { } stats)
            {
                return string.Empty;
            }

            var parts = new List<string>(4);
            AddStat(parts, "Life", stats.Life);
            AddStat(parts, "ES", stats.EnergyShield);
            AddStat(parts, "Mana", stats.Mana);
            AddStat(parts, "Spirit", stats.Spirit);
            return string.Join(" \u00B7 ", parts);
        }
    }

    public string DefencesLine
    {
        get
        {
            if (_summary?.Stats is not { } stats)
            {
                return string.Empty;
            }

            var parts = new List<string>(2);
            string resists = FormatResists(stats);
            if (resists.Length > 0)
            {
                parts.Add(resists);
            }

            double? dps = FirstPositive(stats.CombinedDps, stats.TotalDps, stats.FullDps);
            if (dps is double value)
            {
                parts.Add($"DPS {FormatDps(value)}");
            }

            return string.Join(" \u00B7 ", parts);
        }
    }

    public string CountsLine
    {
        get
        {
            if (_summary is not { } summary)
            {
                return string.Empty;
            }

            var parts = new List<string>(3);
            if (summary.ActiveSkillCount > 0)
            {
                parts.Add(summary.ActiveSkillCount == 1 ? "1 skill" : $"{summary.ActiveSkillCount} skills");
            }

            if (summary.EquippedItemCount > 0)
            {
                parts.Add($"{summary.EquippedItemCount} gear");
            }

            if (summary.AllocatedNodeCount > 0)
            {
                parts.Add(
                    summary.AllocatedNodeCount == 1
                        ? "1 passive"
                        : $"{summary.AllocatedNodeCount} passives");
            }

            return string.Join(" \u00B7 ", parts);
        }
    }

    public AsyncRelayCommand DetectLatestBuildCommand { get; }

    public AsyncRelayCommand ImportXmlCommand { get; }

    public RelayCommand TogglePasteCodeCommand { get; }

    public AsyncRelayCommand SubmitShareCodeCommand { get; }

    public RelayCommand CancelPasteCodeCommand { get; }

    public AsyncRelayCommand SyncNowCommand { get; }

    public RelayCommand RequestClearCommand { get; }

    public AsyncRelayCommand ConfirmClearCommand { get; }

    public RelayCommand CancelClearCommand { get; }

    public void SetProfile(string profileKey)
    {
        string next = NormalizeProfileKey(profileKey);
        if (string.Equals(_profileKey, next, StringComparison.Ordinal))
        {
            return;
        }

        _profileKey = next;
        _profileGeneration++;
        OnPropertyChanged(nameof(ProfileKey));
        ResetTransientState();
        LoadSummaryFromService();
    }

    public void UpdateSummary(Pob2BuildSummary? summary)
    {
        if (SetSummary(summary))
        {
            ErrorMessage = string.Empty;
            SetStatusMessage(string.Empty);
            if (summary is null)
            {
                ApplyConflicts(null);
            }
        }
    }

    /// <summary>
    /// Surfaces conflicts returned by a fresh PoB2 sync without nagging when
    /// there is nothing to choose between.
    /// </summary>
    public void ApplyConflicts(IReadOnlyList<BuildSyncConflict>? conflicts)
    {
        Conflicts.Clear();
        if (conflicts is null || conflicts.Count == 0)
        {
            return;
        }

        foreach (BuildSyncConflict conflict in conflicts)
        {
            if (conflict is null)
            {
                continue;
            }

            Conflicts.Add(new BuildSyncConflictViewModel(conflict, KeepMyEdit, UsePob2));
        }
    }

    public string? ResolveInitialBuildsDirectory()
    {
        try
        {
            string? dir = _buildDiscovery.FindExistingBuildsDirectory();
            return !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) ? dir : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    public void CancelPasteCode()
    {
        IsPasteCodeOpen = false;
        ShareCodeText = string.Empty;
    }

    public void CancelClear()
    {
        IsConfirmingClear = false;
    }

    private async Task DetectLatestBuildAsync()
    {
        if (IsSyncing)
        {
            return;
        }

        if (_service is null)
        {
            ErrorMessage = MissingServiceMessage;
            return;
        }

        string targetProfileKey = _profileKey;
        int targetGeneration = _profileGeneration;
        IsPasteCodeOpen = false;
        ShareCodeText = string.Empty;
        IsConfirmingClear = false;
        IsSyncing = true;
        ErrorMessage = string.Empty;
        SetStatusMessage(string.Empty);
        try
        {
            Pob2DiscoveredBuild? latest = await Task
                .Run(() => _buildDiscovery.FindLatestBuildXml())
                .ConfigureAwait(true);
            if (IsStale(targetProfileKey, targetGeneration))
            {
                return;
            }

            if (latest is null)
            {
                string? existingDir = await Task
                    .Run(() => _buildDiscovery.FindExistingBuildsDirectory())
                    .ConfigureAwait(true);
                if (IsStale(targetProfileKey, targetGeneration))
                {
                    return;
                }

                SetStatusMessage(string.IsNullOrWhiteSpace(existingDir)
                    ? NoBuildsFolderMessage
                    : NoBuildFilesFoundMessage);
                return;
            }

            Pob2SyncResult result = await _service.ImportXmlFileAsync(targetProfileKey, latest.FilePath).ConfigureAwait(true);
            if (IsStale(targetProfileKey, targetGeneration))
            {
                return;
            }

            if (ApplySyncResult(result))
            {
                _service.WatchConfiguredPath(targetProfileKey, latest.FilePath);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!IsStale(targetProfileKey, targetGeneration))
            {
                ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
            }
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private async Task ImportXmlAsync()
    {
        if (IsSyncing)
        {
            return;
        }

        string? picked = _pickXmlFile();
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        if (_service is null)
        {
            ErrorMessage = MissingServiceMessage;
            return;
        }

        string path = picked!.Trim();
        string targetProfileKey = _profileKey;
        int targetGeneration = _profileGeneration;
        IsSyncing = true;
        ErrorMessage = string.Empty;
        SetStatusMessage(string.Empty);
        try
        {
            Pob2SyncResult result = await _service.ImportXmlFileAsync(targetProfileKey, path).ConfigureAwait(true);
            if (IsStale(targetProfileKey, targetGeneration))
            {
                return;
            }

            ApplySyncResult(result);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!IsStale(targetProfileKey, targetGeneration))
            {
                ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
            }
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private void TogglePasteCode()
    {
        if (IsSyncing)
        {
            return;
        }

        if (IsPasteCodeOpen)
        {
            CancelPasteCode();
            return;
        }

        IsConfirmingClear = false;
        IsPasteCodeOpen = true;
    }

    private async Task SubmitShareCodeAsync()
    {
        if (IsSyncing)
        {
            return;
        }

        string code = (ShareCodeText ?? string.Empty).Trim();
        if (code.Length == 0)
        {
            ErrorMessage = EmptyShareCodeMessage;
            return;
        }

        if (_service is null)
        {
            ErrorMessage = MissingServiceMessage;
            return;
        }

        string targetProfileKey = _profileKey;
        int targetGeneration = _profileGeneration;
        IsSyncing = true;
        ErrorMessage = string.Empty;
        SetStatusMessage(string.Empty);
        try
        {
            Pob2SyncResult result = await _service.ImportShareCodeAsync(targetProfileKey, code).ConfigureAwait(true);
            if (IsStale(targetProfileKey, targetGeneration))
            {
                return;
            }

            if (ApplySyncResult(result))
            {
                IsPasteCodeOpen = false;
                ShareCodeText = string.Empty;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!IsStale(targetProfileKey, targetGeneration))
            {
                ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
            }
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private async Task SyncNowAsync()
    {
        if (IsSyncing)
        {
            return;
        }

        if (_service is null)
        {
            ErrorMessage = MissingServiceMessage;
            return;
        }

        string targetProfileKey = _profileKey;
        int targetGeneration = _profileGeneration;
        IsSyncing = true;
        ErrorMessage = string.Empty;
        SetStatusMessage(string.Empty);
        try
        {
            Pob2SyncResult result = await _service.SyncFromConfiguredPathAsync(targetProfileKey).ConfigureAwait(true);
            if (IsStale(targetProfileKey, targetGeneration))
            {
                return;
            }

            ApplySyncResult(result);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!IsStale(targetProfileKey, targetGeneration))
            {
                ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
            }
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private void RequestClear()
    {
        if (IsSyncing || !HasSummary)
        {
            return;
        }

        IsPasteCodeOpen = false;
        ShareCodeText = string.Empty;
        IsConfirmingClear = true;
    }

    private async Task ConfirmClearAsync()
    {
        if (IsSyncing || !IsConfirmingClear)
        {
            return;
        }

        if (_service is null)
        {
            IsConfirmingClear = false;
            ErrorMessage = MissingServiceMessage;
            return;
        }

        string targetProfileKey = _profileKey;
        int targetGeneration = _profileGeneration;
        IsSyncing = true;
        ErrorMessage = string.Empty;
        SetStatusMessage(string.Empty);
        try
        {
            await _service.ClearAsync(targetProfileKey).ConfigureAwait(true);
            if (IsStale(targetProfileKey, targetGeneration))
            {
                return;
            }

            IsConfirmingClear = false;
            IsPasteCodeOpen = false;
            ShareCodeText = string.Empty;
            SetSummary(null);
            ApplyConflicts(null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            IsConfirmingClear = false;
            if (!IsStale(targetProfileKey, targetGeneration))
            {
                ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
            }
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private bool ApplySyncResult(Pob2SyncResult result)
    {
        if (result.Succeeded)
        {
            ErrorMessage = string.Empty;
            if (result.Snapshot is not null)
            {
                SetSummary(result.Snapshot.ToSummary());
            }

            if (result.Reconciliation is not null)
            {
                ApplyConflicts(result.Reconciliation.Conflicts);
            }
            else if (!result.Unchanged)
            {
                ApplyConflicts(null);
            }

            return true;
        }

        ErrorMessage = string.IsNullOrWhiteSpace(result.ErrorMessage)
            ? "Could not sync the PoB2 build."
            : result.ErrorMessage;
        return false;
    }

    private void LoadSummaryFromService()
    {
        if (_service is null)
        {
            SetSummary(null);
            return;
        }

        try
        {
            SetSummary(_service.GetSummary(_profileKey));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetSummary(null);
            ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
        }
    }

    private bool SetSummary(Pob2BuildSummary? summary)
    {
        if (Equals(_summary, summary))
        {
            return false;
        }

        _summary = summary;
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasSummary));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasSourcePath));
        OnPropertyChanged(nameof(SourceLine));
        OnPropertyChanged(nameof(BuildLine));
        OnPropertyChanged(nameof(PoolsLine));
        OnPropertyChanged(nameof(DefencesLine));
        OnPropertyChanged(nameof(CountsLine));
        NotifyCommandStates();
        return true;
    }

    private void ResetTransientState()
    {
        IsPasteCodeOpen = false;
        ShareCodeText = string.Empty;
        IsConfirmingClear = false;
        ErrorMessage = string.Empty;
        Conflicts.Clear();
        SetStatusMessage(string.Empty);
    }

    private void KeepMyEdit(BuildSyncConflictViewModel item)
    {
        if (_memory is null)
        {
            RemoveConflict(item);
            return;
        }

        try
        {
            MemoryView view = _memory.View(_profileKey);
            JsonObject? op = item.Kind switch
            {
                "skill_supports" or "skill_level" => BuildKeepSkillOp(item, view),
                "passive_count" => BuildPassivesKeepOp(view),
                _ => null,
            };
            if (op is not null)
            {
                _memory.Apply(_profileKey, new OpsRequest { Ops = [op] }, MemoryOrigin.Ui);
            }

            if (item.IsCountOnlyPassiveConflict)
            {
                SetStatusMessage("Kept your passives and updated the baseline time.");
            }
            else
            {
                string target = string.IsNullOrWhiteSpace(item.Target) ? "your build" : item.Target;
                SetStatusMessage($"Kept your edit for {target}.");
            }

            RemoveConflict(item);
            MemoryChanged?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
        }
    }

    private void UsePob2(BuildSyncConflictViewModel item)
    {
        if (item.IsCountOnlyPassiveConflict)
        {
            SetStatusMessage("PoB2 has no named passive nodes to apply for this count change.");
            return;
        }

        if (_memory is null)
        {
            RemoveConflict(item);
            return;
        }

        try
        {
            MemoryView view = _memory.View(_profileKey);
            Pob2BuildSnapshot? snapshot = TryGetSnapshot();
            string target = (item.Target ?? string.Empty).Trim();
            JsonObject? op = item.Kind switch
            {
                "skill_supports" => BuildUsePob2SupportsOp(item, view, snapshot, target),
                "skill_level" => BuildUsePob2LevelOp(item, view, snapshot, target),
                _ => null,
            };
            if (op is not null)
            {
                _memory.Apply(_profileKey, new OpsRequest { Ops = [op] }, MemoryOrigin.Ui);
            }

            string label = string.IsNullOrWhiteSpace(target) ? "your build" : target;
            SetStatusMessage($"Applied PoB2 values for {label}.");
            RemoveConflict(item);
            MemoryChanged?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorMessage = RelativeTimeFormatter.ErrorText(ex);
        }
    }

    private void RemoveConflict(BuildSyncConflictViewModel item)
    {
        if (ReferenceEquals(item, null))
        {
            return;
        }

        if (Conflicts.Remove(item))
        {
            OnPropertyChanged(nameof(HasConflicts));
        }
    }

    private Pob2BuildSnapshot? TryGetSnapshot()
    {
        if (_service is null)
        {
            return null;
        }

        try
        {
            return _service.GetSnapshot(_profileKey);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private JsonObject? BuildKeepSkillOp(BuildSyncConflictViewModel item, MemoryView view)
    {
        SkillView? skill = FindSkill(view, item.Target);
        string name = skill?.Name ?? item.Target;
        if (name.Length == 0)
        {
            return null;
        }

        IReadOnlyList<string> supports = skill?.Supports ?? SplitSupports(item.Conflict.ConfirmedValue);
        int? level = skill?.Level;
        if (level is null && item.Kind == "skill_level")
        {
            level = ParsePositiveInt(item.Conflict.ConfirmedValue);
        }

        return BuildSkillUpsertOp(
            name,
            skill?.Kind ?? "active",
            level,
            supports,
            skill?.WeaponSet,
            source: "manual",
            confidence: FactConfidence.Confirmed,
            clearDeviation: false);
    }

    private JsonObject BuildUsePob2SupportsOp(
        BuildSyncConflictViewModel item,
        MemoryView view,
        Pob2BuildSnapshot? snapshot,
        string target)
    {
        SkillView? skill = FindSkill(view, target);
        string name = skill?.Name ?? target;
        IReadOnlyList<string> supports = [];
        int? level = skill?.Level;
        if (snapshot is not null
            && TryFindObservedSkill(snapshot, name, out IReadOnlyList<string> observedSupports, out int? observedLevel))
        {
            supports = observedSupports;
            level = observedLevel ?? level;
        }
        else
        {
            supports = SplitSupports(item.Conflict.ObservedValue);
        }

        return BuildSkillUpsertOp(
            name,
            skill?.Kind ?? "active",
            level,
            supports,
            skill?.WeaponSet,
            source: "manual",
            confidence: FactConfidence.Confirmed,
            clearDeviation: true);
    }

    private JsonObject BuildUsePob2LevelOp(
        BuildSyncConflictViewModel item,
        MemoryView view,
        Pob2BuildSnapshot? snapshot,
        string target)
    {
        SkillView? skill = FindSkill(view, target);
        string name = skill?.Name ?? target;
        int? level = null;
        if (snapshot is not null
            && TryFindObservedSkill(snapshot, name, out _, out int? observedLevel))
        {
            level = observedLevel;
        }

        level ??= ParsePositiveInt(item.Conflict.ObservedValue);
        return BuildSkillUpsertOp(
            name,
            skill?.Kind ?? "active",
            level,
            skill?.Supports ?? [],
            skill?.WeaponSet,
            source: "manual",
            confidence: FactConfidence.Confirmed,
            clearDeviation: true);
    }

    private JsonObject? BuildPassivesKeepOp(MemoryView view)
    {
        PassivesView? passives = view.Passives;
        if (passives is null)
        {
            return null;
        }

        var op = new JsonObject
        {
            ["op"] = "passives.set",
            ["keystones"] = PassiveArray(passives.Keystones),
            ["notables"] = PassiveArray(passives.Notables),
            ["ascendancy"] = PassiveArray(passives.Ascendancy),
            ["confidence"] = BuildProvenance.ToWire(passives.Confidence),
            ["updated_at_utc"] = BuildProvenance.FormatTimestamp(_clock.UtcNow),
        };
        if (IsKnownSource(passives.Source))
        {
            op["source"] = passives.Source.Trim().ToLowerInvariant();
        }

        if (passives.Note.Length > 0)
        {
            op["note"] = passives.Note;
        }

        if (passives.DeviationReason.Length > 0)
        {
            op["deviation_reason"] = passives.DeviationReason;
        }

        if (passives.IntentOrigin != IntentOrigin.Unspecified)
        {
            op["intent_origin"] = BuildProvenance.ToWire(passives.IntentOrigin);
        }

        return op;
    }

    private static JsonObject BuildSkillUpsertOp(
        string name,
        string kind,
        int? level,
        IReadOnlyList<string> supports,
        int? weaponSet,
        string source,
        FactConfidence confidence,
        bool clearDeviation)
    {
        var supportsArray = new JsonArray();
        foreach (string support in supports)
        {
            if (!string.IsNullOrWhiteSpace(support))
            {
                supportsArray.Add(JsonValue.Create(support.Trim()));
            }
        }

        var skill = new JsonObject
        {
            ["name"] = name,
            ["kind"] = kind,
            ["level"] = level.HasValue ? JsonValue.Create(level.Value) : null,
            ["supports"] = supportsArray,
            ["weapon_set"] = weaponSet.HasValue ? JsonValue.Create(weaponSet.Value) : null,
            ["source"] = source,
            ["confidence"] = BuildProvenance.ToWire(confidence),
            ["updated_at_utc"] = BuildProvenance.FormatTimestamp(DateTimeOffset.UtcNow),
        };
        if (clearDeviation)
        {
            skill["deviation_reason"] = null;
            skill["intent_origin"] = BuildProvenance.WireUnspecified;
        }

        return new JsonObject
        {
            ["op"] = "skills.upsert",
            ["skills"] = new JsonArray(skill),
        };
    }

    private static JsonArray PassiveArray(IReadOnlyList<PassiveNodeView> nodes)
    {
        var array = new JsonArray();
        foreach (PassiveNodeView node in nodes)
        {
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

            if (node.DeviationReason.Length > 0)
            {
                item["deviation_reason"] = node.DeviationReason;
            }

            if (node.Note.Length > 0)
            {
                item["note"] = node.Note;
            }

            if (node.IntentOrigin != IntentOrigin.Unspecified)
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

    private static SkillView? FindSkill(MemoryView view, string target)
    {
        string name = (target ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return null;
        }

        foreach (SkillView skill in view.Skills)
        {
            if (string.Equals(skill.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return skill;
            }
        }

        return null;
    }

    private static bool TryFindObservedSkill(
        Pob2BuildSnapshot snapshot,
        string target,
        out IReadOnlyList<string> supports,
        out int? level)
    {
        supports = [];
        level = null;
        string name = (target ?? string.Empty).Trim();
        if (name.Length == 0 || snapshot.Skills?.Groups is null)
        {
            return false;
        }

        foreach (Pob2SkillGroup group in snapshot.Skills.Groups)
        {
            if (group is null || !group.Enabled)
            {
                continue;
            }

            Pob2GemInfo? primary = null;
            foreach (Pob2GemInfo gem in group.ActiveGems ?? [])
            {
                if (gem is not null && gem.Enabled)
                {
                    primary = gem;
                    break;
                }
            }

            if (primary is null || !string.Equals(primary.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var list = new List<string>();
            foreach (Pob2GemInfo support in group.SupportGems ?? [])
            {
                if (support is not null
                    && support.Enabled
                    && !string.IsNullOrWhiteSpace(support.Name)
                    && !list.Contains(support.Name, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(support.Name);
                }
            }

            supports = list;
            level = primary.Level > 0 ? primary.Level : null;
            return true;
        }

        return false;
    }

    private static IReadOnlyList<string> SplitSupports(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var result = new List<string>();
        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string value = part.Trim();
            if (value.Length > 0)
            {
                result.Add(value);
            }
        }

        return result;
    }

    private static int? ParsePositiveInt(string? raw)
    {
        return int.TryParse((raw ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            && value > 0
            ? value
            : null;
    }

    private void SetStatusMessage(string message)
    {
        string next = message ?? string.Empty;
        if (!string.Equals(_statusMessage, next, StringComparison.Ordinal))
        {
            _statusMessage = next;
            OnPropertyChanged(nameof(StatusText));
        }
    }

    private void NotifyCommandStates()
    {
        DetectLatestBuildCommand.NotifyCanExecuteChanged();
        ImportXmlCommand.NotifyCanExecuteChanged();
        TogglePasteCodeCommand.NotifyCanExecuteChanged();
        SubmitShareCodeCommand.NotifyCanExecuteChanged();
        CancelPasteCodeCommand.NotifyCanExecuteChanged();
        SyncNowCommand.NotifyCanExecuteChanged();
        RequestClearCommand.NotifyCanExecuteChanged();
        ConfirmClearCommand.NotifyCanExecuteChanged();
        CancelClearCommand.NotifyCanExecuteChanged();
    }

    private void OnCommandError(Exception exception)
    {
        IsSyncing = false;
        ErrorMessage = RelativeTimeFormatter.ErrorText(exception);
    }

    private static string NormalizeProfileKey(string? profileKey)
    {
        string trimmed = (profileKey ?? string.Empty).Trim();
        return trimmed.Length == 0 ? "poe2" : trimmed;
    }

    private bool IsStale(string profileKey, int generation)
    {
        return generation != _profileGeneration
            || !string.Equals(_profileKey, profileKey, StringComparison.Ordinal);
    }

    private static void AddStat(List<string> parts, string label, double? value)
    {
        if (value is not double actual || !double.IsFinite(actual) || actual <= 0)
        {
            return;
        }

        parts.Add($"{label} {FormatNumber(actual)}");
    }

    private static string FormatResists(Pob2BuildStats stats)
    {
        double? fire = PositiveOrNull(stats.FireResist);
        double? cold = PositiveOrNull(stats.ColdResist);
        double? lightning = PositiveOrNull(stats.LightningResist);
        double? chaos = PositiveOrNull(stats.ChaosResist);
        if (fire is double f && cold is double c && lightning is double l && chaos is double ch)
        {
            return $"F/C/L/Ch {FormatNumber(f)}/{FormatNumber(c)}/{FormatNumber(l)}/{FormatNumber(ch)}%";
        }

        var parts = new List<string>(4);
        AddResist(parts, "Fire", fire);
        AddResist(parts, "Cold", cold);
        AddResist(parts, "Lightning", lightning);
        AddResist(parts, "Chaos", chaos);
        return string.Join(" \u00B7 ", parts);
    }

    private static void AddResist(List<string> parts, string label, double? value)
    {
        if (value is double actual)
        {
            parts.Add($"{label} {FormatNumber(actual)}%");
        }
    }

    private static double? PositiveOrNull(double? value)
    {
        return value is double actual && double.IsFinite(actual) && actual > 0 ? actual : null;
    }

    private static double? FirstPositive(params double?[] values)
    {
        foreach (double? value in values)
        {
            if (PositiveOrNull(value) is double positive)
            {
                return positive;
            }
        }

        return null;
    }

    private static string FormatNumber(double value)
    {
        return value.ToString("#,0.#", CultureInfo.InvariantCulture);
    }

    private static string FormatDps(double value)
    {
        if (value >= 1_000_000)
        {
            return $"{(value / 1_000_000).ToString("0.#", CultureInfo.InvariantCulture)}M";
        }

        if (value >= 1_000)
        {
            return $"{(value / 1_000).ToString("0.#", CultureInfo.InvariantCulture)}k";
        }

        return value.ToString("0.#", CultureInfo.InvariantCulture);
    }

    private static string FileNameOrEmpty(string? path)
    {
        string trimmed = (path ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFileName(trimmed);
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }
    }

    private string? PickXmlFileWithDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import Path of Building 2 build",
            Filter = "Path of Building 2 builds (*.xml)|*.xml|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        string? initialDir = ResolveInitialBuildsDirectory();
        if (!string.IsNullOrWhiteSpace(initialDir))
        {
            dialog.InitialDirectory = initialDir;
        }

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
