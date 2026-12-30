using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Packs;
using Backseat.Core.Packs.Runtime;
using Backseat.Core.Profiles;

namespace Backseat.App.ViewModels;

/// <summary>
/// Settings ViewModel for in-app game profile management: create from a
/// template, inline edit of display name and prompt, duplicate, and inline
/// two-step delete. All writes go through <see cref="IProfileManager"/>.
/// </summary>
public sealed class ProfileManagerViewModel : ObservableObject
{
    private static readonly SettingOption[] SchemaOptionList =
    [
        new("generic", "Generic"),
        new("poe2", "PoE2"),
    ];

    internal const string UnsavedSwitchBlockedMessage =
        "Save or Revert unsaved changes before editing another game.";
    internal const string UnsavedCreateBlockedMessage =
        "Save or Revert unsaved changes before creating a new game profile.";
    internal const string UnsavedDuplicateBlockedMessage =
        "Save or Revert unsaved changes before duplicating a profile.";
    internal const string UnsavedDeleteBlockedMessage =
        "Save or Revert unsaved changes before deleting a profile.";
    internal const string UnsavedReloadBlockedMessage =
        "Save or Revert unsaved changes before reloading profiles.";

    private readonly IProfileManager? _manager;
    private readonly IUiDispatcher? _dispatcher;
    private readonly ToastService? _toasts;
    private readonly Action<string, string>? _onPersonalizeNewProfile;
    private readonly Action<string>? _onDismissNewProfilePrompt;
    private readonly TrustedResourceLinksStore? _resourceLinksStore;
    private readonly Func<string, string, Task>? _onResourceLinksSaved;
    private readonly IGamePackStore? _packStore;
    private readonly GamePackImporter? _packImporter;
    private readonly GamePackRuntimeCoordinator? _packRuntime;
    private readonly Action? _onPackRuntimeChanged;

    private bool _isBusy;
    private bool _isCreatingProfile;
    private string _postCreatePromptKey = string.Empty;
    private string _postCreatePromptDisplayName = string.Empty;

    private string _newDisplayName = string.Empty;
    private string _newKey = string.Empty;
    private string _selectedTemplateId = "general";
    private string _newMemorySchema = "generic";
    private string _newPromptContent = string.Empty;
    private bool _newActivate = true;
    private bool _isAdvancedExpanded;
    private string? _newError;

    private string? _editingKey;
    private ProfileRowViewModel? _editingRow;
    private string _editDisplayName = string.Empty;
    private string _editPromptContent = string.Empty;
    private string _editResourceLinksContent = string.Empty;
    private string _editResourceLinksOriginal = string.Empty;
    private string _editResourceLinksHint = string.Empty;
    private string _editPackId = string.Empty;
    private bool _editPackHasClipboardMatcher;
    private bool _editPackHasLogWatcher;
    private bool _editPackClipboardAutoStage;
    private bool _editPackClipboardAutoStageOriginal;
    private string _editPackManualLogPath = string.Empty;
    private string _editPackManualLogPathOriginal = string.Empty;
    private bool _isEditLoading;
    private string? _editError;
    private string _editGuardHint = string.Empty;
    private bool _lastHasUnsavedChanges;

    public ProfileManagerViewModel(
        IProfileManager? manager,
        IUiDispatcher? dispatcher = null,
        ToastService? toasts = null,
        Action<string, string>? onPersonalizeNewProfile = null,
        Action<string>? onDismissNewProfilePrompt = null,
        TrustedResourceLinksStore? resourceLinksStore = null,
        Func<string, string, Task>? onResourceLinksSaved = null,
        IGamePackStore? packStore = null,
        GamePackImporter? packImporter = null,
        GamePackRuntimeCoordinator? packRuntime = null,
        Action? onPackRuntimeChanged = null)
    {
        _manager = manager;
        _dispatcher = dispatcher;
        _toasts = toasts;
        _onPersonalizeNewProfile = onPersonalizeNewProfile;
        _onDismissNewProfilePrompt = onDismissNewProfilePrompt;
        _resourceLinksStore = resourceLinksStore;
        _onResourceLinksSaved = onResourceLinksSaved;
        _packStore = packStore;
        _packImporter = packImporter;
        _packRuntime = packRuntime;
        _onPackRuntimeChanged = onPackRuntimeChanged;

        PackImport = new PackImportViewModel(
            importer: packImporter,
            packStore: packStore,
            profileManager: manager,
            runtimeCoordinator: packRuntime,
            dispatcher: dispatcher,
            toasts: toasts,
            onCompleted: _ => RefreshProfiles(),
            onPackRuntimeChanged: onPackRuntimeChanged);

        ToggleNewProfileCommand = new RelayCommand(
            ToggleNewProfile,
            () => IsAvailable && !IsBusy && (IsCreatingProfile || !HasUnsavedChanges));
        OpenImportPackCommand = new RelayCommand(
            () => PackImport.Open(),
            () => IsPackImportAvailable && !IsBusy);
        ClearEditPackLogCommand = new RelayCommand(
            () => EditPackManualLogPath = string.Empty,
            () => ShowEditPackLogPath && !IsBusy && !IsEditLoading && !string.IsNullOrWhiteSpace(EditPackManualLogPath));
        CancelNewProfileCommand = new RelayCommand(CancelNewProfile, () => IsCreatingProfile && !IsBusy);
        ToggleAdvancedCommand = new RelayCommand(ToggleAdvanced, () => IsAvailable && !IsBusy);
        CreateProfileCommand = new AsyncRelayCommand(
            CreateProfileAsync,
            () => IsAvailable && IsCreatingProfile && !IsBusy && !HasUnsavedChanges);
        SaveEditCommand = new AsyncRelayCommand(
            SaveEditAsync,
            () => IsAvailable && HasEditingProfile && !IsBusy && !IsEditLoading);
        RevertEditCommand = new RelayCommand(
            RevertEdit,
            () => IsAvailable && HasEditingProfile && !IsBusy && !IsEditLoading);
        ResetEditResourceLinksCommand = new RelayCommand(
            ResetEditResourceLinks,
            () => CanResetEditResourceLinks);
        PersonalizeNewProfileCommand = new RelayCommand(
            PersonalizeNewProfile,
            () => HasPostCreatePrompt && !IsBusy);
        SkipNewProfilePersonalizationCommand = new RelayCommand(
            SkipNewProfilePersonalization,
            () => HasPostCreatePrompt && !IsBusy);

        ResetNewProfileFields();
        ReloadProfiles();
    }

