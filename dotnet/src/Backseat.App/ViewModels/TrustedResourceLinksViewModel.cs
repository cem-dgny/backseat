using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Profiles;

namespace Backseat.App.ViewModels;

/// <summary>
/// Represents a single parsed site entry from the active profile's trusted resource links.
/// </summary>
public sealed class TrustedSiteItemViewModel
{
    public TrustedSiteItemViewModel(
        string url,
        string host,
        string displayTitle,
        string description,
        int sourceLineIndex,
        string rawLine,
        bool isFirst,
        Action<TrustedSiteItemViewModel> onOpen,
        Func<TrustedSiteItemViewModel, Task> onRemove)
    {
        Url = url;
        Host = host;
        DisplayTitle = displayTitle;
        Description = description;
        SourceLineIndex = sourceLineIndex;
        RawLine = rawLine;
        IsFirst = isFirst;
        OpenCommand = new RelayCommand(() => onOpen(this));
        RemoveCommand = new AsyncRelayCommand(() => onRemove(this));
    }

    public string Url { get; }

    public string Host { get; }

    public string DisplayTitle { get; }

    public string Description { get; }

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    public bool ShowHostSubtitle =>
        !string.Equals(DisplayTitle, Host, StringComparison.OrdinalIgnoreCase);

    public int SourceLineIndex { get; }

    public bool IsFirst { get; }

    internal string RawLine { get; }

    public RelayCommand OpenCommand { get; }

    public AsyncRelayCommand RemoveCommand { get; }

    public string OpenAutomationName => $"Open {DisplayTitle}";

    public string OpenTooltip => $"Open {Url}";

    public string RemoveAutomationName => $"Remove {DisplayTitle}";

    public string RemoveTooltip => "Remove this site";
}

/// <summary>
/// ViewModel for viewing and editing per-game trusted sites backed by RESOURCES.md.
/// </summary>
public sealed class TrustedResourceLinksViewModel : ObservableObject, IDisposable
{
    private readonly TrustedResourceLinksStore? _store;
    private readonly Func<string, string, Task>? _onSaved;
    private readonly IUiDispatcher? _dispatcher;
    private readonly Action<string> _openUrl;

    private string _profileKey = string.Empty;
    private string _displayName = string.Empty;
    private string _content = string.Empty;
    private string _savedContent = string.Empty;
    private bool _isDefault = true;
    private bool _hasShippedDefaults;
    private string _statusText = string.Empty;
    private string _errorMessage = string.Empty;
    private string _newSiteUrl = string.Empty;
    private string _newSiteNote = string.Empty;
    private string _addSiteErrorText = string.Empty;
    private bool _isEditingRawList;
    private bool _isSavingInternal;
    private bool _isPoe2Profile = true;
    private bool _disposed;

    public TrustedResourceLinksViewModel(
        TrustedResourceLinksStore? store = null,
        Func<string, string, Task>? onSaved = null,
        IUiDispatcher? dispatcher = null,
        Action<string>? openUrl = null)
    {
        _store = store;
        _onSaved = onSaved;
        _dispatcher = dispatcher;
        _openUrl = openUrl ?? DefaultOpenUrl;

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave);
        ResetToDefaultCommand = new AsyncRelayCommand(ResetToDefaultAsync, () => CanResetToDefault);
        DiscardChangesCommand = new RelayCommand(DiscardChanges, () => CanDiscard);
        AddSiteCommand = new AsyncRelayCommand(AddSiteAsync, () => CanAddSite);
        ToggleRawListCommand = new RelayCommand(ToggleRawList, () => IsAvailable);

