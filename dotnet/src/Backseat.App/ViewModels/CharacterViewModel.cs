using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Poe2;

namespace Backseat.App.ViewModels;

internal static class CharacterText
{
    public static string CollapseWhitespace(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return Regex.Replace(value.Trim(), @"\s+", " ");
    }
}

public sealed class CharacterTabViewModel : ObservableObject
{
    private int _count;
    private bool _isSelected;

    public CharacterTabViewModel(string id, string label, int count)
    {
        Id = id;
        Label = label;
        _count = count;
    }

    public string Id { get; }

    public string Label { get; }

    public int Count
    {
        get => _count;
        set
        {
            if (SetProperty(ref _count, value))
            {
                OnPropertyChanged(nameof(CountText));
                OnPropertyChanged(nameof(HasCount));
                OnPropertyChanged(nameof(AutomationName));
            }
        }
    }

    public string CountText => Count > 0 ? Count.ToString(CultureInfo.InvariantCulture) : "";

    public bool HasCount => Count > 0;

    public bool IsSelected
    {
        get => _isSelected;
        internal set
        {
            if (SetProperty(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(AutomationName));
            }
        }
    }

    public string AutomationName => Count > 0 ? $"{Label}, {Count}" : Label;
}

public sealed class SupportGemChipViewModel
{
    public SupportGemChipViewModel(string name, string skillName, Action<SupportGemChipViewModel> remove)
    {
        Name = name;
        RemoveCommand = new RelayCommand(() => remove(this));
        RemoveAutomationName = $"Unlink {name} from {skillName}";
        RemoveToolTip = $"Unlink {name} from {skillName} only. Other skills stay untouched.";
    }

    public string Name { get; }

    public string RemoveAutomationName { get; }

    public string RemoveToolTip { get; }

    public ICommand RemoveCommand { get; }
}

public sealed class SkillItemViewModel : ObservableObject
{
    private readonly RelayCommand _removeCommand;
    private bool _isEditingLinks;
    private string _newSupportText = "";
    private string _newSupportReason = "";
    private string _selectedSwapSource = "";
    private string _swapReplacementText = "";
    private string _supportError = "";

    public SkillItemViewModel(
        SkillView source,
        Action<SkillView> edit,
        Action<string> remove,
        Action<SkillItemViewModel>? toggleEditLinks = null,
        Action<SkillItemViewModel, string>? removeSupport = null,
        Action<SkillItemViewModel>? addSupport = null,
        Action<SkillItemViewModel>? swapSupport = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        Skill = source;
        Name = source.Name;
        Kind = SkillFormViewModel.KindLabel(source.Kind);
        WeaponSet = source.WeaponSet;
        string levelLine = source.Level.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $" · L{source.Level.Value}")
            : "";
        string weaponSetLine = WeaponSet is 1 or 2
            ? string.Create(CultureInfo.InvariantCulture, $" · Weapon Set {WeaponSet.Value}")
            : "";
        KindMeta = Kind + levelLine + weaponSetLine;
        SupportsText = source.Supports.Count > 0 ? string.Join(" · ", source.Supports) : "No supports saved";
        string sourceLabel = SourceLabelFor(source.Source);
        string relative = RelativeTimeFormatter.FormatRelative(source.UpdatedAt, useYesterday: true);
        SourceText = relative.Length > 0 ? $"{sourceLabel}, {relative}" : sourceLabel;
        IconName = string.Equals(source.Kind, "meta", StringComparison.OrdinalIgnoreCase)
            ? "IconLayers"
            : "IconGem";
        Confidence = source.Confidence;
        IsFromPob2 = string.Equals(source.Source, BuildProvenance.SourcePob2, StringComparison.OrdinalIgnoreCase);
        IsConfirmed = source.Confidence == FactConfidence.Confirmed;
        NeedsCheck = !IsConfirmed && !IsFromPob2;
        ConfidenceLabel = IsConfirmed
            ? "Confirmed"
            : IsFromPob2
                ? "From PoB2"
                : "Needs check";
        SupportChips = [];
        foreach (string support in source.Supports)
        {
            SupportChips.Add(new SupportGemChipViewModel(support, source.Name, chip => removeSupport?.Invoke(this, chip.Name)));
        }

        SwapSourceOptions = source.Supports.ToArray();
        _selectedSwapSource = SwapSourceOptions.Count > 0 ? SwapSourceOptions[0] : "";
        EditCommand = new RelayCommand(() => edit(source));
        _removeCommand = new RelayCommand(() => remove(source.Name));
        RemoveCommand = _removeCommand;
        ToggleEditLinksCommand = new RelayCommand(
            () => toggleEditLinks?.Invoke(this),
            () => toggleEditLinks is not null);
        AddSupportCommand = new RelayCommand(
            () => addSupport?.Invoke(this),
            () => addSupport is not null);
        SwapSupportCommand = new RelayCommand(
            () => swapSupport?.Invoke(this),
            () => swapSupport is not null);
        EditAutomationName = $"Edit {source.Name}";
        RemoveAutomationName = $"Remove {source.Name}";
        EditLinksAutomationName = $"Edit links for {source.Name}";
    }

    public SkillView Skill { get; }

    public string Name { get; }

    public string Kind { get; }

    public int? WeaponSet { get; }

    public string KindMeta { get; }

    public string SupportsText { get; }

    public string SourceText { get; }

    public string IconName { get; }

    public FactConfidence Confidence { get; }

    public bool IsFromPob2 { get; }

    public bool IsConfirmed { get; }

    public bool NeedsCheck { get; }

    public string ConfidenceLabel { get; }

    public ObservableCollection<SupportGemChipViewModel> SupportChips { get; }

    public bool HasSupportChips => SupportChips.Count > 0;

    public bool HasNoSupportChips => SupportChips.Count == 0;

    public IReadOnlyList<string> SwapSourceOptions { get; }

    public bool IsEditingLinks => _isEditingLinks;

    public string EditLinksLabel => IsEditingLinks ? "Done" : "Edit links";

    public string EditLinksAutomationName { get; private set; }

    public string NewSupportText
    {
        get => _newSupportText;
        set => SetProperty(ref _newSupportText, value ?? string.Empty);
    }

    public string NewSupportReason
    {
        get => _newSupportReason;
        set => SetProperty(ref _newSupportReason, value ?? string.Empty);
    }

    public string SelectedSwapSource
    {
        get => _selectedSwapSource;
        set => SetProperty(ref _selectedSwapSource, value ?? string.Empty);
    }

    public string SwapReplacementText
    {
        get => _swapReplacementText;
        set => SetProperty(ref _swapReplacementText, value ?? string.Empty);
    }

    public string SupportError
    {
        get => _supportError;
        private set
        {
            if (SetProperty(ref _supportError, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSupportError));
            }
        }
    }

    public bool HasSupportError => _supportError.Length > 0;

    public string EditAutomationName { get; }

    public string RemoveAutomationName { get; }

    public ICommand EditCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand ToggleEditLinksCommand { get; }

    public ICommand AddSupportCommand { get; }

    public ICommand SwapSupportCommand { get; }

    internal void SetEditingLinks(bool value)
    {
        if (SetProperty(ref _isEditingLinks, value, nameof(IsEditingLinks)))
        {
            OnPropertyChanged(nameof(EditLinksLabel));
            EditLinksAutomationName = value
                ? $"Done editing {Name}"
                : $"Edit links for {Name}";
            OnPropertyChanged(nameof(EditLinksAutomationName));
        }
    }

    internal void PrepareForEditing()
    {
        if (string.IsNullOrEmpty(_selectedSwapSource) && SwapSourceOptions.Count > 0)
        {
            SelectedSwapSource = SwapSourceOptions[0];
        }

        SupportError = "";
    }

    internal void SetSupportError(string message)
    {
        SupportError = message ?? string.Empty;
    }

    public static string SourceLabelFor(string? source)
    {
        return source?.Trim().ToLowerInvariant() switch
        {
            "screenshot" => "From screenshot",
            "clipboard" => "From clipboard",
            "voice" => "From voice",
            "ui" => "Added by you",
            "import" => "Imported",
            "pob2" => "From PoB2",
            "chat" => "From chat",
            "manual" => "Added by you",
            "" => "Saved",
            null => "Saved",
            _ => "Saved",
        };
    }
}