    public bool IsAvailable => _manager is not null;

    public PackImportViewModel PackImport { get; }

    public bool IsPackImportAvailable => PackImport.IsAvailable;

    public RelayCommand OpenImportPackCommand { get; }

    public RelayCommand ClearEditPackLogCommand { get; }

    public bool ShowEditPackSettings =>
        HasEditingProfile
        && !string.IsNullOrWhiteSpace(_editPackId)
        && (_editPackHasClipboardMatcher || _editPackHasLogWatcher);

    public bool ShowEditPackClipboardToggle => ShowEditPackSettings && _editPackHasClipboardMatcher;

    public bool ShowEditPackLogPath => ShowEditPackSettings && _editPackHasLogWatcher;

    public bool EditPackClipboardAutoStage
    {
        get => _editPackClipboardAutoStage;
        set
        {
            if (SetProperty(ref _editPackClipboardAutoStage, value))
            {
                NotifyUnsavedChangesChanged();
            }
        }
    }

    public string EditPackManualLogPath
    {
        get => _editPackManualLogPath;
        set
        {
            if (SetProperty(ref _editPackManualLogPath, value ?? string.Empty))
            {
                NotifyUnsavedChangesChanged();
                ClearEditPackLogCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                NotifyAllCommands();
            }
        }
    }

    public IReadOnlyList<ProfileTemplate> Templates => _manager?.Templates ?? [];

    public IReadOnlyList<SettingOption> SchemaOptions => SchemaOptionList;

    public ObservableCollection<ProfileRowViewModel> Profiles { get; } = [];

    public bool HasProfiles => Profiles.Count > 0;

    public bool CanDeleteAny => Profiles.Count > 1;

    public bool IsCreatingProfile
    {
        get => _isCreatingProfile;
        private set
        {
            if (SetProperty(ref _isCreatingProfile, value))
            {
                NotifyAllCommands();
            }
        }
    }

    public string NewDisplayName
    {
        get => _newDisplayName;
        set
        {
            string next = value ?? string.Empty;
            if (!SetProperty(ref _newDisplayName, next))
            {
                return;
            }

            NewKey = BuildUniqueKey(next);
        }
    }

    public string NewKey
    {
        get => _newKey;
        private set => SetProperty(ref _newKey, value ?? string.Empty);
    }

    public string SelectedTemplateId
    {
        get => _selectedTemplateId;
        set
        {
            string next = value ?? string.Empty;
            if (!SetProperty(ref _selectedTemplateId, next))
            {
                return;
            }

            ApplySelectedTemplate();
        }
    }

    public string NewMemorySchema
    {
        get => _newMemorySchema;
        set => SetProperty(ref _newMemorySchema, value ?? string.Empty);
    }

    public string NewPromptContent
    {
        get => _newPromptContent;
        set => SetProperty(ref _newPromptContent, value ?? string.Empty);
    }

    public bool NewActivate
    {
        get => _newActivate;
        set => SetProperty(ref _newActivate, value);
    }

    public bool IsAdvancedExpanded
    {
        get => _isAdvancedExpanded;
        set
        {
            if (SetProperty(ref _isAdvancedExpanded, value))
            {
                OnPropertyChanged(nameof(AdvancedToggleLabel));
            }
        }
    }

    public string AdvancedToggleLabel => IsAdvancedExpanded ? "Hide advanced" : "Advanced";

    public string? NewError
    {
        get => _newError;
        private set
        {
            if (SetProperty(ref _newError, value))
            {
                OnPropertyChanged(nameof(HasNewError));
            }
        }
    }

    public bool HasNewError => !string.IsNullOrEmpty(NewError);

    public string? EditingKey
    {
        get => _editingKey;
        private set => SetProperty(ref _editingKey, value);
    }

    private string _originalDisplayName = string.Empty;
    private string _originalPrompt = string.Empty;

    public bool HasUnsavedChanges => HasEditingProfile && (
        EditDisplayName != _originalDisplayName ||
        EditPromptContent != _originalPrompt ||
        EditResourceLinksContent != _editResourceLinksOriginal ||
        EditPackClipboardAutoStage != _editPackClipboardAutoStageOriginal ||
        EditPackManualLogPath != _editPackManualLogPathOriginal);

