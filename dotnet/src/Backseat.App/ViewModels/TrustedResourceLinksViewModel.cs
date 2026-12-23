using System.Diagnostics;
using System.Globalization;
using System.IO;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;

namespace Backseat.App.ViewModels;

/// <summary>
/// ViewModel for viewing and editing per-game trusted resource links (RESOURCES.md).
/// </summary>
public sealed class TrustedResourceLinksViewModel : ObservableObject, IDisposable
{
    private readonly TrustedResourceLinksStore? _store;
    private readonly Func<string, string, Task>? _onSaved;
    private readonly IUiDispatcher? _dispatcher;

    private string _profileKey = string.Empty;
    private string _displayName = string.Empty;
    private string _content = string.Empty;
    private string _savedContent = string.Empty;
    private bool _isDefault = true;
    private bool _hasShippedDefaults;
    private string _statusText = string.Empty;
    private string _errorMessage = string.Empty;
    private bool _isSavingInternal;
    private bool _disposed;

    public TrustedResourceLinksViewModel(
        TrustedResourceLinksStore? store = null,
        Func<string, string, Task>? onSaved = null,
        IUiDispatcher? dispatcher = null)
    {
        _store = store;
        _onSaved = onSaved;
        _dispatcher = dispatcher;

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave);
        ResetToDefaultCommand = new AsyncRelayCommand(ResetToDefaultAsync, () => CanResetToDefault);
        DiscardChangesCommand = new RelayCommand(DiscardChanges, () => CanDiscard);

        if (_store is not null)
        {
            _store.ResourceLinksChanged += OnResourceLinksChanged;
        }
    }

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

            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(ActiveLinkCount));
            OnPropertyChanged(nameof(SummaryText));
            NotifyCommandState();
        }
    }

    public bool IsStateless => ProfilePolicies.IsStateless(_profileKey);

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
            <= 0 => "None",
            1 => "1 link",
            _ => string.Create(CultureInfo.InvariantCulture, $"{ActiveLinkCount} links"),
        };

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value ?? string.Empty);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _errorMessage, next))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(_errorMessage);

    public bool CanSave => IsAvailable && IsDirty;

    public bool CanResetToDefault => IsAvailable && (!IsDefault || IsDirty);

    public bool CanDiscard => IsAvailable && IsDirty;

    public AsyncRelayCommand SaveCommand { get; }

    public AsyncRelayCommand ResetToDefaultCommand { get; }

    public RelayCommand DiscardChangesCommand { get; }

    public void LoadForProfile(string profileKey, string? displayName = null)
    {
        string key = (profileKey ?? string.Empty).Trim();
        string resolvedName = string.IsNullOrWhiteSpace(displayName) ? key : displayName.Trim();

        _profileKey = key;
        _displayName = resolvedName;
        _statusText = string.Empty;
        _errorMessage = string.Empty;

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

        NotifyAllProperties();
    }

    public async Task SaveAsync()
    {
        if (!CanSave || _store is null)
        {
            return;
        }

        ErrorMessage = string.Empty;
        StatusText = string.Empty;

        TrustedResourceLinksDocument doc;
        _isSavingInternal = true;
        try
        {
            doc = _store.Save(_profileKey, _content, _displayName);
        }
        catch (Exception ex) when (IsHandledStoreError(ex))
        {
            ErrorMessage = FormatError(ex);
            return;
        }
        finally
        {
            _isSavingInternal = false;
        }

        ApplySavedDocument(doc, "Saved");
        await InvokeOnSavedSafelyAsync(_profileKey, doc.Content).ConfigureAwait(true);
    }

    public async Task ResetToDefaultAsync()
    {
        if (!CanResetToDefault || _store is null)
        {
            return;
        }

        ErrorMessage = string.Empty;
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
            return;
        }
        finally
        {
            _isSavingInternal = false;
        }

        string status = doc.HasShippedDefaults
            ? "Restored default links"
            : "Reset to starter template";
        ApplySavedDocument(doc, status);
        await InvokeOnSavedSafelyAsync(_profileKey, doc.Content).ConfigureAwait(true);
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

        OnPropertyChanged(nameof(Content));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(ActiveLinkCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(StatusText));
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

        OnPropertyChanged(nameof(Content));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(HasShippedDefaults));
        OnPropertyChanged(nameof(ActiveLinkCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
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

        OnPropertyChanged(nameof(Content));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(HasShippedDefaults));
        OnPropertyChanged(nameof(ActiveLinkCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(StatusText));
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
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(ShowUnavailableNotice));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(HasShippedDefaults));
        OnPropertyChanged(nameof(ActiveLinkCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        NotifyCommandState();
    }

    private void NotifyCommandState()
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanResetToDefault));
        OnPropertyChanged(nameof(CanDiscard));
        SaveCommand.NotifyCanExecuteChanged();
        ResetToDefaultCommand.NotifyCanExecuteChanged();
        DiscardChangesCommand.NotifyCanExecuteChanged();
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