public sealed class PassiveNodeViewModel : ObservableObject
{
    public PassiveNodeViewModel(string section, PassiveNodeView source, Action<PassiveNodeViewModel> remove)
    {
        ArgumentNullException.ThrowIfNull(source);
        Section = section;
        Name = source.Name;
        WeaponSet = source.WeaponSet;
        TypeLabel = section switch
        {
            "keystones" => "Keystone",
            "ascendancy" => "Ascendancy",
            _ => "Notable",
        };
        RemoveCommand = new RelayCommand(() => remove(this));
        RemoveAutomationName = $"Remove {source.Name}";
    }

    public string Section { get; }

    public string Name { get; }

    public int? WeaponSet { get; }

    public string TypeLabel { get; }

    public string RemoveAutomationName { get; }

    public ICommand RemoveCommand { get; }
}

public sealed class NotableGroupViewModel
{
    public NotableGroupViewModel(string key, string label, IReadOnlyList<PassiveNodeViewModel> nodes)
    {
        Key = key;
        Label = label;
        Nodes = nodes;
    }

    public string Key { get; }

    public string Label { get; }

    public IReadOnlyList<PassiveNodeViewModel> Nodes { get; }

    public string CountText => Nodes.Count > 0 ? $"· {Nodes.Count}" : "";

    public bool HasNodes => Nodes.Count > 0;

    public bool IsEmpty => !HasNodes;
}

public sealed class LoadoutEntryViewModel : ObservableObject
{
    public LoadoutEntryViewModel(LoadoutEntryView source, Action<LoadoutEntryViewModel> remove)
    {
        ArgumentNullException.ThrowIfNull(source);
        Label = source.Label;
        Value = source.Value;
        RemoveCommand = new RelayCommand(() => remove(this));
        RemoveAutomationName = $"Remove {source.Label}";
    }

    public string Label { get; }

    public string Value { get; }

    public string RemoveAutomationName { get; }

    public ICommand RemoveCommand { get; }
}

public sealed class GoalItemViewModel : ObservableObject
{
    private readonly Func<GoalItemViewModel, bool> _complete;
    private bool _isPending;

    public GoalItemViewModel(GoalView source, Func<GoalItemViewModel, bool> complete, Action<GoalItemViewModel> remove)
    {
        ArgumentNullException.ThrowIfNull(source);
        _complete = complete;
        Id = source.Id;
        Text = source.Text;
        Done = source.Done;
        CreatedAt = source.CreatedAt;
        RemoveCommand = new RelayCommand(() => remove(this));
        RemoveAutomationName = $"Remove goal: {source.Text}";
    }

    public string Id { get; }

    public string Text { get; }

    public bool Done { get; }

    public string CreatedAt { get; }

    public string RemoveAutomationName { get; }

    public ICommand RemoveCommand { get; }

    public string StatusLabel => Done ? "Done" : "Open";

    public bool IsChecked
    {
        get => Done;
        set
        {
            if (value == Done)
            {
                return;
            }

            if (!value || Done)
            {
                OnPropertyChanged();
                return;
            }

            _complete(this);
            OnPropertyChanged();
        }
    }

    public bool IsPending
    {
        get => _isPending;
        set
        {
            if (SetProperty(ref _isPending, value))
            {
                OnPropertyChanged(nameof(CanToggle));
            }
        }
    }

    public bool CanToggle => !IsPending;

    internal void OnVisualRefresh()
    {
        OnPropertyChanged(nameof(IsChecked));
        OnPropertyChanged(nameof(CanToggle));
    }
}

public sealed class NoteItemViewModel : ObservableObject
{
    public NoteItemViewModel(NoteView source, Action<NoteItemViewModel> remove)
    {
        ArgumentNullException.ThrowIfNull(source);
        Id = source.Id;
        Text = source.Text;
        CreatedAt = source.CreatedAt;
        RelativeTime = RelativeTimeFormatter.FormatRelative(source.CreatedAt, useYesterday: true);
        RemoveCommand = new RelayCommand(() => remove(this));
        RemoveAutomationName = $"Remove note: {source.Text}";
    }

    public string Id { get; }

    public string Text { get; }

    public string CreatedAt { get; }

    public string RelativeTime { get; }

    public string RemoveAutomationName { get; }

    public ICommand RemoveCommand { get; }
}

public sealed class PlayerProfileBulletViewModel : ObservableObject
{
    public PlayerProfileBulletViewModel(string text, Action<PlayerProfileBulletViewModel> remove)
    {
        Text = text;
        RemoveCommand = new RelayCommand(() => remove(this));
        RemoveAutomationName = $"Remove player profile bullet: {text}";
    }

    public string Text { get; }

    public string RemoveAutomationName { get; }

    public ICommand RemoveCommand { get; }
}

public sealed class HandoffSectionViewModel
{
    public HandoffSectionViewModel(string key, string label, IReadOnlyList<string> items, bool isWarning)
    {
        Key = key;
        Label = label;
        Items = items;
        IsWarning = isWarning;
    }

    public string Key { get; }

    public string Label { get; }

    public IReadOnlyList<string> Items { get; }

    public bool IsWarning { get; }

    public bool HasItems => Items.Count > 0;

    public bool IsEmpty => !HasItems;
}

/// <summary>
/// Character memory view state: schema-driven tabs, gear, skills, passives,
/// loadout, goals/notes, session handoff, corrupt-file recovery, and history.
/// </summary>
public sealed class CharacterViewModel : ObservableObject, IDisposable
{
    public const string RestoreActionText = "Restore last saved version";
    public const string LoadingText = "Loading character memory";

    private readonly IUiDispatcher _dispatcher;
    private readonly ToastService _toasts;
    private readonly IOrchestrator _orchestrator;
    private readonly IMemoryService? _memory;
    private readonly IDisposable _subscription;
    private readonly RelayCommand _addLoadoutCommand;
    private readonly RelayCommand _addGoalCommand;
    private readonly RelayCommand _addNoteCommand;
    private readonly RelayCommand _clearHandoffCommand;
    private readonly RelayCommand _restoreCommand;
    private readonly AsyncRelayCommand _toggleHistoryCommand;
    private readonly RelayCommand _addPlayerProfileBulletCommand;
    private readonly RelayCommand _startInterviewCommand;
    private readonly RelayCommand _undoLastPlayerProfileCommand;
    private UiSnapshot _snapshot = new();
    private IReadOnlyList<ProfileSummary> _profiles = [];
    private MemoryView? _memoryView;
    private HandoffInfo? _handoff;
    private string _profileKey = "poe2";
    private string _activeTabId = "";
    private CharacterTabViewModel? _selectedTab;
    private bool _isLoading = true;
    private bool _suppressTabSelection;
    private string _newLoadoutLabel = "";
    private string _newLoadoutValue = "";
    private string _loadoutError = "";
    private string _newGoalText = "";
    private string _newNoteText = "";
    private string _newPlayerProfileBulletText = "";
    private string _playerProfileError = "";
    private int? _lastPlayerProfileRev;
    private int _disposed;
    private long _updateSequence;
    private long _lastAppliedUpdateSequence;

    private GuidesViewModel? _guides;