    public string EditGuardHint
    {
        get => _editGuardHint;
        private set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _editGuardHint, next))
            {
                OnPropertyChanged(nameof(HasEditGuardHint));
            }
        }
    }

    public bool HasEditGuardHint => !string.IsNullOrEmpty(_editGuardHint);

    public bool HasEditingProfile => EditingKey is not null;

    public string EditDisplayName
    {
        get => _editDisplayName;
        set
        {
            if (SetProperty(ref _editDisplayName, value ?? string.Empty))
            {
                NotifyUnsavedChangesChanged();
            }
        }
    }

    public string EditPromptContent
    {
        get => _editPromptContent;
        set
        {
            if (SetProperty(ref _editPromptContent, value ?? string.Empty))
            {
                NotifyUnsavedChangesChanged();
            }
        }
    }

    public string EditResourceLinksContent
    {
        get => _editResourceLinksContent;
        set
        {
            string next = value ?? string.Empty;
            if (!SetProperty(ref _editResourceLinksContent, next))
            {
                return;
            }

            NotifyUnsavedChangesChanged();
            if (!string.IsNullOrEmpty(_editResourceLinksHint))
            {
                EditResourceLinksHint = string.Empty;
            }

            OnPropertyChanged(nameof(CanResetEditResourceLinks));
            ResetEditResourceLinksCommand.NotifyCanExecuteChanged();
        }
    }

    public bool ShowEditResourceLinks =>
        HasEditingProfile
        && _resourceLinksStore is not null
        && !ProfilePolicies.IsStateless(EditingKey);

    public bool CanResetEditResourceLinks =>
        ShowEditResourceLinks
        && !IsBusy
        && !IsEditLoading
        && !IsEditResourceLinksAtDefault();

    public string EditResourceLinksHint
    {
        get => _editResourceLinksHint;
        private set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _editResourceLinksHint, next))
            {
                OnPropertyChanged(nameof(HasEditResourceLinksHint));
            }
        }
    }

    public bool HasEditResourceLinksHint => !string.IsNullOrEmpty(_editResourceLinksHint);

    public RelayCommand ResetEditResourceLinksCommand { get; }

    public bool IsEditLoading
    {
        get => _isEditLoading;
        private set
        {
            if (SetProperty(ref _isEditLoading, value))
            {
                NotifyAllCommands();
            }
        }
    }

    public string? EditError
    {
        get => _editError;
        private set
        {
            if (SetProperty(ref _editError, value))
            {
                OnPropertyChanged(nameof(HasEditError));
            }
        }
    }

    public bool HasEditError => !string.IsNullOrEmpty(EditError);

    public RelayCommand ToggleNewProfileCommand { get; }

    public RelayCommand CancelNewProfileCommand { get; }

    public RelayCommand ToggleAdvancedCommand { get; }

    public AsyncRelayCommand CreateProfileCommand { get; }

    public AsyncRelayCommand SaveEditCommand { get; }

    public RelayCommand RevertEditCommand { get; }

    public RelayCommand PersonalizeNewProfileCommand { get; }

    public RelayCommand SkipNewProfilePersonalizationCommand { get; }

    public bool HasPostCreatePrompt => !string.IsNullOrEmpty(_postCreatePromptKey);

    public string PostCreatePromptKey => _postCreatePromptKey;

    public string PostCreatePromptDisplayName => _postCreatePromptDisplayName;

    public string PostCreatePromptMessage => HasPostCreatePrompt
        ? $"Created {_postCreatePromptDisplayName}. Want to personalize it with a 3 to 4 question interview?"
        : string.Empty;

    public event Action<string, string>? PersonalizeNewProfileRequested;

    public event Action<string>? DismissNewProfilePersonalizationRequested;

    internal Task PendingOperation { get; private set; } = Task.CompletedTask;

    public Task CreateProfileAsync() => Track(CreateProfileCoreAsync());

    public Task BeginEditAsync(ProfileRowViewModel row) => Track(BeginEditCoreAsync(row));

    public Task SaveEditAsync() => Track(SaveEditCoreAsync());

    public Task DuplicateAsync(ProfileRowViewModel row) => Track(DuplicateCoreAsync(row));

    public Task ConfirmDeleteAsync(ProfileRowViewModel row) => Track(ConfirmDeleteCoreAsync(row));

    public void RevertEdit()
    {
        if (IsBusy || IsEditLoading)
        {
            return;
        }

        EndEdit();
    }

    public void RequestDelete(ProfileRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (_manager is null || !IsAvailable || IsBusy || Profiles.Count <= 1)
        {
            return;
        }

        if (HasUnsavedChanges)
        {
            SetEditGuardHint(UnsavedDeleteBlockedMessage);
            return;
        }

        foreach (ProfileRowViewModel other in Profiles)
        {
            if (!ReferenceEquals(other, row) && other.IsConfirmingDelete)
            {
                other.IsConfirmingDelete = false;
            }
        }

        row.ErrorMessage = string.Empty;
        row.IsConfirmingDelete = true;
        NotifyAllCommands();
    }

    public void CancelDelete(ProfileRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!row.IsConfirmingDelete)
        {
            return;
        }

        row.IsConfirmingDelete = false;
        NotifyAllCommands();
    }

    public void ReloadProfiles()
    {
        if (HasUnsavedChanges)
        {
            SetEditGuardHint(UnsavedReloadBlockedMessage);
            return;
        }

        EndEdit();
        IReadOnlyList<ProfileRecord> records = _manager?.List() ?? [];
        bool canDelete = records.Count > 1;
        Profiles.Clear();
        foreach (ProfileRecord record in records)
        {
            Profiles.Add(new ProfileRowViewModel(this, record, canDelete, ResolvePackVersion(record.PackId)));
        }

        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(CanDeleteAny));
        NotifyAllCommands();
    }

    /// <summary>
    /// Rebuilds the list from the manager while preserving an open editor and
    /// inline delete confirmation when the keys still exist. Used for
    /// external profile list updates without discarding in-progress UI state.
    /// </summary>
    public void RefreshProfiles()
    {
        if (_manager is null)
        {
            ReloadProfiles();
            return;
        }

        if (IsBusy)
        {
            return;
        }

        IReadOnlyList<ProfileRecord> records = _manager.List();
        string? editingKey = EditingKey;
        var confirming = new HashSet<string>(StringComparer.Ordinal);
        foreach (ProfileRowViewModel row in Profiles)
        {
            if (row.IsConfirmingDelete)
            {
                confirming.Add(row.Key);
            }
        }

        bool canDelete = records.Count > 1;
        ProfileRowViewModel? editingRow = null;
        Profiles.Clear();
        foreach (ProfileRecord record in records)
        {
            var row = new ProfileRowViewModel(this, record, canDelete, ResolvePackVersion(record.PackId));
            if (editingKey is not null && string.Equals(record.Key, editingKey, StringComparison.Ordinal))
            {
                row.IsEditing = true;
                editingRow = row;
            }

            if (confirming.Contains(record.Key))
            {
                row.IsConfirmingDelete = true;
            }

            Profiles.Add(row);
        }

        if (editingKey is not null)
        {
            if (editingRow is null)
            {
                EndEdit();
            }
            else
            {
                _editingRow = editingRow;
            }
        }

        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(CanDeleteAny));
        NotifyAllCommands();
    }

    public void SetActiveProfile(string? activeKey)
    {
        foreach (ProfileRowViewModel row in Profiles)
        {
            row.IsActive = !string.IsNullOrEmpty(activeKey)
                && string.Equals(row.Key, activeKey, StringComparison.Ordinal);
        }
    }

    internal void NotifyAllCommands()
    {
        ToggleNewProfileCommand?.NotifyCanExecuteChanged();
        OpenImportPackCommand?.NotifyCanExecuteChanged();
        ClearEditPackLogCommand?.NotifyCanExecuteChanged();
        CancelNewProfileCommand?.NotifyCanExecuteChanged();
        ToggleAdvancedCommand?.NotifyCanExecuteChanged();
        CreateProfileCommand?.NotifyCanExecuteChanged();
        SaveEditCommand?.NotifyCanExecuteChanged();
        RevertEditCommand?.NotifyCanExecuteChanged();
        ResetEditResourceLinksCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanResetEditResourceLinks));
        PersonalizeNewProfileCommand?.NotifyCanExecuteChanged();
        SkipNewProfilePersonalizationCommand?.NotifyCanExecuteChanged();
        foreach (ProfileRowViewModel row in Profiles)
        {
            row.NotifyCommands();
        }
    }

    private void ToggleNewProfile()
    {
        if (!IsAvailable || IsBusy)
        {
            return;
        }

        if (IsCreatingProfile)
        {
            IsCreatingProfile = false;
            NewError = null;
            return;
        }

        if (HasUnsavedChanges)
        {
            SetEditGuardHint(UnsavedCreateBlockedMessage);
            return;
        }

        ClearPostCreatePrompt();
        ResetNewProfileFields();
        IsCreatingProfile = true;
    }

    private void CancelNewProfile()
    {
        if (IsBusy)
        {
            return;
        }

        IsCreatingProfile = false;
        IsAdvancedExpanded = false;
        NewError = null;
    }

    private void ToggleAdvanced()
    {
        if (!IsAvailable || IsBusy || !IsCreatingProfile)
        {
            return;
        }

        IsAdvancedExpanded = !IsAdvancedExpanded;
    }

    private void ResetNewProfileFields()
    {
        ProfileTemplate? template = Templates.FirstOrDefault(item =>
            string.Equals(item.Id, "general", StringComparison.Ordinal));
        template ??= Templates.FirstOrDefault();

        _selectedTemplateId = "general";
        _newDisplayName = string.Empty;
        _newKey = string.Empty;
        _newMemorySchema = template?.MemorySchema ?? "generic";
        _newPromptContent = template?.StarterPrompt ?? string.Empty;
        _newActivate = true;
        _isAdvancedExpanded = false;
        NewError = null;

        OnPropertyChanged(nameof(SelectedTemplateId));
        OnPropertyChanged(nameof(NewDisplayName));
        OnPropertyChanged(nameof(NewKey));
        OnPropertyChanged(nameof(NewMemorySchema));
        OnPropertyChanged(nameof(NewPromptContent));
        OnPropertyChanged(nameof(NewActivate));
        OnPropertyChanged(nameof(IsAdvancedExpanded));
        OnPropertyChanged(nameof(AdvancedToggleLabel));
    }

    private void ApplySelectedTemplate()
    {
        ProfileTemplate? template = Templates.FirstOrDefault(item =>
            string.Equals(item.Id, SelectedTemplateId, StringComparison.Ordinal));
        if (template is null)
        {
            return;
        }

        NewMemorySchema = template.MemorySchema;
        NewPromptContent = template.StarterPrompt;
        if (string.IsNullOrWhiteSpace(NewDisplayName))
        {
            NewDisplayName = template.DefaultDisplayName;
        }
    }

    private string BuildUniqueKey(string? displayName)
    {
        string suggested = _manager?.SuggestKey(displayName) ?? string.Empty;
        if (string.IsNullOrEmpty(suggested))
        {
            return suggested;
        }

        var existing = new HashSet<string>(
            Profiles.Select(row => row.Key),
            StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(suggested))
        {
            return suggested;
        }

        for (int suffix = 2; suffix <= 1000; suffix++)
        {
            string suffixText = "-" + suffix.ToString(CultureInfo.InvariantCulture);
            int maxBaseLength = Math.Max(1, 32 - suffixText.Length);
            string stem = suggested.Length > maxBaseLength
                ? suggested[..maxBaseLength].TrimEnd('-')
                : suggested;
            if (stem.Length == 0)
            {
                stem = "profile";
            }

            string candidate = stem + suffixText;
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
        }

        return suggested;
    }

    private async Task CreateProfileCoreAsync()
    {
        if (_manager is null || !IsAvailable || IsBusy || !IsCreatingProfile)
        {
            return;
        }

        if (HasUnsavedChanges)
        {
            NewError = UnsavedCreateBlockedMessage;
            SetEditGuardHint(UnsavedCreateBlockedMessage);
            return;
        }

        NewError = null;
        ClearPostCreatePrompt();
        string displayName = NewDisplayName ?? string.Empty;
        if (string.IsNullOrWhiteSpace(displayName))
        {
            NewError = "Profile display name is required.";
            return;
        }

        string key = BuildUniqueKey(displayName);
        NewKey = key;
        string? keyError = _manager.ValidateKey(key);
        if (keyError is not null)
        {
            NewError = keyError;
            return;
        }

        string templateId = SelectedTemplateId ?? string.Empty;
        if (!Templates.Any(item => string.Equals(item.Id, templateId, StringComparison.Ordinal)))
        {
            NewError = $"Unknown profile template: '{templateId}'.";
            return;
        }

        var request = new ProfileCreateRequest
        {
            DisplayName = displayName,
            Key = key,
            TemplateId = templateId,
            MemorySchema = NewMemorySchema ?? string.Empty,
            PromptContent = NewPromptContent ?? string.Empty,
            Activate = NewActivate,
        };

        await OnUiAsync(() => IsBusy = true).ConfigureAwait(true);
        try
        {
            ProfileRecord record = await _manager.CreateAsync(request).ConfigureAwait(true);
            await OnUiAsync(() =>
            {
                IsCreatingProfile = false;
                NewError = null;
                ReloadProfiles();
                SetPostCreatePrompt(record.Key, record.DisplayName);
                _toasts?.ShowSuccess($"Created profile: {record.DisplayName}");
            }).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            await OnUiAsync(() => NewError = ErrorText(ex)).ConfigureAwait(true);
        }
        finally
        {
            await OnUiAsync(() => IsBusy = false).ConfigureAwait(true);
        }
    }

    private void SetPostCreatePrompt(string key, string displayName)
    {
        _postCreatePromptKey = key ?? string.Empty;
        _postCreatePromptDisplayName = string.IsNullOrWhiteSpace(displayName) ? _postCreatePromptKey : displayName;
        OnPropertyChanged(nameof(HasPostCreatePrompt));
        OnPropertyChanged(nameof(PostCreatePromptKey));
        OnPropertyChanged(nameof(PostCreatePromptDisplayName));
        OnPropertyChanged(nameof(PostCreatePromptMessage));
        NotifyAllCommands();
    }

    private void ClearPostCreatePrompt()
    {
        if (!HasPostCreatePrompt)
        {
            return;
        }

        _postCreatePromptKey = string.Empty;
        _postCreatePromptDisplayName = string.Empty;
        OnPropertyChanged(nameof(HasPostCreatePrompt));
        OnPropertyChanged(nameof(PostCreatePromptKey));
        OnPropertyChanged(nameof(PostCreatePromptDisplayName));
        OnPropertyChanged(nameof(PostCreatePromptMessage));
        NotifyAllCommands();
    }

    private void PersonalizeNewProfile()
    {
        if (!HasPostCreatePrompt || IsBusy)
        {
            return;
        }

        string key = _postCreatePromptKey;
        string displayName = _postCreatePromptDisplayName;
        ClearPostCreatePrompt();
        if (_onPersonalizeNewProfile is not null)
        {
            _onPersonalizeNewProfile(key, displayName);
        }
        else
        {
            PersonalizeNewProfileRequested?.Invoke(key, displayName);
        }
    }

    private void SkipNewProfilePersonalization()
    {
        if (!HasPostCreatePrompt || IsBusy)
        {
            return;
        }

        string key = _postCreatePromptKey;
        ClearPostCreatePrompt();
        if (_onDismissNewProfilePrompt is not null)
        {
            _onDismissNewProfilePrompt(key);
        }
        else
        {
            DismissNewProfilePersonalizationRequested?.Invoke(key);
        }
    }

    private async Task BeginEditCoreAsync(ProfileRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (_manager is null || !IsAvailable || IsBusy || IsEditLoading)
        {
            return;
        }

        if (HasEditingProfile && string.Equals(EditingKey, row.Key, StringComparison.Ordinal))
        {
            // Clicking Edit on the open profile keeps the current draft instead
            // of reloading it from disk and discarding in-progress edits.
            row.ErrorMessage = string.Empty;
            EditGuardHint = string.Empty;
            NotifyAllCommands();
            return;
        }

        if (HasUnsavedChanges)
        {
            SetEditGuardHint(UnsavedSwitchBlockedMessage);
            return;
        }

        EditGuardHint = string.Empty;
        await OnUiAsync(() =>
        {
            row.ErrorMessage = string.Empty;
            IsBusy = true;
            IsEditLoading = true;
        }).ConfigureAwait(true);

        try
        {
            ProfilePromptSnapshot snapshot = await _manager.ReadPromptAsync(row.Key).ConfigureAwait(true);
            TrustedResourceLinksDocument? linksDoc = null;
            if (_resourceLinksStore is not null && !ProfilePolicies.IsStateless(row.Key))
            {
                linksDoc = _resourceLinksStore.Read(row.Key, snapshot.DisplayName);
            }

            InstalledGamePack? installedPack = null;
            if (_packStore is not null
                && !string.IsNullOrWhiteSpace(row.PackId)
                && _packStore.TryGetInstalled(row.PackId, out InstalledGamePack? resolvedPack))
            {
                installedPack = resolvedPack;
            }

            await OnUiAsync(() =>
            {
                if (_editingRow is not null && !ReferenceEquals(_editingRow, row))
                {
                    _editingRow.IsEditing = false;
                }

                EditingKey = row.Key;
                _editingRow = row;
                row.IsEditing = true;
                _originalDisplayName = snapshot.DisplayName;
                _originalPrompt = snapshot.Content;
                EditDisplayName = snapshot.DisplayName;
                EditPromptContent = snapshot.Content;
                _editResourceLinksOriginal = linksDoc?.Content ?? string.Empty;
                _editResourceLinksContent = _editResourceLinksOriginal;
                _editResourceLinksHint = string.Empty;
                _editPackId = installedPack?.PackId ?? string.Empty;
                _editPackHasClipboardMatcher = installedPack?.Manifest.ClipboardMatcher is not null;
                _editPackHasLogWatcher = installedPack?.Manifest.LogWatcher is not null;
                _editPackClipboardAutoStageOriginal = installedPack?.Metadata.ClipboardAutoStageEnabled == true;
                _editPackClipboardAutoStage = _editPackClipboardAutoStageOriginal;
                _editPackManualLogPathOriginal = installedPack?.Metadata.ManualLogPath ?? string.Empty;
                _editPackManualLogPath = _editPackManualLogPathOriginal;
                EditError = null;
                OnPropertyChanged(nameof(EditResourceLinksContent));
                OnPropertyChanged(nameof(EditResourceLinksHint));
                OnPropertyChanged(nameof(HasEditResourceLinksHint));
                OnPropertyChanged(nameof(EditPackClipboardAutoStage));
                OnPropertyChanged(nameof(EditPackManualLogPath));
                NotifyEditingChanged();
            }).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            await OnUiAsync(() =>
            {
                row.ErrorMessage = ErrorText(ex);
                NotifyAllCommands();
            }).ConfigureAwait(true);
        }
        finally
        {
            await OnUiAsync(() =>
            {
                IsEditLoading = false;
                IsBusy = false;
            }).ConfigureAwait(true);
        }
    }

    private async Task SaveEditCoreAsync()
    {
        if (_manager is null || !IsAvailable || IsBusy || IsEditLoading || EditingKey is null)
        {
            return;
        }

        EditGuardHint = string.Empty;
        string key = EditingKey;
        string displayName = EditDisplayName;
        string prompt = EditPromptContent;
        bool includeLinks = ShowEditResourceLinks && _resourceLinksStore is not null;
        string resourceLinks = EditResourceLinksContent;
        string originalLinks = _editResourceLinksOriginal;
        bool linksChanged = includeLinks
            && !string.Equals(
                NormalizeLineEndings(resourceLinks),
                NormalizeLineEndings(originalLinks),
                StringComparison.Ordinal);

        if (linksChanged)
        {
            int byteCount = Encoding.UTF8.GetByteCount(NormalizeLineEndings(resourceLinks));
            if (byteCount > TrustedResourceLinksStore.MaxBytes)
            {
                await OnUiAsync(() =>
                    EditError =
                        $"Trusted resource links must be at most {TrustedResourceLinksStore.MaxBytes} bytes. "
                        + "Shorten the list or use Reset to default.")
                    .ConfigureAwait(true);
                return;
            }
        }

        string packId = _editPackId;
        bool packClipboardChanged = _editPackHasClipboardMatcher
            && _editPackClipboardAutoStage != _editPackClipboardAutoStageOriginal;
        string nextManualLogPath = (_editPackManualLogPath ?? string.Empty).Trim();
        bool packLogChanged = _editPackHasLogWatcher
            && !string.Equals(nextManualLogPath, _editPackManualLogPathOriginal, StringComparison.Ordinal);

        if (_packStore is not null && !string.IsNullOrWhiteSpace(packId) && packLogChanged)
        {
            string? pathError = ValidateManualLogPath(nextManualLogPath);
            if (pathError is not null)
            {
                await OnUiAsync(() => EditError = pathError).ConfigureAwait(true);
                return;
            }
        }

        await OnUiAsync(() =>
        {
            EditError = null;
            ProfileRowViewModel? row = Profiles.FirstOrDefault(item =>
                string.Equals(item.Key, key, StringComparison.Ordinal));
            if (row is not null)
            {
                row.ErrorMessage = string.Empty;
            }

            IsBusy = true;
        }).ConfigureAwait(true);

        try
        {
            ProfileRecord record = await _manager.UpdateAsync(
                key,
                new ProfileUpdateRequest
                {
                    DisplayName = displayName,
                    PromptContent = prompt,
                }).ConfigureAwait(true);

            TrustedResourceLinksDocument? savedLinksDoc = null;
            if (linksChanged && _resourceLinksStore is not null)
            {
                savedLinksDoc = _resourceLinksStore.Save(key, resourceLinks, record.DisplayName);
            }

            if (savedLinksDoc is not null && _onResourceLinksSaved is not null)
            {
                try
                {
                    await _onResourceLinksSaved(key, savedLinksDoc.Content).ConfigureAwait(true);
                }
                catch (Exception callbackEx) when (callbackEx is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"Profile resource links onSaved callback failed: {callbackEx.Message}");
                }
            }

            if (_packStore is not null
                && !string.IsNullOrWhiteSpace(packId)
                && (packClipboardChanged || packLogChanged))
            {
                bool clipboardValue = _editPackClipboardAutoStage;
                _packStore.UpdateInstallMetadata(packId, meta => meta with
                {
                    ClipboardAutoStageEnabled = _editPackHasClipboardMatcher
                        ? clipboardValue
                        : meta.ClipboardAutoStageEnabled,
                    ManualLogPath = _editPackHasLogWatcher
                        ? nextManualLogPath
                        : meta.ManualLogPath,
                });

                if (_packRuntime is not null)
                {
                    try
                    {
                        await _packRuntime.RefreshActivePackAsync().ConfigureAwait(true);
                    }
                    catch (Exception runtimeEx) when (runtimeEx is not OutOfMemoryException)
                    {
                        Trace.TraceWarning($"Could not refresh pack runtime after profile save: {runtimeEx.Message}");
                    }
                }

                await OnUiAsync(() => _onPackRuntimeChanged?.Invoke()).ConfigureAwait(true);
            }

            await OnUiAsync(() =>
            {
                EndEdit();
                ReloadProfiles();
                _toasts?.ShowSuccess($"Saved profile: {record.DisplayName}");
            }).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            await OnUiAsync(() => EditError = ErrorText(ex)).ConfigureAwait(true);
        }
        finally
        {
            await OnUiAsync(() => IsBusy = false).ConfigureAwait(true);
        }
    }

    private async Task DuplicateCoreAsync(ProfileRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (_manager is null || !IsAvailable || IsBusy)
        {
            return;
        }

        if (HasUnsavedChanges)
        {
            SetEditGuardHint(UnsavedDuplicateBlockedMessage);
            return;
        }

        string displayName = TruncateCopyName(row.DisplayName);
        await OnUiAsync(() =>
        {
            row.ErrorMessage = string.Empty;
            IsBusy = true;
        }).ConfigureAwait(true);

        try
        {
            string key = _manager.SuggestKey(displayName);
            ProfileRecord record = await _manager.DuplicateAsync(
                new ProfileDuplicateRequest
                {
                    SourceKey = row.Key,
                    Key = key,
                    DisplayName = displayName,
                    Activate = false,
                }).ConfigureAwait(true);
            await OnUiAsync(() =>
            {
                ReloadProfiles();
                _toasts?.ShowSuccess($"Duplicated profile: {record.DisplayName}");
            }).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            await OnUiAsync(() =>
            {
                row.ErrorMessage = ErrorText(ex);
                NotifyAllCommands();
            }).ConfigureAwait(true);
        }
        finally
        {
            await OnUiAsync(() => IsBusy = false).ConfigureAwait(true);
        }
    }

    private async Task ConfirmDeleteCoreAsync(ProfileRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (_manager is null
            || !IsAvailable
            || IsBusy
            || Profiles.Count <= 1
            || !row.IsConfirmingDelete)
        {
            return;
        }

        if (HasUnsavedChanges)
        {
            row.IsConfirmingDelete = false;
            SetEditGuardHint(UnsavedDeleteBlockedMessage);
            return;
        }

        string key = row.Key;
        string displayName = row.DisplayName;
        await OnUiAsync(() => IsBusy = true).ConfigureAwait(true);

        try
        {
            _ = await _manager.DeleteAsync(key).ConfigureAwait(true);
            await OnUiAsync(() =>
            {
                if (string.Equals(EditingKey, key, StringComparison.Ordinal))
                {
                    EndEdit();
                }

                ReloadProfiles();
                _toasts?.ShowSuccess($"Deleted profile: {displayName}");
            }).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            await OnUiAsync(() =>
            {
                row.IsConfirmingDelete = false;
                row.ErrorMessage = ErrorText(ex);
                NotifyAllCommands();
            }).ConfigureAwait(true);
        }
        finally
        {
            await OnUiAsync(() => IsBusy = false).ConfigureAwait(true);
        }
    }

    internal static string? ValidateManualLogPath(
        string? rawPath,
        Func<string, FileAttributes?>? pathAttributesProbe = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        string path = rawPath.Trim();
        int maxPathLength = GamePackLimits.MaxCandidatePathChars * 4;
        if (path.Length > maxPathLength)
        {
            return $"Manual log file path must be at most {maxPathLength} characters.";
        }

        if (!HasExplicitDriveRoot(path))
        {
            if (HasLeadingSeparatorPair(path))
            {
                return "Manual log file path cannot be a network or device path.";
            }

            return "Enter a full local Windows file path starting with a drive letter (for example C:\\Games\\game.log).";
        }

        for (int i = 0; i < path.Length; i++)
        {
            char ch = path[i];
            if (char.IsControl(ch))
            {
                return "Manual log file path cannot contain control characters.";
            }

            if (ch == ':' && i != 1)
            {
                return "Manual log file path cannot contain alternate data stream colons.";
            }
        }

        string remainder = path[3..];
        if (remainder.Length == 0)
        {
            return "Manual log file path must point to a file, not a drive root.";
        }

        string[] segments = remainder.Split(['\\', '/']);
        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            if (segment.Length == 0)
            {
                return "Manual log file path cannot contain empty path segments or end with a slash.";
            }

            if (segment is "." or "..")
            {
                return "Manual log file path cannot contain relative '.' or '..' segments.";
            }

            if (segment.EndsWith('.') || segment.EndsWith(' '))
            {
                return "Manual log file path segments cannot end with a dot or space.";
            }

            if (segment.IndexOfAny(['<', '>', '"', '|', '?', '*']) >= 0)
            {
                return "Manual log file path contains invalid characters.";
            }

            if (GamePackLimits.IsWindowsReservedName(segment))
            {
                return $"Manual log file path cannot use reserved Windows name '{segment}'.";
            }
        }

        string extension = Path.GetExtension(segments[^1]);
        if (!GamePackLimits.IsAllowedLogExtension(extension))
        {
            return $"Manual log file must use an allowed extension ({string.Join(", ", GamePackLimits.AllowedLogExtensions)}).";
        }

        string normalized;
        try
        {
            normalized = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "Manual log file path is not valid.";
        }

        if (HasLeadingSeparatorPair(normalized) || !HasExplicitDriveRoot(normalized))
        {
            return "Manual log file path must resolve to a local drive-letter path.";
        }

        string normalizedExtension = Path.GetExtension(normalized);
        if (!GamePackLimits.IsAllowedLogExtension(normalizedExtension))
        {
            return $"Manual log file must use an allowed extension ({string.Join(", ", GamePackLimits.AllowedLogExtensions)}).";
        }

        string? root = Path.GetPathRoot(normalized);
        if (string.IsNullOrEmpty(root))
        {
            return "Manual log file path is not valid.";
        }

        Func<string, FileAttributes?> probe = pathAttributesProbe ?? DefaultPathAttributesProbe;
        string current = root;
        if (HasReparsePoint(current, probe, out string? rootError))
        {
            return rootError;
        }

        string[] fullSegments = normalized[root.Length..]
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in fullSegments)
        {
            current = Path.Combine(current, segment);
            if (HasReparsePoint(current, probe, out string? segError))
            {
                return segError;
            }
        }

        return null;
    }

    private static bool HasLeadingSeparatorPair(string path) =>
        path.Length >= 2 && (path[0] is '\\' or '/') && (path[1] is '\\' or '/');

    private static bool HasExplicitDriveRoot(string path) =>
        path.Length >= 3
        && char.IsAsciiLetter(path[0])
        && path[1] == ':'
        && path[2] is '\\' or '/';

    private static FileAttributes? DefaultPathAttributesProbe(string path) =>
        File.GetAttributes(path);

    private static bool HasReparsePoint(
        string path,
        Func<string, FileAttributes?> probe,
        out string? error)
    {
        error = null;
        try
        {
            FileAttributes? attributes = probe(path);
            if (attributes.HasValue && (attributes.Value & FileAttributes.ReparsePoint) != 0)
            {
                error = "Manual log file path cannot traverse symlinks or reparse points.";
                return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            error = "Could not verify manual log file path safety.";
            return true;
        }
    }

    private void EndEdit()
    {
        if (_editingRow is not null)
        {
            _editingRow.IsEditing = false;
            _editingRow = null;
        }

        foreach (ProfileRowViewModel row in Profiles)
        {
            row.IsEditing = false;
        }

        EditingKey = null;
        EditDisplayName = string.Empty;
        EditPromptContent = string.Empty;
        _editResourceLinksOriginal = string.Empty;
        _editResourceLinksContent = string.Empty;
        _editResourceLinksHint = string.Empty;
        _editPackId = string.Empty;
        _editPackHasClipboardMatcher = false;
        _editPackHasLogWatcher = false;
        _editPackClipboardAutoStage = false;
        _editPackClipboardAutoStageOriginal = false;
        _editPackManualLogPath = string.Empty;
        _editPackManualLogPathOriginal = string.Empty;
        EditError = null;
        EditGuardHint = string.Empty;
        OnPropertyChanged(nameof(EditResourceLinksContent));
        OnPropertyChanged(nameof(EditResourceLinksHint));
        OnPropertyChanged(nameof(HasEditResourceLinksHint));
        OnPropertyChanged(nameof(EditPackClipboardAutoStage));
        OnPropertyChanged(nameof(EditPackManualLogPath));
        NotifyEditingChanged();
    }

    private void ResetEditResourceLinks()
    {
        if (!CanResetEditResourceLinks || EditingKey is null)
        {
            return;
        }

        string defaultTemplate = TrustedResourceLinksStore.GetDefaultTemplate(EditingKey, EditDisplayName);
        _editResourceLinksContent = defaultTemplate;
        _editResourceLinksHint = "Default links loaded; click Save to apply";
        NotifyUnsavedChangesChanged();
        OnPropertyChanged(nameof(EditResourceLinksContent));
        OnPropertyChanged(nameof(EditResourceLinksHint));
        OnPropertyChanged(nameof(HasEditResourceLinksHint));
        OnPropertyChanged(nameof(CanResetEditResourceLinks));
        ResetEditResourceLinksCommand.NotifyCanExecuteChanged();
    }

    private bool IsEditResourceLinksAtDefault()
    {
        if (string.IsNullOrWhiteSpace(EditingKey))
        {
            return true;
        }

        string defaultTemplate = TrustedResourceLinksStore.GetDefaultTemplate(EditingKey, EditDisplayName);
        return string.Equals(
            NormalizeLineEndings(_editResourceLinksContent).Trim(),
            NormalizeLineEndings(defaultTemplate).Trim(),
            StringComparison.Ordinal);
    }

    private static string NormalizeLineEndings(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

    private void NotifyEditingChanged()
    {
        bool unsaved = HasUnsavedChanges;
        _lastHasUnsavedChanges = unsaved;
        if (!unsaved)
        {
            EditGuardHint = string.Empty;
        }

        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(HasEditingProfile));
        OnPropertyChanged(nameof(ShowEditResourceLinks));
        OnPropertyChanged(nameof(CanResetEditResourceLinks));
        OnPropertyChanged(nameof(ShowEditPackSettings));
        OnPropertyChanged(nameof(ShowEditPackClipboardToggle));
        OnPropertyChanged(nameof(ShowEditPackLogPath));
        NotifyAllCommands();
    }

    private void NotifyUnsavedChangesChanged()
    {
        bool unsaved = HasUnsavedChanges;
        OnPropertyChanged(nameof(HasUnsavedChanges));
        if (unsaved == _lastHasUnsavedChanges)
        {
            return;
        }

        _lastHasUnsavedChanges = unsaved;
        if (!unsaved && HasEditGuardHint)
        {
            EditGuardHint = string.Empty;
        }

        NotifyAllCommands();
    }

    private void SetEditGuardHint(string message)
    {
        EditGuardHint = message;
        NotifyAllCommands();
    }

    internal bool IsSwitchBlockedByUnsavedChanges(string? rowKey) =>
        HasUnsavedChanges
        && !string.Equals(EditingKey, rowKey, StringComparison.Ordinal);

    private string ResolvePackVersion(string? packId)
    {
        if (_packStore is null || string.IsNullOrWhiteSpace(packId))
        {
            return string.Empty;
        }

        return _packStore.TryGetInstalled(packId, out InstalledGamePack? pack)
            ? pack.Manifest.Version
            : string.Empty;
    }

    private Task OnUiAsync(Action action)
    {
        if (_dispatcher is null || _dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return _dispatcher.InvokeAsync(action);
    }

    private Task Track(Task task)
    {
        PendingOperation = task;
        return task;
    }

    private static string TruncateCopyName(string displayName)
    {
        const string suffix = " Copy";
        string result = $"{displayName}{suffix}";
        if (result.Length <= 60)
        {
            return result;
        }

        int maxBase = 60 - suffix.Length;
        string trimmedBase = displayName.Length > maxBase
            ? displayName[..maxBase].TrimEnd()
            : displayName;
        return trimmedBase + suffix;
    }

    private static string ErrorText(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is ProfileValidationException
            ? exception.Message
            : RelativeTimeFormatter.ErrorText(exception);
    }
}

public sealed class ProfileRowViewModel : ObservableObject
{
    private readonly ProfileManagerViewModel _owner;
    private readonly bool _canDelete;
    private bool _isActive;
    private bool _isEditing;
    private bool _isConfirmingDelete;
    private string _errorMessage = string.Empty;

    public ProfileRowViewModel(
        ProfileManagerViewModel owner,
        ProfileRecord record,
        bool canDelete,
        string? packVersion = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(record);
        _owner = owner;
        _canDelete = canDelete;
        Key = record.Key;
        DisplayName = record.DisplayName;
        SchemaLabel = record.SchemaLabel;
        PromptFile = record.PromptFile;
        PackId = record.PackId ?? string.Empty;
        PackVersion = (packVersion ?? string.Empty).Trim();
        _isActive = record.IsActive;

        EditCommand = new RelayCommand(
            () => _ = _owner.BeginEditAsync(this),
            () => CanEdit);
        DuplicateCommand = new RelayCommand(
            () => _ = _owner.DuplicateAsync(this),
            () => CanDuplicate);
        DeleteCommand = new RelayCommand(
            () => _owner.RequestDelete(this),
            () => CanDeleteCommand);
        ConfirmDeleteCommand = new AsyncRelayCommand(
            () => _owner.ConfirmDeleteAsync(this),
            () => CanConfirmDelete);
        CancelDeleteCommand = new RelayCommand(
            () => _owner.CancelDelete(this),
            () => CanCancelDelete);
    }

    public string Key { get; }

    public string KeyTooltip => $"Key: {Key}";

    public string DisplayName { get; }

    public string SchemaLabel { get; }

    public string PromptFile { get; }

    public string PackId { get; }

    public string PackVersion { get; }

    public bool HasPackBadge => !string.IsNullOrWhiteSpace(PackId);

    public string PackBadgeText => string.IsNullOrWhiteSpace(PackVersion)
        ? "Pack"
        : $"Pack \u00b7 v{PackVersion}";

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (SetProperty(ref _isEditing, value))
            {
                NotifyCommands();
            }
        }
    }

    public bool IsConfirmingDelete
    {
        get => _isConfirmingDelete;
        set
        {
            if (SetProperty(ref _isConfirmingDelete, value))
            {
                NotifyCommands();
            }
        }
    }

    public bool CanDelete => _canDelete && !_owner.HasUnsavedChanges;

    public bool CanEdit => _owner.IsAvailable
        && !_owner.IsBusy
        && !_owner.IsEditLoading
        && !IsEditing
        && !_owner.IsSwitchBlockedByUnsavedChanges(Key);

    public bool CanDuplicate =>
        _owner.IsAvailable
        && !_owner.IsBusy
        && !_owner.HasUnsavedChanges;

    public bool CanConfirmDelete => _owner.IsAvailable && !_owner.IsBusy && CanDelete && IsConfirmingDelete;

    public bool CanCancelDelete => _owner.IsAvailable && !_owner.IsBusy && IsConfirmingDelete;

    public string DeleteDisabledTooltip => !_canDelete
        ? "At least one profile is required"
        : "Save or Revert unsaved changes first";

    public string DeleteTooltip => CanDelete ? "Delete this profile" : DeleteDisabledTooltip;

    public string EditTooltip => IsEditing
        ? "This profile is already open for editing"
        : _owner.IsSwitchBlockedByUnsavedChanges(Key)
            ? ProfileManagerViewModel.UnsavedSwitchBlockedMessage
            : "Edit name and prompt";

    public string ErrorMessage
    {
        get => _errorMessage;
        set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _errorMessage, next))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => ErrorMessage.Length > 0;

    private bool CanDeleteCommand => _owner.IsAvailable && !_owner.IsBusy && CanDelete;

    public RelayCommand EditCommand { get; }

    public RelayCommand DuplicateCommand { get; }

    public RelayCommand DeleteCommand { get; }

    public AsyncRelayCommand ConfirmDeleteCommand { get; }

    public RelayCommand CancelDeleteCommand { get; }

    public void NotifyCommands()
    {
        EditCommand?.NotifyCanExecuteChanged();
        DuplicateCommand?.NotifyCanExecuteChanged();
        DeleteCommand?.NotifyCanExecuteChanged();
        ConfirmDeleteCommand?.NotifyCanExecuteChanged();
        CancelDeleteCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanDuplicate));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanConfirmDelete));
        OnPropertyChanged(nameof(CanCancelDelete));
        OnPropertyChanged(nameof(DeleteTooltip));
        OnPropertyChanged(nameof(EditTooltip));
    }
}
