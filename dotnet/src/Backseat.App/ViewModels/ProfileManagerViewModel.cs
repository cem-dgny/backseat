using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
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

    private readonly IProfileManager? _manager;
    private readonly IUiDispatcher? _dispatcher;
    private readonly ToastService? _toasts;
    private readonly Action<string, string>? _onPersonalizeNewProfile;
    private readonly Action<string>? _onDismissNewProfilePrompt;
    private readonly TrustedResourceLinksStore? _resourceLinksStore;
    private readonly Func<string, string, Task>? _onResourceLinksSaved;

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
    private bool _isEditLoading;
    private string? _editError;

    public ProfileManagerViewModel(
        IProfileManager? manager,
        IUiDispatcher? dispatcher = null,
        ToastService? toasts = null,
        Action<string, string>? onPersonalizeNewProfile = null,
        Action<string>? onDismissNewProfilePrompt = null,
        TrustedResourceLinksStore? resourceLinksStore = null,
        Func<string, string, Task>? onResourceLinksSaved = null)
    {
        _manager = manager;
        _dispatcher = dispatcher;
        _toasts = toasts;
        _onPersonalizeNewProfile = onPersonalizeNewProfile;
        _onDismissNewProfilePrompt = onDismissNewProfilePrompt;
        _resourceLinksStore = resourceLinksStore;
        _onResourceLinksSaved = onResourceLinksSaved;

        ToggleNewProfileCommand = new RelayCommand(ToggleNewProfile, () => IsAvailable && !IsBusy);
        CancelNewProfileCommand = new RelayCommand(CancelNewProfile, () => IsCreatingProfile && !IsBusy);
        ToggleAdvancedCommand = new RelayCommand(ToggleAdvanced, () => IsAvailable && !IsBusy);
        CreateProfileCommand = new AsyncRelayCommand(
            CreateProfileAsync,
            () => IsAvailable && IsCreatingProfile && !IsBusy);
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

    public bool HasEditingProfile => EditingKey is not null;

    public string EditDisplayName
    {
        get => _editDisplayName;
        set => SetProperty(ref _editDisplayName, value ?? string.Empty);
    }

    public string EditPromptContent
    {
        get => _editPromptContent;
        set => SetProperty(ref _editPromptContent, value ?? string.Empty);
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
        EndEdit();
        IReadOnlyList<ProfileRecord> records = _manager?.List() ?? [];
        bool canDelete = records.Count > 1;
        Profiles.Clear();
        foreach (ProfileRecord record in records)
        {
            Profiles.Add(new ProfileRowViewModel(this, record, canDelete));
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
            var row = new ProfileRowViewModel(this, record, canDelete);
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

            await OnUiAsync(() =>
            {
                if (_editingRow is not null && !ReferenceEquals(_editingRow, row))
                {
                    _editingRow.IsEditing = false;
                }

                EditingKey = row.Key;
                _editingRow = row;
                row.IsEditing = true;
                EditDisplayName = snapshot.DisplayName;
                EditPromptContent = snapshot.Content;
                _editResourceLinksOriginal = linksDoc?.Content ?? string.Empty;
                _editResourceLinksContent = _editResourceLinksOriginal;
                _editResourceLinksHint = string.Empty;
                EditError = null;
                OnPropertyChanged(nameof(EditResourceLinksContent));
                OnPropertyChanged(nameof(EditResourceLinksHint));
                OnPropertyChanged(nameof(HasEditResourceLinksHint));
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
                    EditError = $"{TrustedResourceLinksStore.FileName} must be at most {TrustedResourceLinksStore.MaxBytes} bytes.")
                    .ConfigureAwait(true);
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
        EditError = null;
        OnPropertyChanged(nameof(EditResourceLinksContent));
        OnPropertyChanged(nameof(EditResourceLinksHint));
        OnPropertyChanged(nameof(HasEditResourceLinksHint));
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
        OnPropertyChanged(nameof(HasEditingProfile));
        OnPropertyChanged(nameof(ShowEditResourceLinks));
        OnPropertyChanged(nameof(CanResetEditResourceLinks));
        SaveEditCommand?.NotifyCanExecuteChanged();
        RevertEditCommand?.NotifyCanExecuteChanged();
        ResetEditResourceLinksCommand?.NotifyCanExecuteChanged();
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

    public ProfileRowViewModel(ProfileManagerViewModel owner, ProfileRecord record, bool canDelete)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(record);
        _owner = owner;
        _canDelete = canDelete;
        Key = record.Key;
        DisplayName = record.DisplayName;
        SchemaLabel = record.SchemaLabel;
        PromptFile = record.PromptFile;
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

    public bool CanDelete => _canDelete;

    public bool CanEdit => _owner.IsAvailable && !_owner.IsBusy && !_owner.IsEditLoading && !IsEditing;

    public bool CanDuplicate => _owner.IsAvailable && !_owner.IsBusy;

    public bool CanConfirmDelete => _owner.IsAvailable && !_owner.IsBusy && CanDelete && IsConfirmingDelete;

    public bool CanCancelDelete => _owner.IsAvailable && !_owner.IsBusy && IsConfirmingDelete;

    public string DeleteDisabledTooltip => "At least one profile is required";

    public string DeleteTooltip => CanDelete ? "Delete this profile" : DeleteDisabledTooltip;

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
        OnPropertyChanged(nameof(CanConfirmDelete));
        OnPropertyChanged(nameof(CanCancelDelete));
        OnPropertyChanged(nameof(DeleteTooltip));
    }
}