    public CharacterViewModel(
        IUiDispatcher dispatcher,
        ToastService toasts,
        IOrchestrator orchestrator,
        IMemoryService? memory,
        IClipboard clipboard,
        IUiEventSource events,
        Pob2BuildViewModel? pob2Build = null,
        SoulStore? soulStore = null,
        GuidesViewModel? guidesViewModel = null,
        IClipboardWatcher? clipboardWatcher = null,
        IClipboardWriteNotifier? clipboardWriteNotifier = null,
        Action? onGearAutoCaptureStateChanged = null,
        IClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(orchestrator);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(events);
        _dispatcher = dispatcher;
        _toasts = toasts;
        _orchestrator = orchestrator;
        _memory = memory;
        Pob2Build = pob2Build;
        _guides = guidesViewModel;
        MyBuild = new MyBuildViewModel(
            dispatcher,
            toasts,
            memory,
            () => _profileKey,
            pob2Build,
            Skills,
            RefreshFromMemoryAfterExternalMutation);
        if (pob2Build is not null)
        {
            pob2Build.MemoryChanged += RefreshFromMemoryAfterExternalMutation;
        }

        if (_guides is not null)
        {
            _guides.BuildComparisonInputProvider = BuildComparisonInput;
        }

        SkillForm = new SkillFormViewModel(SubmitSkillForm, CancelSkillForm);
        SkillForm.PropertyChanged += OnSkillFormPropertyChanged;
        KeystoneForm = new PassiveFormViewModel("keystones", SubmitPassiveForm);
        NotableForm = new PassiveFormViewModel("notables", SubmitPassiveForm);
        AscendancyForm = new PassiveFormViewModel("ascendancy", SubmitPassiveForm);

        Gear = new GearViewModel(
            dispatcher,
            toasts,
            orchestrator,
            memory,
            clipboard,
            () => NavigateLiveRequested?.Invoke(),
            OnMemoryMutated,
            clipboardWatcher: clipboardWatcher,
            writeNotifier: clipboardWriteNotifier,
            onAutoCaptureStateChanged: onGearAutoCaptureStateChanged,
            clock: clock);
        Gear.SelectionChanged += slot => GearSlotSelected?.Invoke(slot);
        History = new HistoryViewModel(dispatcher, toasts, memory, () => _profileKey);
        SoulMemory = new SoulMemoryViewModel(
            memory,
            () => _profileKey,
            soulStore,
            onStartInterview: RequestPlayerProfileInterview,
            canStartInterview: () => _snapshot.State != UiState.Starting,
            onMemoryMutated: OnSoulMemoryMutated,
            dispatcher: dispatcher,
            getProfileDisplayName: () =>
            {
                ProfileSummary? profile = _profiles.FirstOrDefault(
                    item => string.Equals(item.Key, _profileKey, StringComparison.Ordinal));
                return profile?.DisplayName ?? _profileKey;
            });

        _addLoadoutCommand = new RelayCommand(() => AddLoadoutAsync());
        _addGoalCommand = new RelayCommand(() => AddGoalAsync());
        _addNoteCommand = new RelayCommand(() => AddNoteAsync());
        _clearHandoffCommand = new RelayCommand(() => ClearHandoffAsync(), () => HasHandoff);
        _restoreCommand = new RelayCommand(() => RestoreLastSavedVersionAsync());
        _toggleHistoryCommand = new AsyncRelayCommand(ToggleHistoryAsync, () => true, HandleCommandError);
        _addPlayerProfileBulletCommand = new RelayCommand(AddPlayerProfileBullet);
        _startInterviewCommand = new RelayCommand(
            RequestPlayerProfileInterview,
            () => _snapshot.State != UiState.Starting);
        _undoLastPlayerProfileCommand = new RelayCommand(
            UndoLastPlayerProfile,
            () => _memory is not null && _lastPlayerProfileRev.HasValue);

        Update(events.Snapshot);
        _subscription = events.Subscribe(OnUiEvent);
    }

    public GearViewModel Gear { get; }

    public HistoryViewModel History { get; }

    public SoulMemoryViewModel SoulMemory { get; }

    public Pob2BuildViewModel? Pob2Build { get; }

    public GuidesViewModel? Guides => _guides;

    public MyBuildViewModel MyBuild { get; }

    public BuildGuideComparisonViewModel? BuildComparison => _guides?.BuildComparison;

    public void AttachGuides(GuidesViewModel guides)
    {
        ArgumentNullException.ThrowIfNull(guides);
        if (ReferenceEquals(_guides, guides))
        {
            return;
        }

        _guides = guides;
        _guides.BuildComparisonInputProvider = BuildComparisonInput;
        _guides.RefreshBuildComparison();
        OnPropertyChanged(nameof(Guides));
        OnPropertyChanged(nameof(BuildComparison));
        if (IsGuidesTabActive)
        {
            EnsureGuidesLoaded();
        }
    }

    public SkillFormViewModel SkillForm { get; }

    public PassiveFormViewModel KeystoneForm { get; }

    public PassiveFormViewModel NotableForm { get; }

    public PassiveFormViewModel AscendancyForm { get; }

    public ObservableCollection<CharacterTabViewModel> Tabs { get; } = [];

    public ObservableCollection<SkillItemViewModel> Skills { get; } = [];

    public ObservableCollection<PassiveNodeViewModel> KeystoneNodes { get; } = [];

    public ObservableCollection<NotableGroupViewModel> NotableGroups { get; } = [];

    public ObservableCollection<PassiveNodeViewModel> AscendancyNodes { get; } = [];

    public ObservableCollection<LoadoutEntryViewModel> LoadoutEntries { get; } = [];

    public ObservableCollection<GoalItemViewModel> Goals { get; } = [];

    public ObservableCollection<NoteItemViewModel> Notes { get; } = [];

    public ObservableCollection<PlayerProfileBulletViewModel> PlayerProfileBullets { get; } = [];

    public ObservableCollection<HandoffSectionViewModel> HandoffSections { get; } = [];

    public CharacterTabViewModel? SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (_suppressTabSelection || value is null)
            {
                return;
            }