        if (_store is not null)
        {
            _store.ResourceLinksChanged += OnResourceLinksChanged;
        }
    }

    public ObservableCollection<TrustedSiteItemViewModel> Sites { get; } = [];

    public bool HasSites => Sites.Count > 0;

    public bool IsStructuredListVisible => IsAvailable && !_isEditingRawList;

    public bool ShowEmptySitesState => IsAvailable && !_isEditingRawList && Sites.Count == 0;

    public bool IsEditingRawList
    {
        get => _isEditingRawList;
        set
        {
            if (!SetProperty(ref _isEditingRawList, value))
            {
                return;
            }

            if (!value)
            {
                RebuildSites();
            }

            OnPropertyChanged(nameof(IsStructuredListVisible));
            OnPropertyChanged(nameof(ShowEmptySitesState));
            OnPropertyChanged(nameof(ShowStructuredStatus));
            OnPropertyChanged(nameof(ShowStructuredError));
            OnPropertyChanged(nameof(RawListToggleText));
        }
    }

    public string RawListToggleText =>
        _isEditingRawList ? "Back to list view" : "Edit raw list";

    public string NewSiteUrl
    {
        get => _newSiteUrl;
        set
        {
            string next = value ?? string.Empty;
            if (!SetProperty(ref _newSiteUrl, next))
            {
                return;
            }

            if (!string.IsNullOrEmpty(_addSiteErrorText))
            {
                AddSiteErrorText = string.Empty;
            }
        }
    }

    public string NewSiteNote
    {
        get => _newSiteNote;
        set => SetProperty(ref _newSiteNote, value ?? string.Empty);
    }

    public string AddSiteErrorText
    {
        get => _addSiteErrorText;
        private set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _addSiteErrorText, next))
            {
                OnPropertyChanged(nameof(HasAddSiteError));
            }
        }
    }

    public bool HasAddSiteError => !string.IsNullOrWhiteSpace(_addSiteErrorText);

    public bool CanAddSite => IsAvailable;

    public string ProfileKey
    {
        get => _profileKey;
        private set
        {
            if (SetProperty(ref _profileKey, value))
            {
                OnPropertyChanged(nameof(IsStateless));
                OnPropertyChanged(nameof(IsAvailable));
                OnPropertyChanged(nameof(ShowUnavailableNotice));
                OnPropertyChanged(nameof(IsStructuredListVisible));
                OnPropertyChanged(nameof(ShowEmptySitesState));
                OnPropertyChanged(nameof(ShowStructuredStatus));
                OnPropertyChanged(nameof(ShowStructuredError));
                OnPropertyChanged(nameof(ActiveLinkCount));
                OnPropertyChanged(nameof(SummaryText));
                NotifyCommandState();
            }
        }
    }

    public string DisplayName
    {
        get => _displayName;
        private set => SetProperty(ref _displayName, value);
    }

    public string Content
    {
        get => _content;
        set
        {
            string next = value ?? string.Empty;
            if (!SetProperty(ref _content, next))
            {
                return;
            }

            if (!string.IsNullOrEmpty(_statusText))
            {
                StatusText = string.Empty;
            }

            if (!string.IsNullOrEmpty(_errorMessage))
            {
                ErrorMessage = string.Empty;
            }

            RebuildSites();
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(ActiveLinkCount));
            OnPropertyChanged(nameof(SummaryText));
            NotifyCommandState();
        }
    }

    public bool IsStateless => ProfilePolicies.IsStateless(_profileKey);

    public bool IsPoe2Profile => _isPoe2Profile;

    public string NewSiteUrlPlaceholder => _isPoe2Profile
        ? "e.g. poe2db.tw"
        : "e.g. wiki.example.com";

    public bool IsAvailable => _store is not null && !IsStateless;

    public bool ShowUnavailableNotice => _store is null && !IsStateless;

    public bool IsDirty =>
        IsAvailable
        && !string.Equals(
            NormalizeLineEndings(_content),
            NormalizeLineEndings(_savedContent),
            StringComparison.Ordinal);

    public bool IsDefault
    {
        get => _isDefault;
        private set
        {
            if (SetProperty(ref _isDefault, value))
            {
                NotifyCommandState();
            }
        }
    }

    public bool HasShippedDefaults
    {
        get => _hasShippedDefaults;
        private set => SetProperty(ref _hasShippedDefaults, value);
    }

    public int ActiveLinkCount =>
        IsStateless || _store is null
            ? 0
            : TrustedResourceLinksStore.ExtractActiveLines(_content).Count;

    public string SummaryText => IsStateless
        ? "Stateless"
        : ActiveLinkCount switch
        {
            <= 0 => "No sites",
            1 => "1 site",
            _ => string.Create(CultureInfo.InvariantCulture, $"{ActiveLinkCount} sites"),
        };

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (SetProperty(ref _statusText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasStatusText));
                OnPropertyChanged(nameof(ShowStructuredStatus));
            }
        }
    }

    public bool HasStatusText => !string.IsNullOrWhiteSpace(_statusText);

    public bool ShowStructuredStatus => IsStructuredListVisible && HasStatusText;

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _errorMessage, next))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(ShowStructuredError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(_errorMessage);

    public bool ShowStructuredError => IsStructuredListVisible && HasError;

    public bool CanSave => IsAvailable && IsDirty;

    public bool CanResetToDefault => IsAvailable && (!IsDefault || IsDirty);

    public bool CanDiscard => IsAvailable && IsDirty;

    public AsyncRelayCommand SaveCommand { get; }

    public AsyncRelayCommand ResetToDefaultCommand { get; }

    public RelayCommand DiscardChangesCommand { get; }

    public AsyncRelayCommand AddSiteCommand { get; }

    public RelayCommand ToggleRawListCommand { get; }

    public void LoadForProfile(string profileKey, string? displayName = null, string? memorySchema = null)
    {
        string key = (profileKey ?? string.Empty).Trim();
        string resolvedName = string.IsNullOrWhiteSpace(displayName) ? key : displayName.Trim();

        _profileKey = key;
        _displayName = resolvedName;
        _isPoe2Profile = GameCoachingFocusCatalog.IsPoe2(key, resolvedName, memorySchema);
        _statusText = string.Empty;
        _errorMessage = string.Empty;
        _newSiteUrl = string.Empty;
        _newSiteNote = string.Empty;
        _addSiteErrorText = string.Empty;
        _isEditingRawList = false;

        if (_store is null || ProfilePolicies.IsStateless(key))
        {
            _savedContent = string.Empty;
            _content = string.Empty;
            _isDefault = true;
            _hasShippedDefaults = false;
        }
        else
        {
            try
            {
                TrustedResourceLinksDocument doc = _store.Read(key, resolvedName);
                _savedContent = doc.Content;
                _content = doc.Content;
                _isDefault = doc.IsDefault;
                _hasShippedDefaults = doc.HasShippedDefaults;
            }
            catch (Exception ex) when (IsHandledStoreError(ex))
            {
                _savedContent = string.Empty;
                _content = string.Empty;
                _isDefault = true;
                _hasShippedDefaults = TrustedResourceLinksStore.HasShippedDefaultLinks(key);
                _errorMessage = FormatError(ex);
            }
        }

        RebuildSites();
        NotifyAllProperties();
    }

    public Task AddSiteAsync()
    {
        if (!IsAvailable || _store is null)
        {
            return Task.CompletedTask;
        }

        AddSiteErrorText = string.Empty;
        ErrorMessage = string.Empty;
        StatusText = string.Empty;

        if (!TryNormalizeSiteUrl(_newSiteUrl, out Uri? uri, out string validationError) || uri is null)
        {
            AddSiteErrorText = validationError;
            return Task.CompletedTask;
        }

        string note = CollapseWhitespace(_newSiteNote);
        string entryLine = note.Length == 0
            ? $"- {uri.AbsoluteUri}"
            : $"- {uri.AbsoluteUri} - {note}";

        string nextContent = AppendLineLosslessly(_content, entryLine);
        if (!TrySaveContentSync(nextContent, out TrustedResourceLinksDocument? doc, out string saveError)
            || doc is null)
        {
            AddSiteErrorText = saveError;
            return Task.CompletedTask;
        }

        _newSiteUrl = string.Empty;
        _newSiteNote = string.Empty;
        _addSiteErrorText = string.Empty;
        ApplySavedDocument(doc, "Saved");
        OnPropertyChanged(nameof(NewSiteUrl));
        OnPropertyChanged(nameof(NewSiteNote));
        OnPropertyChanged(nameof(AddSiteErrorText));
        OnPropertyChanged(nameof(HasAddSiteError));
        return InvokeOnSavedSafelyAsync(_profileKey, doc.Content);
    }

    public void RemoveSite(TrustedSiteItemViewModel item)
    {
        _ = RemoveSiteAsync(item);
    }

    public Task RemoveSiteAsync(TrustedSiteItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!IsAvailable || _store is null)
        {
            return Task.CompletedTask;
        }

        ErrorMessage = string.Empty;
        StatusText = string.Empty;

        string? nextContent = RemoveLineLosslessly(_content, item.SourceLineIndex, item.RawLine);
        if (nextContent is null)
        {
            RebuildSites();
            return Task.CompletedTask;
        }

        if (!TrySaveContentSync(nextContent, out TrustedResourceLinksDocument? doc, out string saveError)
            || doc is null)
        {
            ErrorMessage = saveError;
            return Task.CompletedTask;
        }

        ApplySavedDocument(doc, "Saved");
        return InvokeOnSavedSafelyAsync(_profileKey, doc.Content);
    }

    public void ToggleRawList()
    {
        if (!IsAvailable)
        {
            return;
        }

        IsEditingRawList = !_isEditingRawList;
    }

    public Task SaveAsync()
    {
        if (!CanSave || _store is null)
        {
            return Task.CompletedTask;
        }

        ErrorMessage = string.Empty;
        StatusText = string.Empty;

        if (!TrySaveContentSync(_content, out TrustedResourceLinksDocument? doc, out string saveError)
            || doc is null)
        {
            ErrorMessage = saveError;
            return Task.CompletedTask;
        }

        ApplySavedDocument(doc, "Saved");
        return InvokeOnSavedSafelyAsync(_profileKey, doc.Content);
    }

    public Task ResetToDefaultAsync()
    {
        if (!CanResetToDefault || _store is null)
        {
            return Task.CompletedTask;
        }

        ErrorMessage = string.Empty;
        AddSiteErrorText = string.Empty;
        StatusText = string.Empty;

        TrustedResourceLinksDocument doc;
        _isSavingInternal = true;
        try
        {
            doc = _store.ResetToDefault(_profileKey, _displayName);
        }
        catch (Exception ex) when (IsHandledStoreError(ex))
        {
            ErrorMessage = FormatError(ex);
            return Task.CompletedTask;
        }
        finally
        {
            _isSavingInternal = false;
        }

        ApplySavedDocument(doc, "Restored default sites");
        return InvokeOnSavedSafelyAsync(_profileKey, doc.Content);
    }

    public void DiscardChanges()
    {
        if (!CanDiscard)
        {
            return;
        }

        _content = _savedContent;
        _errorMessage = string.Empty;
        _statusText = string.Empty;

        RebuildSites();
        OnPropertyChanged(nameof(Content));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(ActiveLinkCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowStructuredError));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasStatusText));
        OnPropertyChanged(nameof(ShowStructuredStatus));
        NotifyCommandState();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_store is not null)
        {
            _store.ResourceLinksChanged -= OnResourceLinksChanged;
        }
    }

    private bool TrySaveContentSync(
        string content,
        out TrustedResourceLinksDocument? document,
        out string errorMessage)
    {
        document = null;
        errorMessage = string.Empty;
        if (_store is null)
        {
            errorMessage = "Trusted sites storage is not available.";
            return false;
        }

        _isSavingInternal = true;
        try
        {
            document = _store.Save(_profileKey, content, _displayName);
            return true;
        }
        catch (Exception ex) when (IsHandledStoreError(ex))
        {
            errorMessage = FormatError(ex);
            return false;
        }
        finally
        {
            _isSavingInternal = false;
        }
    }

    private void RebuildSites()
    {
        Sites.Clear();
        if (!IsAvailable || string.IsNullOrWhiteSpace(_content))
        {
            OnPropertyChanged(nameof(HasSites));
            OnPropertyChanged(nameof(ShowEmptySitesState));
            return;
        }

        string normalized = NormalizeLineEndings(_content);
        string[] lines = normalized.Split('\n');
        var parsed = new List<(string Url, string Host, string Title, string Description, int LineIndex, string RawLine)>();

        for (int index = 0; index < lines.Length; index++)
        {
            string rawLine = lines[index];
            if (TryParseSiteLine(rawLine, out string url, out string host, out string title, out string description))
            {
                parsed.Add((url, host, title, description, index, rawLine));
            }
        }

        for (int index = 0; index < parsed.Count; index++)
        {
            var entry = parsed[index];
            Sites.Add(new TrustedSiteItemViewModel(
                entry.Url,
                entry.Host,
                entry.Title,
                entry.Description,
                entry.LineIndex,
                entry.RawLine,
                isFirst: index == 0,
                onOpen: OpenSite,
                onRemove: RemoveSiteAsync));
        }

        OnPropertyChanged(nameof(HasSites));
        OnPropertyChanged(nameof(ShowEmptySitesState));
    }

    private void OpenSite(TrustedSiteItemViewModel item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.Url))
        {
            return;
        }

        if (!Uri.TryCreate(item.Url, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return;
        }

        try
        {
            _openUrl(uri.AbsoluteUri);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Failed to open trusted site URL: {ex.Message}");
        }
    }

    private void OnResourceLinksChanged(TrustedResourceLinksDocument doc)
    {
        if (_disposed || _isSavingInternal || doc is null)
        {
            return;
        }

        if (_dispatcher is not null && !_dispatcher.CheckAccess())
        {
            try
            {
                _dispatcher.BeginInvoke(() => ApplyExternalDocument(doc));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Failed to dispatch trusted resource links update: {ex.Message}");
            }

            return;
        }

        ApplyExternalDocument(doc);
    }

    private void ApplyExternalDocument(TrustedResourceLinksDocument doc)
    {
        if (_disposed || _isSavingInternal)
        {
            return;
        }

        if (!string.Equals(doc.ProfileKey, _profileKey, StringComparison.OrdinalIgnoreCase) || IsDirty)
        {
            return;
        }

        _savedContent = doc.Content;
        _content = doc.Content;
        _isDefault = doc.IsDefault;
        _hasShippedDefaults = doc.HasShippedDefaults;
        _errorMessage = string.Empty;

        RebuildSites();
        OnPropertyChanged(nameof(Content));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(HasShippedDefaults));
        OnPropertyChanged(nameof(ActiveLinkCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowStructuredError));
        NotifyCommandState();
    }

    private void ApplySavedDocument(TrustedResourceLinksDocument doc, string statusText)
    {
        _savedContent = doc.Content;
        _content = doc.Content;
        _isDefault = doc.IsDefault;
        _hasShippedDefaults = doc.HasShippedDefaults;
        _errorMessage = string.Empty;
        _statusText = statusText;

        RebuildSites();
        OnPropertyChanged(nameof(Content));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(HasShippedDefaults));
        OnPropertyChanged(nameof(ActiveLinkCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowStructuredError));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasStatusText));
        OnPropertyChanged(nameof(ShowStructuredStatus));
        NotifyCommandState();
    }

    private async Task InvokeOnSavedSafelyAsync(string profileKey, string content)
    {
        if (_onSaved is null)
        {
            return;
        }

        try
        {
            await _onSaved(profileKey, content).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Trusted resource links onSaved callback failed: {ex.Message}");
        }
    }

    private void NotifyAllProperties()
    {
        OnPropertyChanged(nameof(ProfileKey));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Content));
        OnPropertyChanged(nameof(IsStateless));
        OnPropertyChanged(nameof(IsPoe2Profile));
        OnPropertyChanged(nameof(NewSiteUrlPlaceholder));
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(ShowUnavailableNotice));
        OnPropertyChanged(nameof(IsStructuredListVisible));
        OnPropertyChanged(nameof(ShowEmptySitesState));
        OnPropertyChanged(nameof(IsEditingRawList));
        OnPropertyChanged(nameof(RawListToggleText));
        OnPropertyChanged(nameof(NewSiteUrl));
        OnPropertyChanged(nameof(NewSiteNote));
        OnPropertyChanged(nameof(AddSiteErrorText));
        OnPropertyChanged(nameof(HasAddSiteError));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(HasShippedDefaults));
        OnPropertyChanged(nameof(HasSites));
        OnPropertyChanged(nameof(ActiveLinkCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasStatusText));
        OnPropertyChanged(nameof(ShowStructuredStatus));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowStructuredError));
        NotifyCommandState();
    }

    private void NotifyCommandState()
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanResetToDefault));
        OnPropertyChanged(nameof(CanDiscard));
        OnPropertyChanged(nameof(CanAddSite));
        SaveCommand.NotifyCanExecuteChanged();
        ResetToDefaultCommand.NotifyCanExecuteChanged();
        DiscardChangesCommand.NotifyCanExecuteChanged();
        AddSiteCommand.NotifyCanExecuteChanged();
        ToggleRawListCommand.NotifyCanExecuteChanged();
    }

    private static bool TryParseSiteLine(
        string rawLine,
        out string url,
        out string host,
        out string title,
        out string description)
    {
        url = string.Empty;
        host = string.Empty;
        title = string.Empty;
        description = string.Empty;

        string trimmed = rawLine.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#'))
        {
            return false;
        }

        string body = trimmed;
        if (body.StartsWith("- ", StringComparison.Ordinal) || body.StartsWith("* ", StringComparison.Ordinal))
        {
            body = body[2..].Trim();
        }

        if (body.Length == 0)
        {
            return false;
        }

        string urlPart;
        string rawDescription;
        int dashSeparator = body.IndexOf(" - ", StringComparison.Ordinal);
        if (dashSeparator > 0)
        {
            urlPart = body[..dashSeparator].Trim();
            rawDescription = body[(dashSeparator + 3)..].Trim();
        }
        else
        {
            int firstSpace = body.IndexOfAny([' ', '\t']);
            if (firstSpace > 0)
            {
                urlPart = body[..firstSpace].Trim();
                rawDescription = body[(firstSpace + 1)..].Trim();
            }
            else
            {
                urlPart = body;
                rawDescription = string.Empty;
            }
        }

        if (!Uri.TryCreate(urlPart, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !IsValidHost(uri.Host))
        {
            return false;
        }

        url = urlPart;
        host = StripWwwPrefix(uri.Host);

        if (rawDescription.Length == 0)
        {
            title = host;
            description = string.Empty;
            return true;
        }

        if (rawDescription.EndsWith(')'))
        {
            int openParen = rawDescription.IndexOf(" (", StringComparison.Ordinal);
            if (openParen > 0)
            {
                string titleCandidate = rawDescription[..openParen].Trim();
                string detailCandidate = rawDescription[(openParen + 2)..^1].Trim();
                if (titleCandidate.Length > 0 && detailCandidate.Length > 0)
                {
                    title = titleCandidate;
                    description = detailCandidate;
                    return true;
                }
            }
        }

        title = host;
        description = rawDescription;
        return true;
    }

    private bool TryNormalizeSiteUrl(string? input, out Uri? uri, out string errorMessage)
    {
        uri = null;
        string trimmed = (input ?? string.Empty).Trim();
        string exampleHost = _isPoe2Profile ? "poe2db.tw" : "wiki.example.com";
        if (trimmed.Length == 0)
        {
            errorMessage = $"Enter a site address (for example, {exampleHost}).";
            return false;
        }

        if (trimmed.IndexOfAny([' ', '\t', '\r', '\n']) >= 0)
        {
            errorMessage = "Enter a valid website address without spaces.";
            return false;
        }

        string candidate;
        int schemeSeparator = trimmed.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparator >= 0)
        {
            string scheme = trimmed[..schemeSeparator];
            if (!string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = $"Use an https:// site address (for example, https://{exampleHost}).";
                return false;
            }

            candidate = trimmed;
        }
        else
        {
            int slashIndex = trimmed.IndexOf('/');
            int colonIndex = trimmed.IndexOf(':');
            if (colonIndex >= 0 && (slashIndex < 0 || colonIndex < slashIndex))
            {
                errorMessage = $"Use an https:// site address (for example, https://{exampleHost}).";
                return false;
            }

            candidate = "https://" + trimmed;
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? parsed)
            || !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !IsValidHost(parsed.Host))
        {
            errorMessage = $"Enter a valid website address (for example, {exampleHost}).";
            return false;
        }

        uri = parsed;
        errorMessage = string.Empty;
        return true;
    }

    private static bool IsValidHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.IndexOfAny([' ', '\t', '\r', '\n']) >= 0)
        {
            return false;
        }

        UriHostNameType hostType = Uri.CheckHostName(host);
        if (hostType == UriHostNameType.Unknown)
        {
            return false;
        }

        if (hostType == UriHostNameType.Dns)
        {
            if (!host.Contains('.', StringComparison.Ordinal)
                || host.StartsWith('.')
                || host.EndsWith('.')
                || host.Contains("..", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string AppendLineLosslessly(string currentContent, string newLine)
    {
        string normalized = NormalizeLineEndings(currentContent);
        if (normalized.Length == 0)
        {
            return newLine + "\n";
        }

        return normalized.EndsWith('\n')
            ? normalized + newLine + "\n"
            : normalized + "\n" + newLine + "\n";
    }

    private static string? RemoveLineLosslessly(string currentContent, int sourceLineIndex, string rawLine)
    {
        string normalized = NormalizeLineEndings(currentContent);
        bool hadTrailingNewline = normalized.EndsWith('\n');
        string withoutFinalNewline = hadTrailingNewline ? normalized[..^1] : normalized;
        List<string> lines = withoutFinalNewline.Length == 0
            ? []
            : [.. withoutFinalNewline.Split('\n')];

        int targetIndex = -1;
        if (sourceLineIndex >= 0
            && sourceLineIndex < lines.Count
            && string.Equals(lines[sourceLineIndex], rawLine, StringComparison.Ordinal))
        {
            targetIndex = sourceLineIndex;
        }
        else
        {
            targetIndex = lines.FindIndex(line => string.Equals(line, rawLine, StringComparison.Ordinal));
        }

        if (targetIndex < 0)
        {
            return null;
        }

        lines.RemoveAt(targetIndex);
        if (lines.Count == 0)
        {
            return string.Empty;
        }

        string rejoined = string.Join('\n', lines);
        return hadTrailingNewline ? rejoined + "\n" : rejoined;
    }

    private static string StripWwwPrefix(string host) =>
        host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && host.Length > 4
            ? host[4..]
            : host;

    private static string CollapseWhitespace(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static void DefaultOpenUrl(string url)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = url,
            UseShellExecute = true,
        });
    }

    private static bool IsHandledStoreError(Exception ex) =>
        ex is ArgumentException
            or IOException
            or MemoryOpError
            or InvalidOperationException
            or UnauthorizedAccessException;

    private static string FormatError(Exception ex) =>
        string.IsNullOrWhiteSpace(ex.Message)
            ? RelativeTimeFormatter.ErrorText(ex)
            : ex.Message;

    private static string NormalizeLineEndings(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
}