            SelectTab(value.Id);
        }
    }

    public string ActiveTabId => _activeTabId;

    public bool HasTabs => Tabs.Count > 0;

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(ShowContent));
                OnPropertyChanged(nameof(ShowPob2BuildCard));
                OnPropertyChanged(nameof(IsGearTabActive));
                OnPropertyChanged(nameof(IsMyBuildTabActive));
                OnPropertyChanged(nameof(IsSkillsTabActive));
                OnPropertyChanged(nameof(IsPassivesTabActive));
                OnPropertyChanged(nameof(IsLoadoutTabActive));
                OnPropertyChanged(nameof(IsGuidesTabActive));
            }
        }
    }

    public bool ShowContent => !IsLoading && Tabs.Count > 0;

    public bool IsGearTabActive => ShowContent && string.Equals(_activeTabId, "gear", StringComparison.Ordinal);

    public bool IsMyBuildTabActive => ShowContent && string.Equals(_activeTabId, "mybuild", StringComparison.Ordinal);

    // Legacy routes for Skills and Passives now land on the consolidated My Build tab.
    public bool IsSkillsTabActive => IsMyBuildTabActive;

    public bool IsPassivesTabActive => IsMyBuildTabActive;

    public bool IsLoadoutTabActive => ShowContent && string.Equals(_activeTabId, "loadout", StringComparison.Ordinal);

    public bool IsGuidesTabActive => ShowContent && string.Equals(_activeTabId, "guides", StringComparison.Ordinal);

    public bool HasMemory => _memoryView is not null;

    public bool IsPoe2
    {
        get
        {
            if (_memoryView is not null && !string.IsNullOrWhiteSpace(_memoryView.SchemaKey))
            {
                return string.Equals(_memoryView.SchemaKey, "poe2", StringComparison.OrdinalIgnoreCase);
            }

            return string.Equals(_profileKey, "poe2", StringComparison.OrdinalIgnoreCase)
                || string.Equals(_snapshot.ActiveProfile, "poe2", StringComparison.OrdinalIgnoreCase);
        }
    }

    // Batch K Wave 1A: Path of Building 2 card is parked; Pob2Build stays intact for dormant callers.
    private static readonly bool EnablePob2BuildCard = false;

    public bool ShowPob2BuildCard => EnablePob2BuildCard && IsPoe2 && ShowContent && Pob2Build is not null;

    public string AscendancyClass => (_memoryView?.Character.Ascendancy ?? string.Empty).Trim();

    public bool HasAscendancyClass => AscendancyClass.Length > 0;

    public bool HasNotables => NotableGroups.Any(group => group.HasNodes);

    public bool HasNotes => Notes.Count > 0;

    public bool HasGoals => Goals.Count > 0;

    public string ProfileKey => _profileKey;

    public string ProfileTitle
    {
        get
        {
            ProfileSummary? profile = _profiles.FirstOrDefault(
                    item => string.Equals(item.Key, _profileKey, StringComparison.Ordinal))
                ?? _profiles.FirstOrDefault();
            string title = profile?.DisplayName ?? "";
            if (title.Length == 0)
            {
                title = profile?.Key ?? "";
            }

            if (title.Length == 0)
            {
                title = _profileKey;
            }

            return title.Length == 0 ? "Profile" : title;
        }
    }

    public string HeaderSummary
    {
        get
        {
            string title = ProfileTitle;
            CharacterInfoView? character = _memoryView?.Character;
            if (character is null)
            {
                return title;
            }

            if (string.Equals(_memoryView!.SchemaKey, "generic", StringComparison.OrdinalIgnoreCase))
            {
                string summary = character.Summary.Trim();
                return summary.Length > 0 ? $"{title} · {summary}" : title;
            }

            string classLine = string.Join(
                ", ",
                new[] { character.CharClass.Trim(), character.Ascendancy.Trim() }
                    .Where(part => part.Length > 0));
            string levelLine = character.Level.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"Lv {character.Level.Value}")
                : "";
            string detail = string.Join(
                " · ",
                new[] { classLine, levelLine }.Where(part => part.Length > 0));
            return detail.Length > 0 ? $"{title} · {detail}" : title;
        }
    }

    public bool HasLoadError => _memoryView?.LoadError is not null;

    public string LoadErrorTitle
    {
        get
        {
            UiErrorInfo? error = _memoryView?.LoadError;
            if (error is not null && !string.IsNullOrWhiteSpace(error.Title))
            {
                return error.Title;
            }

            return "Character memory could not be read";
        }
    }

    public string LoadErrorMessage => _memoryView?.LoadError?.Message ?? "";

    public string LoadErrorHint => _memoryView?.LoadError?.Hint ?? "";

    public bool IsHistoryOpen => History.IsOpen;

    public string SkillsMeta => Skills.Count > 0 ? $"{Skills.Count} saved" : "";

    public bool ShowSkillsEmpty => Skills.Count == 0 && !SkillForm.IsOpen;

    public int TotalPassiveCount => KeystoneNodes.Count
        + NotableGroups.Sum(group => group.Nodes.Count)
        + AscendancyNodes.Count;

    public bool ShowPassivesIntro => TotalPassiveCount == 0;

    public string PassivesUpdatedText
    {
        get
        {
            string updatedAt = _memoryView?.Passives?.UpdatedAt ?? "";
            if (string.IsNullOrWhiteSpace(updatedAt))
            {
                return "";
            }

            string relative = RelativeTimeFormatter.FormatRelative(updatedAt, useYesterday: true);
            return relative.Length > 0 ? $"Updated {relative}" : "";
        }
    }

    public string KeystonesMeta => KeystoneNodes.Count > 0
        ? KeystoneNodes.Count.ToString(CultureInfo.InvariantCulture)
        : "";

    public string NotablesMeta => NotableGroups.Sum(group => group.Nodes.Count) > 0
        ? NotableGroups.Sum(group => group.Nodes.Count).ToString(CultureInfo.InvariantCulture)
        : "";

    public string AscendancyMeta => AscendancyNodes.Count > 0
        ? AscendancyNodes.Count.ToString(CultureInfo.InvariantCulture)
        : "";

    public bool KeystonesEmpty => KeystoneNodes.Count == 0;

    public bool AscendancyEmpty => AscendancyNodes.Count == 0;

    public string LoadoutMeta => LoadoutEntries.Count > 0
        ? LoadoutEntries.Count.ToString(CultureInfo.InvariantCulture)
        : "";

    public bool ShowLoadoutEmpty => LoadoutEntries.Count == 0;

    public string NewLoadoutLabel
    {
        get => _newLoadoutLabel;
        set
        {
            if (SetProperty(ref _newLoadoutLabel, value ?? string.Empty) && _loadoutError.Length > 0)
            {
                LoadoutError = "";
            }
        }
    }

    public string NewLoadoutValue
    {
        get => _newLoadoutValue;
        set
        {
            if (SetProperty(ref _newLoadoutValue, value ?? string.Empty) && _loadoutError.Length > 0)
            {
                LoadoutError = "";
            }
        }
    }

    public string LoadoutError
    {
        get => _loadoutError;
        private set
        {
            if (SetProperty(ref _loadoutError, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasLoadoutError));
            }
        }
    }

    public bool HasLoadoutError => _loadoutError.Length > 0;

    public string GoalsMeta
    {
        get
        {
            if (Goals.Count == 0)
            {
                return "";
            }

            int open = Goals.Count(goal => !goal.Done);
            return string.Create(CultureInfo.InvariantCulture, $"{open} open of {Goals.Count}");
        }
    }

    public bool ShowGoalsEmpty => Goals.Count == 0;

    public string NewGoalText
    {
        get => _newGoalText;
        set => SetProperty(ref _newGoalText, value ?? string.Empty);
    }

    public string NotesMeta => Notes.Count > 0
        ? Notes.Count.ToString(CultureInfo.InvariantCulture)
        : "";

    public bool ShowNotesEmpty => Notes.Count == 0;

    public string NewNoteText
    {
        get => _newNoteText;
        set => SetProperty(ref _newNoteText, value ?? string.Empty);
    }

    public bool HasPlayerProfileBullets => PlayerProfileBullets.Count > 0;

    public bool ShowPlayerProfileEmpty => PlayerProfileBullets.Count == 0;

    public string PlayerProfileActionLabel =>
        PlayerProfileBullets.Count > 0 ? "Re-run interview" : "Personalize profile";

    public string PlayerProfileCounterText
    {
        get
        {
            int count = PlayerProfileBullets.Count;
            int chars = 0;
            foreach (PlayerProfileBulletViewModel bullet in PlayerProfileBullets)
            {
                chars += bullet.Text.Length;
            }

            return string.Create(
                CultureInfo.InvariantCulture,
                $"{count} / {PlayerProfileSection.MaxBullets} \u00b7 {chars} / {PlayerProfileSection.MaxTotalChars} chars");
        }
    }

    public bool ShowPlayerProfileUndo => _lastPlayerProfileRev.HasValue;

    public string NewPlayerProfileBulletText
    {
        get => _newPlayerProfileBulletText;
        set
        {
            string next = value ?? string.Empty;
            if (!SetProperty(ref _newPlayerProfileBulletText, next))
            {
                return;
            }

            if (_playerProfileError.Length > 0)
            {
                PlayerProfileError = string.Empty;
            }
        }
    }

    public string PlayerProfileError
    {
        get => _playerProfileError;
        private set
        {
            if (SetProperty(ref _playerProfileError, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasPlayerProfileError));
            }
        }
    }

    public bool HasPlayerProfileError => _playerProfileError.Length > 0;

    public bool HasHandoff => _handoff is not null;

    public bool IsHandoffEmpty => _handoff is null;

    public bool HandoffStale => _handoff?.Stale == true;

    public string HandoffSubtitle => "Carries the live conversation into your next chat";

    public string HandoffEmptyText => "No handoff yet. Compact the chat to create one.";

    public string HandoffMetaText
    {
        get
        {
            if (_handoff is null)
            {
                return "";
            }

            string created = RelativeTimeFormatter.FormatTimestamp(_handoff.CreatedAt);
            int turns = _handoff.TurnsSummarized;
            string turnSuffix = turns > 0
                ? string.Create(CultureInfo.InvariantCulture, $" · after {turns} turn{(turns == 1 ? "" : "s")}")
                : "";
            return $"Created {created}{turnSuffix} · {ReasonLabel(_handoff.Reason)}";
        }
    }

    public string HandoffFooter => HandoffStale
        ? "Older than the handoff limit, so new chats start without it. Compact again to refresh it."
        : "Added to the start of your next chat so Backseat picks up where you left off.";

    public ICommand ToggleHistoryCommand => _toggleHistoryCommand;

    public ICommand RestoreLastSavedVersionCommand => _restoreCommand;

    public ICommand ClearHandoffCommand => _clearHandoffCommand;

    public ICommand AddLoadoutCommand => _addLoadoutCommand;

    public ICommand AddGoalCommand => _addGoalCommand;

    public ICommand AddNoteCommand => _addNoteCommand;

    public ICommand AddPlayerProfileBulletCommand => _addPlayerProfileBulletCommand;

    public ICommand StartInterviewCommand => _startInterviewCommand;

    public ICommand UndoLastPlayerProfileCommand => _undoLastPlayerProfileCommand;

    public event Action<string>? FocusRequested;

    public event Action? NavigateLiveRequested;

    public event Action<string?>? GearSlotSelected;

    public event Action? InterviewRequested;

    public bool SelectTab(string tab)
    {
        string id = NormalizeTabId(tab);
        if (id.Length == 0)
        {
            return false;
        }

        CharacterTabViewModel? match = Tabs.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
        if (match is null)
        {
            return false;
        }

        if (!string.Equals(_activeTabId, id, StringComparison.Ordinal))
        {
            _activeTabId = id;
            SkillForm.Close();
        }

        foreach (CharacterTabViewModel item in Tabs)
        {
            item.IsSelected = ReferenceEquals(item, match);
        }

        _selectedTab = match;
        OnPropertyChanged(nameof(SelectedTab));
        OnPropertyChanged(nameof(ActiveTabId));
        NotifyTabFlags();
        OnPropertyChanged(nameof(ShowSkillsEmpty));
        if (string.Equals(id, "guides", StringComparison.Ordinal))
        {
            EnsureGuidesLoaded();
        }

        return true;
    }

    private void EnsureGuidesLoaded()
    {
        if (_guides is null)
        {
            return;
        }

        Task task = _guides.EnsureLoadedAsync();
        if (task.IsFaulted)
        {
            HandleCommandError(task.Exception!.GetBaseException());
        }
        else if (!task.IsCompleted)
        {
            _ = task.ContinueWith(
                t =>
                {
                    if (t.Exception is not null)
                    {
                        HandleCommandError(t.Exception.GetBaseException());
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }
    }

    public bool SelectGearSlot(string slot)
    {
        if (!Tabs.Any(item => string.Equals(item.Id, "gear", StringComparison.Ordinal)))
        {
            return false;
        }

        if (!Gear.HasSlot(slot))
        {
            return false;
        }

        SelectTab("gear");
        return Gear.SelectSlot(slot);
    }

    public bool HandleEscape()
    {
        if (SoulMemory.HandleEscape())
        {
            return true;
        }

        return History.HandleEscape();
    }

    public void UpdateGearSlots(IReadOnlyList<GearSlotInfo> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                ApplyGearSlots(slots);
            });
            return;
        }

        ApplyGearSlots(slots);
    }

    private void ApplyGearSlots(IReadOnlyList<GearSlotInfo> slots)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (slots.Count == 0)
        {
            try
            {
                slots = _orchestrator.GetGearSlots() ?? [];
            }
            catch (Exception)
            {
                slots = [];
            }
        }

        Gear.UpdateSlots(slots);
    }

    public void Update(UiSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        long sequence = Interlocked.Increment(ref _updateSequence);
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyUpdate(snapshot, sequence));
            return;
        }

        ApplyUpdate(snapshot, sequence);
    }

    private void ApplyUpdate(UiSnapshot snapshot, long sequence)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (sequence < Volatile.Read(ref _lastAppliedUpdateSequence))
        {
            return;
        }

        Volatile.Write(ref _lastAppliedUpdateSequence, sequence);
        string previousProfileKey = _profileKey;
        _snapshot = snapshot;
        _profiles = snapshot.Profiles;
        MemoryView? memory = snapshot.Memory;
        _memoryView = memory;
        if (memory is not null)
        {
            _profileKey = string.IsNullOrWhiteSpace(memory.Profile) ? snapshot.ActiveProfile : memory.Profile;
        }
        else
        {
            _profileKey = snapshot.ActiveProfile;
        }

        if (!string.Equals(previousProfileKey, _profileKey, StringComparison.Ordinal))
        {
            _newPlayerProfileBulletText = string.Empty;
            _playerProfileError = string.Empty;
            _lastPlayerProfileRev = null;
            MyBuild.OnProfileChanged();
            OnPropertyChanged(nameof(NewPlayerProfileBulletText));
            OnPropertyChanged(nameof(PlayerProfileError));
            OnPropertyChanged(nameof(HasPlayerProfileError));
            OnPropertyChanged(nameof(ShowPlayerProfileUndo));
        }

        IReadOnlyList<GearSlotInfo> slots = snapshot.GearSlots;
        if (slots.Count == 0)
        {
            try
            {
                slots = _orchestrator.GetGearSlots() ?? [];
            }
            catch (Exception)
            {
                slots = [];
            }
        }

        bool nextIsPoe2 = memory is not null && !string.IsNullOrWhiteSpace(memory.SchemaKey)
            ? string.Equals(memory.SchemaKey, "poe2", StringComparison.OrdinalIgnoreCase)
            : string.Equals(_profileKey, "poe2", StringComparison.OrdinalIgnoreCase);
        Gear.SetProfileContext(_profileKey, nextIsPoe2);
        Gear.UpdateSlots(slots);
        ApplyHandoff(snapshot.Handoff);

        if (memory is null)
        {
            ClearMemoryCollections();
            bool loading = snapshot.State == UiState.Starting;
            IsLoading = loading;
            SyncTabs(loading ? [] : BuildTabsWithoutMemory());
            SoulMemory.ApplyMemoryView(new MemoryView { Profile = _profileKey });
        }
        else
        {
            IsLoading = false;
            SyncMemoryCollections(memory);
            SyncTabs(BuildTabs(memory));
            SoulMemory.ApplyMemoryView(memory);
        }

        SyncPob2Build(snapshot);
        MyBuild.ApplyPob2Context(snapshot.ClientLog.Level, snapshot.Pob2Build);
        _guides?.RefreshBuildComparison();
        NotifyAll();
        _startInterviewCommand.NotifyCanExecuteChanged();
        SoulMemory.NotifyInterviewAvailabilityChanged();
        _undoLastPlayerProfileCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        SkillForm.PropertyChanged -= OnSkillFormPropertyChanged;
        if (Pob2Build is not null)
        {
            Pob2Build.MemoryChanged -= RefreshFromMemoryAfterExternalMutation;
        }

        MyBuild.Dispose();
        _subscription.Dispose();
        Gear.Dispose();
        SoulMemory.Dispose();
        GC.SuppressFinalize(this);
    }

    private void RefreshFromMemoryAfterExternalMutation()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                RefreshFromMemoryAfterExternalMutation();
            });
            return;
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (_memory is not null)
        {
            try
            {
                MemoryView view = _memory.View(_profileKey);
                bool usable = string.Equals(view.Profile, _profileKey, StringComparison.Ordinal)
                    && (view.Rev > 0
                        || view.MemoryFiles.Count > 0
                        || view.MemoryFacts.Count > 0
                        || view.Sections.Count > 0);
                if (usable)
                {
                    _memoryView = view;
                    _snapshot = _snapshot with { Memory = view };
                    Update(_snapshot);
                }
            }
            catch (Exception)
            {
                // Keep current UI state; the next snapshot event will refresh it.
            }
        }

        OnMemoryMutated();
        _guides?.RefreshBuildComparison();
    }

    private BuildComparisonInput? BuildComparisonInput()
    {
        if (_memoryView is null || !IsPoe2)
        {
            return null;
        }

        PassivesView passives = _memoryView.Passives ?? new PassivesView();
        return new BuildComparisonInput
        {
            Skills = _memoryView.Skills,
            Keystones = passives.Keystones,
            Notables = passives.Notables,
            Ascendancy = passives.Ascendancy,
            Deviations = _memoryView.Deviations,
        };
    }

    private void RequestPlayerProfileInterview()
    {
        if (_snapshot.State != UiState.Starting)
        {
            InterviewRequested?.Invoke();
        }
    }

    private void OnSoulMemoryMutated()
    {
        if (_memory is not null)
        {
            try
            {
                MemoryView view = _memory.View(_profileKey);
                bool usable = string.Equals(view.Profile, _profileKey, StringComparison.Ordinal)
                    && (view.Rev > 0
                        || view.MemoryFiles.Count > 0
                        || view.MemoryFacts.Count > 0
                        || view.Sections.Count > 0);
                if (usable)
                {
                    _memoryView = view;
                    _snapshot = _snapshot with { Memory = view };
                    Update(_snapshot);
                }
            }
            catch (Exception)
            {
                // Keep the locally updated Soul and Memory state; the next snapshot event will refresh it.
            }
        }

        OnMemoryMutated();
    }

    private Task ToggleHistoryAsync()
    {
        if (History.IsOpen)
        {
            History.Close();
            return Task.CompletedTask;
        }

        return History.OpenAsync();
    }

    private Task RestoreLastSavedVersionAsync()
    {
        if (_memory is null)
        {
            _toasts.ShowError("Could not restore character memory: Character memory is unavailable");
            return Task.CompletedTask;
        }

        try
        {
            ApplyResult result = _memory.Undo(_profileKey, rev: null, MemoryOrigin.Ui);
            string summary = string.IsNullOrWhiteSpace(result.Summary)
                ? "Restored last saved version"
                : result.Summary;
            _toasts.ShowSuccess(summary);
            OnMemoryMutated();
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not restore character memory: {RelativeTimeFormatter.ErrorText(ex)}");
        }

        return Task.CompletedTask;
    }

    private Task ClearHandoffAsync()
    {
        if (_memory is null)
        {
            _toasts.ShowError("Clearing the handoff is unavailable");
            return Task.CompletedTask;
        }

        try
        {
            _memory.ClearHandoff(_profileKey, MemoryOrigin.Ui);
            _toasts.ShowSuccess("Cleared session handoff");
            OnMemoryMutated();
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not clear handoff: {RelativeTimeFormatter.ErrorText(ex)}");
        }

        return Task.CompletedTask;
    }

    private Task AddLoadoutAsync()
    {
        string label = CharacterText.CollapseWhitespace(NewLoadoutLabel);
        string value = CharacterText.CollapseWhitespace(NewLoadoutValue);
        if (label.Length == 0 || value.Length == 0)
        {
            LoadoutError = "Add both a label and what you use";
            RaiseFocus(label.Length == 0 ? "loadout-label" : "loadout-value");
            return Task.CompletedTask;
        }

        LoadoutError = "";
        var entry = new JsonObject
        {
            ["label"] = label,
            ["value"] = value,
        };
        var op = new JsonObject
        {
            ["op"] = "loadout.upsert",
            ["entries"] = new JsonArray(entry),
        };
        if (ApplyOps([op], $"Saved {label}"))
        {
            NewLoadoutLabel = "";
            NewLoadoutValue = "";
        }

        return Task.CompletedTask;
    }

    private Task AddGoalAsync()
    {
        string text = CharacterText.CollapseWhitespace(NewGoalText);
        if (text.Length == 0)
        {
            RaiseFocus("goal-text");
            return Task.CompletedTask;
        }

        var op = new JsonObject
        {
            ["op"] = "goals.add",
            ["text"] = text,
        };
        if (ApplyOps([op], "Added goal"))
        {
            NewGoalText = "";
        }

        return Task.CompletedTask;
    }

    private void AddPlayerProfileBullet()
    {
        string draft = CharacterText.CollapseWhitespace(NewPlayerProfileBulletText);
        if (draft.Length == 0)
        {
            RaiseFocus("profile-bullet-text");
            return;
        }

        var candidate = new List<string>(PlayerProfileBullets.Count + 1);
        foreach (PlayerProfileBulletViewModel bullet in PlayerProfileBullets)
        {
            candidate.Add(bullet.Text);
        }

        candidate.Add(draft);

        IReadOnlyList<string> normalized;
        try
        {
            normalized = PlayerProfileSection.ValidateBullets(candidate);
        }
        catch (MemoryOpError ex)
        {
            PlayerProfileError = ex.Message;
            return;
        }

        if (SetPlayerProfile(normalized, "Saved player profile"))
        {
            _newPlayerProfileBulletText = string.Empty;
            PlayerProfileError = string.Empty;
            OnPropertyChanged(nameof(NewPlayerProfileBulletText));
        }
    }

    private void RemovePlayerProfileBullet(PlayerProfileBulletViewModel bullet)
    {
        var next = new List<string>(Math.Max(0, PlayerProfileBullets.Count - 1));
        foreach (PlayerProfileBulletViewModel item in PlayerProfileBullets)
        {
            if (!ReferenceEquals(item, bullet))
            {
                next.Add(item.Text);
            }
        }

        PlayerProfileError = string.Empty;
        SetPlayerProfile(
            next,
            next.Count == 0 ? "Cleared player profile" : "Saved player profile");
    }

    private bool SetPlayerProfile(IReadOnlyList<string> bullets, string fallbackSummary)
    {
        if (_memory is null)
        {
            _toasts.ShowError("Character memory updates are unavailable");
            return false;
        }

        try
        {
            ApplyResult result = _memory.SetPlayerProfile(_profileKey, bullets, MemoryOrigin.Ui);
            string summary = string.IsNullOrWhiteSpace(result.Summary) ? fallbackSummary : result.Summary;
            _toasts.ShowSuccess(summary);
            ChangeSummary? change = result.Changes.LastOrDefault(
                item => item.Kind == ChangeKind.PlayerProfile);
            if (change is not null)
            {
                _lastPlayerProfileRev = change.Undoable && change.Undoes is null
                    ? change.Rev
                    : null;
            }
            else if (!result.NoOp && result.Rev > 0)
            {
                _lastPlayerProfileRev = result.Rev;
            }

            ApplyLocalPlayerProfile(bullets);
            OnMemoryMutated();
            return true;
        }
        catch (MemoryOpError ex)
        {
            PlayerProfileError = ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            _toasts.ShowError(
                $"Could not update player profile: {RelativeTimeFormatter.ErrorText(ex)}");
            return false;
        }
    }

    private void ApplyLocalPlayerProfile(IReadOnlyList<string> bullets)
    {
        MemoryView current = _memoryView ?? new MemoryView { Profile = _profileKey };
        _memoryView = current with { PlayerProfile = [.. bullets] };
        _snapshot = _snapshot with { Memory = _memoryView };
        Update(_snapshot);
    }

    private void UndoLastPlayerProfile()
    {
        if (_memory is null || _lastPlayerProfileRev is not int rev)
        {
            return;
        }

        try
        {
            ApplyResult result = _memory.Undo(_profileKey, rev, MemoryOrigin.Ui);
            _lastPlayerProfileRev = null;
            string summary = string.IsNullOrWhiteSpace(result.Summary)
                ? "Undid player profile change"
                : result.Summary;
            _toasts.ShowSuccess(summary);
            OnMemoryMutated();
            OnPropertyChanged(nameof(ShowPlayerProfileUndo));
            _undoLastPlayerProfileCommand.NotifyCanExecuteChanged();
        }
        catch (Exception ex)
        {
            _toasts.ShowError(
                $"Could not undo player profile change: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    private Task AddNoteAsync()
    {
        string text = CharacterText.CollapseWhitespace(NewNoteText);
        if (text.Length == 0)
        {
            RaiseFocus("note-text");
            return Task.CompletedTask;
        }

        var op = new JsonObject
        {
            ["op"] = "notes.add",
            ["text"] = text,
        };
        if (ApplyOps([op], "Added note"))
        {
            NewNoteText = "";
        }

        return Task.CompletedTask;
    }

    private void CancelSkillForm()
    {
        SkillForm.Close();
    }

    private void SubmitSkillForm()
    {
        if (!SkillForm.TryValidate(
                out string name,
                out string kind,
                out int? level,
                out IReadOnlyList<string> supports,
                out string error,
                out string focusField))
        {
            _toasts.ShowError(error);
            RaiseFocus(focusField);
            return;
        }

        var skill = new JsonObject
        {
            ["name"] = name,
            ["kind"] = kind,
        };
        if (level.HasValue)
        {
            skill["level"] = JsonValue.Create(level.Value);
        }

        skill["supports"] = StringArray(supports);
        var ops = new List<JsonObject>
        {
            new()
            {
                ["op"] = "skills.upsert",
                ["skills"] = new JsonArray(skill),
            },
        };
        if (SkillForm.IsEditing
            && SkillForm.OriginalName.Length > 0
            && !string.Equals(SkillForm.OriginalName, name, StringComparison.OrdinalIgnoreCase))
        {
            ops.Add(new JsonObject
            {
                ["op"] = "skills.remove",
                ["names"] = StringArray([SkillForm.OriginalName]),
            });
        }

        string fallback = SkillForm.IsEditing ? $"Saved {name}" : $"Added {name}";
        if (ApplyOps(ops, fallback))
        {
            SkillForm.Close();
            OnPropertyChanged(nameof(ShowSkillsEmpty));
        }
    }

    private void SubmitPassiveForm(PassiveFormViewModel form)
    {
        if (!form.TryTakeName(out string name))
        {
            RaiseFocus(form.FocusField);
            return;
        }

        var op = new JsonObject { ["op"] = "passives.add" };
        op["confidence"] = BuildProvenance.WireConfirmed;
        op["source"] = "manual";
        if (string.Equals(form.Section, "notables", StringComparison.Ordinal))
        {
            var node = new JsonObject { ["name"] = name };
            node["weapon_set"] = form.WeaponSet.HasValue
                ? JsonValue.Create(form.WeaponSet.Value)
                : null;
            op["notables"] = new JsonArray(node);
        }
        else
        {
            op[form.Section] = StringArray([name]);
        }

        if (ApplyOps([op], $"Added {name}"))
        {
            form.Reset();
        }
    }

    private bool RemoveSkill(string name)
    {
        var op = new JsonObject
        {
            ["op"] = "skills.remove",
            ["names"] = StringArray([name]),
        };
        return ApplyOps([op], $"Removed {name}");
    }

    private bool RemovePassive(PassiveNodeViewModel node)
    {
        var op = new JsonObject
        {
            ["op"] = "passives.remove",
            [node.Section] = StringArray([node.Name]),
            ["confidence"] = BuildProvenance.WireConfirmed,
            ["source"] = "manual",
        };
        return ApplyOps([op], $"Removed {node.Name}");
    }

    private bool RemoveLoadout(LoadoutEntryViewModel entry)
    {
        var op = new JsonObject
        {
            ["op"] = "loadout.remove",
            ["labels"] = StringArray([entry.Label]),
        };
        return ApplyOps([op], $"Removed {entry.Label}");
    }

    private bool RemoveGoal(GoalItemViewModel goal)
    {
        var op = new JsonObject
        {
            ["op"] = "goals.remove",
            ["id"] = goal.Id,
        };
        return ApplyOps([op], $"Removed goal: {goal.Text}");
    }

    private bool CompleteGoal(GoalItemViewModel goal)
    {
        if (goal.Done || goal.IsPending)
        {
            return false;
        }

        goal.IsPending = true;
        try
        {
            var op = new JsonObject
            {
                ["op"] = "goals.done",
                ["id"] = goal.Id,
            };
            return ApplyOps([op], "Completed goal");
        }
        finally
        {
            goal.IsPending = false;
            goal.OnVisualRefresh();
        }
    }

    private bool RemoveNote(NoteItemViewModel note)
    {
        var op = new JsonObject
        {
            ["op"] = "notes.remove",
            ["id"] = note.Id,
        };
        return ApplyOps([op], "Removed note");
    }

    private bool ApplyOps(IReadOnlyList<JsonObject> ops, string fallbackSummary)
    {
        if (_memory is null)
        {
            _toasts.ShowError("Character memory updates are unavailable");
            return false;
        }

        try
        {
            ApplyResult result = _memory.Apply(
                _profileKey,
                new OpsRequest { Ops = ops },
                MemoryOrigin.Ui);
            string summary = string.IsNullOrWhiteSpace(result.Summary) ? fallbackSummary : result.Summary;
            _toasts.ShowSuccess(summary);
            OnMemoryMutated();
            return true;
        }
        catch (Exception ex)
        {
            _toasts.ShowError($"Could not update character memory: {RelativeTimeFormatter.ErrorText(ex)}");
            return false;
        }
    }

    private void OnMemoryMutated()
    {
        _ = History.ReloadIfOpenAsync();
    }

    private void OnUiEvent(UiEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        long sequence = Interlocked.Increment(ref _updateSequence);
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                ApplyUiEvent(evt, sequence);
            });
            return;
        }

        ApplyUiEvent(evt, sequence);
    }

    private void ApplyUiEvent(UiEvent evt, long sequence)
    {
        if (Volatile.Read(ref _disposed) != 0
            || sequence < Volatile.Read(ref _lastAppliedUpdateSequence))
        {
            return;
        }

        switch (evt)
        {
            case UiSnapshotEvent snapshotEvent:
                ApplyUpdate(snapshotEvent.Snapshot, sequence);
                break;
            case UiGearUpdatedEvent gearEvent:
                _snapshot = _snapshot with { GearSlots = gearEvent.Slots };
                ApplyUpdate(_snapshot, sequence);
                break;
            case UiMemoryUpdatedEvent memoryEvent:
                _snapshot = _snapshot with
                {
                    Memory = memoryEvent.Memory,
                    Handoff = memoryEvent.HandoffProvided ? memoryEvent.Handoff : _snapshot.Handoff,
                };
                MemoryChangeInfo? profileChange = memoryEvent.Changes is null
                    ? null
                    : memoryEvent.Changes.LastOrDefault(change => change.Kind == ChangeKind.PlayerProfile);
                if (profileChange is not null)
                {
                    _lastPlayerProfileRev = profileChange.Undoable
                        && profileChange.Undoes is null
                        && !profileChange.Undone
                        ? profileChange.Rev
                        : null;
                }

                ApplyUpdate(_snapshot, sequence);
                break;
            case UiCompactionEvent compactionEvent:
                if (compactionEvent.Handoff is not null)
                {
                    _snapshot = _snapshot with { Handoff = compactionEvent.Handoff };
                    ApplyUpdate(_snapshot, sequence);
                }

                break;
            case UiPob2BuildEvent pob2Event:
                _snapshot = _snapshot with { Pob2Build = pob2Event.Build };
                if (Pob2Build is not null
                    && (pob2Event.Build is null || IsBuildForActiveProfile(pob2Event.Build)))
                {
                    Pob2Build.UpdateSummary(pob2Event.Build);
                }

                Volatile.Write(ref _lastAppliedUpdateSequence, sequence);
                break;
            case UiProfileChangedEvent profileEvent:
                bool profileChanged = !string.Equals(profileEvent.ActiveKey, _profileKey, StringComparison.Ordinal);
                _snapshot = _snapshot with
                {
                    ActiveProfile = profileEvent.ActiveKey,
                    Profiles = profileEvent.Profiles,
                };
                if (profileChanged)
                {
                    _snapshot = _snapshot with { Memory = null, Handoff = null, GearSlots = [], Pob2Build = null };
                    _newPlayerProfileBulletText = string.Empty;
                    _playerProfileError = string.Empty;
                    _lastPlayerProfileRev = null;
                    OnPropertyChanged(nameof(NewPlayerProfileBulletText));
                    OnPropertyChanged(nameof(PlayerProfileError));
                    OnPropertyChanged(nameof(HasPlayerProfileError));
                    OnPropertyChanged(nameof(ShowPlayerProfileUndo));
                }

                ApplyUpdate(_snapshot, sequence);
                if (History.IsOpen)
                {
                    _ = History.ReloadAsync();
                }

                break;
            default:
                break;
        }
    }

    private void SyncPob2Build(UiSnapshot snapshot)
    {
        if (Pob2Build is null)
        {
            return;
        }

        Pob2Build.SetProfile(_profileKey);
        if (snapshot.Pob2Build is { } build && IsBuildForActiveProfile(build))
        {
            Pob2Build.UpdateSummary(build);
        }
    }

    private bool IsBuildForActiveProfile(Pob2BuildSummary build)
    {
        return string.IsNullOrWhiteSpace(build.ProfileKey)
            || string.Equals(build.ProfileKey, _profileKey, StringComparison.OrdinalIgnoreCase);
    }

    private void SyncMemoryCollections(MemoryView memory)
    {
        Skills.Clear();
        foreach (SkillView skill in memory.Skills)
        {
            Skills.Add(new SkillItemViewModel(
                skill,
                SkillForm.OpenEdit,
                name => RemoveSkill(name),
                MyBuild.ToggleSkillLinks,
                MyBuild.RemoveSupport,
                MyBuild.AddSupport,
                MyBuild.SwapSupport));
        }

        PassivesView passives = memory.Passives ?? new PassivesView();
        KeystoneNodes.Clear();
        foreach (PassiveNodeView node in passives.Keystones)
        {
            KeystoneNodes.Add(new PassiveNodeViewModel("keystones", node, item => RemovePassive(item)));
        }

        AscendancyNodes.Clear();
        foreach (PassiveNodeView node in passives.Ascendancy)
        {
            AscendancyNodes.Add(new PassiveNodeViewModel("ascendancy", node, item => RemovePassive(item)));
        }

        NotableGroups.Clear();
        NotableGroups.Add(new NotableGroupViewModel(
            "general",
            "General",
            BuildNotableNodes("notables", passives.Notables, weaponSet: null)));
        NotableGroups.Add(new NotableGroupViewModel(
            "weapon_set_1",
            "Weapon Set 1",
            BuildNotableNodes("notables", passives.Notables, weaponSet: 1)));
        NotableGroups.Add(new NotableGroupViewModel(
            "weapon_set_2",
            "Weapon Set 2",
            BuildNotableNodes("notables", passives.Notables, weaponSet: 2)));

        LoadoutEntries.Clear();
        foreach (LoadoutEntryView entry in memory.Loadout)
        {
            LoadoutEntries.Add(new LoadoutEntryViewModel(entry, item => RemoveLoadout(item)));
        }

        Goals.Clear();
        foreach (GoalView goal in memory.Goals)
        {
            Goals.Add(new GoalItemViewModel(goal, CompleteGoal, item => RemoveGoal(item)));
        }

        Notes.Clear();
        foreach (NoteView note in memory.Notes)
        {
            Notes.Add(new NoteItemViewModel(note, item => RemoveNote(item)));
        }

        PlayerProfileBullets.Clear();
        foreach (string bullet in memory.PlayerProfile ?? [])
        {
            PlayerProfileBullets.Add(new PlayerProfileBulletViewModel(bullet, RemovePlayerProfileBullet));
        }

        MyBuild.ApplyMemoryView(memory);
    }

    private IReadOnlyList<PassiveNodeViewModel> BuildNotableNodes(
        string section,
        IReadOnlyList<PassiveNodeView> nodes,
        int? weaponSet)
    {
        var result = new List<PassiveNodeViewModel>();
        foreach (PassiveNodeView node in nodes)
        {
            if (node.WeaponSet == weaponSet)
            {
                result.Add(new PassiveNodeViewModel(section, node, item => RemovePassive(item)));
            }
        }

        return result;
    }

    private void ClearMemoryCollections()
    {
        _memoryView = null;
        Skills.Clear();
        KeystoneNodes.Clear();
        NotableGroups.Clear();
        AscendancyNodes.Clear();
        LoadoutEntries.Clear();
        Goals.Clear();
        Notes.Clear();
        PlayerProfileBullets.Clear();
        MyBuild.OnMemoryCleared();
    }

    private void ApplyHandoff(HandoffInfo? handoff)
    {
        _handoff = handoff;
        HandoffSections.Clear();
        HandoffSections.Add(new HandoffSectionViewModel(
            "current_goal",
            "Current Goal",
            handoff?.CurrentGoal ?? [],
            isWarning: false));
        HandoffSections.Add(new HandoffSectionViewModel(
            "recent_decisions",
            "Recent Decisions",
            handoff?.RecentDecisions ?? [],
            isWarning: false));
        HandoffSections.Add(new HandoffSectionViewModel(
            "open_questions",
            "Open Questions",
            handoff?.OpenQuestions ?? [],
            isWarning: false));
        HandoffSections.Add(new HandoffSectionViewModel(
            "active_warnings",
            "Active Warnings",
            handoff?.ActiveWarnings ?? [],
            isWarning: true));
        _clearHandoffCommand.NotifyCanExecuteChanged();
    }

    private void SyncTabs(IReadOnlyList<(string Id, string Label, int Count)> definitions)
    {
        bool structureChanged = Tabs.Count != definitions.Count;
        if (!structureChanged)
        {
            for (int index = 0; index < definitions.Count; index++)
            {
                if (!string.Equals(Tabs[index].Id, definitions[index].Id, StringComparison.Ordinal))
                {
                    structureChanged = true;
                    break;
                }
            }
        }

        if (structureChanged)
        {
            _suppressTabSelection = true;
            try
            {
                Tabs.Clear();
                foreach ((string id, string label, int count) in definitions)
                {
                    Tabs.Add(new CharacterTabViewModel(id, label, count));
                }
            }
            finally
            {
                _suppressTabSelection = false;
            }
        }
        else
        {
            for (int index = 0; index < definitions.Count; index++)
            {
                Tabs[index].Count = definitions[index].Count;
            }
        }

        bool activeExists = definitions.Any(item => string.Equals(item.Id, _activeTabId, StringComparison.Ordinal));
        if (!activeExists)
        {
            _activeTabId = definitions.Count > 0 ? definitions[0].Id : "";
            SkillForm.Close();
        }

        CharacterTabViewModel? active = Tabs.FirstOrDefault(
            item => string.Equals(item.Id, _activeTabId, StringComparison.Ordinal));
        foreach (CharacterTabViewModel tab in Tabs)
        {
            tab.IsSelected = ReferenceEquals(tab, active);
        }

        _selectedTab = active;
        OnPropertyChanged(nameof(SelectedTab));
        OnPropertyChanged(nameof(ActiveTabId));
        NotifyTabFlags();
    }

    private IReadOnlyList<(string Id, string Label, int Count)> BuildTabs(MemoryView memory)
    {
        if (IsPoe2)
        {
            PassivesView passives = memory.Passives ?? new PassivesView();
            int buildCount = memory.Skills.Count
                + passives.Keystones.Count
                + passives.Notables.Count
                + passives.Ascendancy.Count;
            return
            [
                ("gear", "Gear", 0),
                ("mybuild", "My Build", buildCount),
                ("guides", "Build Guide", 0),
            ];
        }

        IReadOnlyList<string> sections = memory.Sections.Count > 0
            ? memory.Sections
            : ["loadout"];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<(string Id, string Label, int Count)>();
        foreach (string section in sections)
        {
            string id = section switch
            {
                "loadout" => "loadout",
                _ => string.Empty,
            };
            if (id.Length == 0 || !seen.Add(id))
            {
                continue;
            }

            string label = id switch
            {
                "loadout" => "Loadout",
                _ => id,
            };
            result.Add((id, label, 0));
        }

        if (result.Count == 0)
        {
            result.Add(("guides", "Build Guide", 0));
        }

        return result;
    }

    private IReadOnlyList<(string Id, string Label, int Count)> BuildTabsWithoutMemory()
    {
        if (IsPoe2)
        {
            return
            [
                ("gear", "Gear", 0),
                ("mybuild", "My Build", 0),
                ("guides", "Build Guide", 0),
            ];
        }

        return [("guides", "Build Guide", 0)];
    }

    private static string NormalizeTabId(string? tab)
    {
        return tab?.Trim().ToLowerInvariant() switch
        {
            "gear" => "gear",
            "mybuild" => "mybuild",
            "my build" => "mybuild",
            "build" => "mybuild",
            "skills" => "mybuild",
            "skills & gems" => "mybuild",
            "skills and gems" => "mybuild",
            "passives" => "mybuild",
            "loadout" => "loadout",
            "guides" => "guides",
            "build guide" => "guides",
            "buildguide" => "guides",
            _ => "",
        };
    }

    private static string ReasonLabel(CompactionReason reason)
    {
        return reason switch
        {
            CompactionReason.Manual => "from the Compact button",
            CompactionReason.Voice => "by voice",
            CompactionReason.TurnLimit => "automatic",
            CompactionReason.Idle => "after idle time",
            _ => reason.ToString(),
        };
    }

    private static JsonArray StringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string value in values)
        {
            array.Add(JsonValue.Create(value));
        }

        return array;
    }

    private void OnSkillFormPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(SkillFormViewModel.IsOpen), StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(ShowSkillsEmpty));
        }
    }

    private void RaiseFocus(string field)
    {
        FocusRequested?.Invoke(field);
    }

    private void NotifyTabFlags()
    {
        OnPropertyChanged(nameof(IsGearTabActive));
        OnPropertyChanged(nameof(IsMyBuildTabActive));
        OnPropertyChanged(nameof(IsSkillsTabActive));
        OnPropertyChanged(nameof(IsPassivesTabActive));
        OnPropertyChanged(nameof(IsLoadoutTabActive));
        OnPropertyChanged(nameof(IsGuidesTabActive));
        OnPropertyChanged(nameof(HasTabs));
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(ShowPob2BuildCard));
    }

    private void NotifyAll()
    {
        OnPropertyChanged(string.Empty);
    }

    private void HandleCommandError(Exception exception)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _toasts.ShowError(RelativeTimeFormatter.ErrorText(exception));
        });
    }
}
