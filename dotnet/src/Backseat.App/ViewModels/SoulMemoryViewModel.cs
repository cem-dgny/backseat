using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;

namespace Backseat.App.ViewModels;

public sealed class MemoryFileEntryViewModel : ObservableObject
{
    private int _lineCount;
    private bool _isVirtual;
    private string? _firstHeading;

    public MemoryFileEntryViewModel(MemoryFileEntry source, bool isVirtual = false, string? firstHeading = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        RelativePath = source.RelativePath;
        Kind = source.Kind;
        DisplayName = source.DisplayName;
        SizeBytes = source.SizeBytes;
        _lineCount = source.LineCount;
        UpdatedAt = source.UpdatedAt;
        _isVirtual = isVirtual;
        _firstHeading = string.IsNullOrWhiteSpace(firstHeading) ? null : firstHeading.Trim();
    }

    public string RelativePath { get; }

    public string Kind { get; }

    public string DisplayName { get; }

    public long SizeBytes { get; private set; }

    public string UpdatedAt { get; private set; }

    public string? FirstHeading => _firstHeading;

    public bool IsVirtual => _isVirtual;

    public bool IsIndex => string.Equals(Kind, "index", StringComparison.Ordinal);

    public bool IsJournal => string.Equals(Kind, "journal", StringComparison.Ordinal);

    public bool IsTopic => string.Equals(Kind, "topic", StringComparison.Ordinal);

    public int LineCount
    {
        get => _lineCount;
        set
        {
            if (SetProperty(ref _lineCount, value))
            {
                OnPropertyChanged(nameof(PickerLabel));
                OnPropertyChanged(nameof(AutomationName));
            }
        }
    }

    public string IconName => Kind switch
    {
        "index" => "IconBook",
        "journal" => "IconClock",
        _ => "IconFile",
    };

    public string RowLabel => MemoryDisplayFormatter.FormatEntryTitle(ToEntry(), _firstHeading);

    public string PickerLabel => MemoryDisplayFormatter.FormatPickerLabel(ToEntry(), LineCount, _firstHeading);

    public string AutomationName => RowLabel;

    public static MemoryFileEntryViewModel CreateVirtualIndex(int lineCount)
    {
        return new MemoryFileEntryViewModel(
            new MemoryFileEntry
            {
                RelativePath = "MEMORY.md",
                Kind = "index",
                DisplayName = "MEMORY.md",
                LineCount = lineCount,
            },
            isVirtual: true);
    }

    internal MemoryFileEntry ToEntry()
    {
        return new MemoryFileEntry
        {
            RelativePath = RelativePath,
            Kind = Kind,
            DisplayName = DisplayName,
            SizeBytes = SizeBytes,
            LineCount = _lineCount,
            UpdatedAt = UpdatedAt,
        };
    }

    internal void SetFirstHeading(string? firstHeading)
    {
        string? normalized = string.IsNullOrWhiteSpace(firstHeading) ? null : firstHeading.Trim();
        if (string.Equals(_firstHeading, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _firstHeading = normalized;
        OnPropertyChanged(nameof(FirstHeading));
        OnPropertyChanged(nameof(RowLabel));
        OnPropertyChanged(nameof(PickerLabel));
        OnPropertyChanged(nameof(AutomationName));
    }

    internal void MarkReal()
    {
        if (!_isVirtual)
        {
            return;
        }

        _isVirtual = false;
        OnPropertyChanged(nameof(IsVirtual));
    }

    internal void UpdateMetadata(long sizeBytes, int lineCount, string updatedAt)
    {
        SizeBytes = sizeBytes;
        UpdatedAt = updatedAt;
        LineCount = lineCount;
    }
}

public sealed class MemoryFactItemViewModel : ObservableObject
{
    private readonly Action<MemoryFactItemViewModel, string>? _saveEdit;
    private string _date;
    private string _text;
    private string _editDraftText;
    private bool _isEditing;

    public MemoryFactItemViewModel(
        MemoryFactLine source,
        Action<MemoryFactItemViewModel> forget,
        Action<MemoryFactItemViewModel, string>? saveEdit = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(forget);
        _saveEdit = saveEdit;
        _date = source.Date;
        _text = source.Text;
        _editDraftText = source.Text;
        ForgetCommand = new RelayCommand(() => forget(this));
        BeginEditCommand = new RelayCommand(BeginEdit, () => _saveEdit is not null && !_isEditing);
        SaveEditCommand = new RelayCommand(SaveEdit, () => _saveEdit is not null && _isEditing);
        CancelEditCommand = new RelayCommand(CancelEdit, () => _isEditing);
    }

    public string Date => _date;

    public string Text => _text;

    public string RawLine => $"- {_date} {_text}";

    public string ForgetAutomationName => $"Delete key fact: {_text}";

    public string EditAutomationName => $"Edit key fact: {_text}";

    public bool IsEditing
    {
        get => _isEditing;
        private set
        {
            if (SetProperty(ref _isEditing, value))
            {
                OnPropertyChanged(nameof(IsViewing));
                ((RelayCommand)BeginEditCommand).NotifyCanExecuteChanged();
                ((RelayCommand)SaveEditCommand).NotifyCanExecuteChanged();
                ((RelayCommand)CancelEditCommand).NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsViewing => !_isEditing;

    public string EditDraftText
    {
        get => _editDraftText;
        set => SetProperty(ref _editDraftText, value ?? string.Empty);
    }

    public ICommand ForgetCommand { get; }

    public ICommand BeginEditCommand { get; }

    public ICommand SaveEditCommand { get; }

    public ICommand CancelEditCommand { get; }

    private void BeginEdit()
    {
        EditDraftText = _text;
        IsEditing = true;
    }

    private void SaveEdit()
    {
        _saveEdit?.Invoke(this, _editDraftText);
    }

    internal void CancelEdit()
    {
        EditDraftText = _text;
        IsEditing = false;
    }

    internal void CompleteEdit(string date, string text)
    {
        _date = date;
        _text = text;
        _editDraftText = text;
        OnPropertyChanged(nameof(Date));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(RawLine));
        OnPropertyChanged(nameof(ForgetAutomationName));
        OnPropertyChanged(nameof(EditAutomationName));
        OnPropertyChanged(nameof(EditDraftText));
        IsEditing = false;
    }
}

public sealed class MemoryJournalEntryViewModel
{
    public MemoryJournalEntryViewModel(string date, string text)
    {
        Date = date;
        Text = text;
    }

    public string Date { get; }

    public string Text { get; }

    public string RawLine => $"- {Date} {Text}";
}

public sealed class MemorySearchResultViewModel
{
    public MemorySearchResultViewModel(MemorySearchHit hit, Action<string> open)
    {
        ArgumentNullException.ThrowIfNull(hit);
        ArgumentNullException.ThrowIfNull(open);
        RelativePath = hit.RelativePath;
        LineNumber = hit.LineNumber;
        Snippet = hit.Snippet;
        FileLabel = MemoryDisplayFormatter.FormatSearchHitLocation(hit);
        MetaText = FileLabel;
        OpenCommand = new RelayCommand(() => open(hit.RelativePath));
        AutomationName = $"Open matching note in {FileLabel}";
    }

    public string RelativePath { get; }

    public int LineNumber { get; }

    public string Snippet { get; }

    public string FileLabel { get; }

    public string MetaText { get; }

    public string AutomationName { get; }

    public ICommand OpenCommand { get; }
}

public sealed class SoulFocusOptionViewModel : ObservableObject
{
    private bool _isSelected;

    public SoulFocusOptionViewModel(string label, Action<SoulFocusOptionViewModel> toggle)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(toggle);
        Label = label;
        ToggleCommand = new RelayCommand(() => toggle(this));
    }

    public string Label { get; }

    public string AutomationName => Label;

    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    public ICommand ToggleCommand { get; }
}

/// <summary>
/// Orca-style Soul and Memory surface state: calm overview rows that swap
/// in-place to the owner-only Soul editor or the per-game two-tier memory
/// browser. Never uses modal dialogs; confirmations are inline two-step.
/// </summary>
public sealed class SoulMemoryViewModel : ObservableObject
{
    private static readonly Regex JournalLineRegex = new(
        @"\A- (\d{4}-\d{2}-\d{2}) (.+)\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IMemoryService? _memory;
    private readonly Func<string> _getProfileKey;
    private readonly SoulStore? _soulStore;
    private readonly Action? _onStartInterview;
    private readonly Func<bool>? _canStartInterview;
    private readonly Action? _onMemoryMutated;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Action<string>? _onOpenMemoryFolder;
    private readonly RelayCommand _openSoulCommand;
    private readonly RelayCommand _openMemoryCommand;
    private readonly RelayCommand _backCommand;
    private readonly RelayCommand _saveSoulCommand;
    private readonly RelayCommand _requestResetSoulCommand;
    private readonly RelayCommand _confirmResetSoulCommand;
    private readonly RelayCommand _cancelResetSoulCommand;
    private readonly RelayCommand<object> _selectSoulToneCommand;
    private readonly RelayCommand<object> _selectSoulReplyLengthCommand;
    private readonly RelayCommand<object> _selectSoulSpoilerGuardCommand;
    private readonly RelayCommand _toggleRawSoulEditorCommand;
    private readonly RelayCommand _openSoulFileCommand;
    private readonly RelayCommand _addFactCommand;
    private readonly RelayCommand _saveTopicCommand;
    private readonly RelayCommand _beginEditTopicNoteCommand;
    private readonly RelayCommand _cancelEditTopicNoteCommand;
    private readonly RelayCommand _toggleRawTopicMarkdownCommand;
    private readonly RelayCommand _openMemoryFolderCommand;
    private readonly RelayCommand _requestDeleteTopicCommand;
    private readonly RelayCommand _confirmDeleteTopicCommand;
    private readonly RelayCommand _cancelDeleteTopicCommand;
    private readonly RelayCommand _beginCreateTopicCommand;
    private readonly RelayCommand _createTopicCommand;
    private readonly RelayCommand _cancelCreateTopicCommand;
    private readonly RelayCommand _addJournalEntryCommand;
    private readonly RelayCommand _clearSearchCommand;
    private readonly RelayCommand _startInterviewCommand;

    private string _profileKey;
    private bool _isSoulOpen;
    private bool _isMemoryOpen;
    private string _soulSavedContent = "";
    private string _soulDraftText = "";
    private string _soulError = "";
    private bool _isConfirmingResetSoul;
    private bool _isEditingRawSoul;
    private bool _isApplyingStructuredSoul;
    private bool _isSyncingSoulStyle;
    private SoulTone _selectedSoulTone = SoulTone.CalmDirect;
    private SoulReplyLength _selectedSoulReplyLength = SoulReplyLength.ShortVoice;
    private SoulSpoilerGuard _selectedSoulSpoilerGuard = SoulSpoilerGuard.LightHints;
    private string _soulCustomInstructions = "";
    private readonly List<string> _extraSoulFocusAreas = [];
    private int _memoryFileCount;
    private bool _indexExists;
    private MemoryFileEntryViewModel? _selectedFile;
    private bool _suppressSelection;
    private readonly List<MemoryFactLine> _factLines = [];
    private string _newFactText = "";
    private string _memoryError = "";
    private string _memoryStatusText = "";
    private string _selectedTopicDraftText = "";
    private string _topicSavedContent = "";
    private bool _suppressTopicDraft;
    private bool _isEditingTopicNote;
    private bool _isViewingRawTopicMarkdown;
    private bool _isConfirmingDeleteTopic;
    private bool _isCreatingTopic;
    private string _newTopicSlug = "";
    private string _newJournalEntryText = "";
    private string _searchQuery = "";
    private string _lastFingerprint = "";

    public SoulMemoryViewModel(
        IMemoryService? memory,
        Func<string> getProfileKey,
        SoulStore? soulStore = null,
        Action? onStartInterview = null,
        Func<bool>? canStartInterview = null,
        Action? onMemoryMutated = null,
        Func<DateTimeOffset>? utcNow = null,
        Action<string>? onOpenMemoryFolder = null)
    {
        ArgumentNullException.ThrowIfNull(getProfileKey);
        _memory = memory;
        _getProfileKey = getProfileKey;
        _soulStore = soulStore;
        _onStartInterview = onStartInterview;
        _canStartInterview = canStartInterview;
        _onMemoryMutated = onMemoryMutated;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _onOpenMemoryFolder = onOpenMemoryFolder;
        _profileKey = NormalizeProfileKey(getProfileKey());

        _openSoulCommand = new RelayCommand(OpenSoul);
        _openMemoryCommand = new RelayCommand(OpenMemory);
        _backCommand = new RelayCommand(Back, () => !IsOverview);
        _saveSoulCommand = new RelayCommand(SaveSoul, () => _soulStore is not null);
        _requestResetSoulCommand = new RelayCommand(
            RequestResetSoul,
            () => _soulStore is not null && !_isConfirmingResetSoul);
        _confirmResetSoulCommand = new RelayCommand(
            ConfirmResetSoul,
            () => _soulStore is not null && _isConfirmingResetSoul);
        _cancelResetSoulCommand = new RelayCommand(
            CancelResetSoul,
            () => _isConfirmingResetSoul);
        _selectSoulToneCommand = new RelayCommand<object>(SelectSoulToneParameter);
        _selectSoulReplyLengthCommand = new RelayCommand<object>(SelectSoulReplyLengthParameter);
        _selectSoulSpoilerGuardCommand = new RelayCommand<object>(SelectSoulSpoilerGuardParameter);
        _toggleRawSoulEditorCommand = new RelayCommand(ToggleRawSoulEditor);
        _openSoulFileCommand = new RelayCommand(OpenSoulFile, () => HasOpenSoulFile);
        SoulFocusOptions = Array.AsReadOnly(
            SoulStyleCodec.KnownFocusAreas
                .Select(area => new SoulFocusOptionViewModel(area, ToggleSoulFocusOption))
                .ToArray());
        _addFactCommand = new RelayCommand(AddFact, () => _memory is not null);
        _saveTopicCommand = new RelayCommand(SaveTopic, () => _memory is not null && IsMemoryTopicSelected);
        _beginEditTopicNoteCommand = new RelayCommand(
            BeginEditTopicNote,
            () => _memory is not null && IsMemoryTopicSelected && !_isEditingTopicNote && !_isViewingRawTopicMarkdown);
        _cancelEditTopicNoteCommand = new RelayCommand(
            CancelEditTopicNote,
            () => IsMemoryTopicSelected && (_isEditingTopicNote || _isViewingRawTopicMarkdown));
        _toggleRawTopicMarkdownCommand = new RelayCommand(
            ToggleRawTopicMarkdown,
            () => _memory is not null && IsMemoryTopicSelected);
        _openMemoryFolderCommand = new RelayCommand(
            OpenMemoryFolder,
            () => HasOpenMemoryFolder);
        _requestDeleteTopicCommand = new RelayCommand(
            RequestDeleteTopic,
            () => _memory is not null && IsMemoryTopicSelected && !_isConfirmingDeleteTopic);
        _confirmDeleteTopicCommand = new RelayCommand(
            ConfirmDeleteTopic,
            () => _memory is not null && IsMemoryTopicSelected && _isConfirmingDeleteTopic);
        _cancelDeleteTopicCommand = new RelayCommand(
            CancelDeleteTopic,
            () => _isConfirmingDeleteTopic);
        _beginCreateTopicCommand = new RelayCommand(
            BeginCreateTopic,
            () => _memory is not null && !_isCreatingTopic);
        _createTopicCommand = new RelayCommand(CreateTopic, () => _memory is not null && _isCreatingTopic);
        _cancelCreateTopicCommand = new RelayCommand(CancelCreateTopic, () => _isCreatingTopic);
        _addJournalEntryCommand = new RelayCommand(
            AddJournalEntry,
            () => _memory is not null && IsMemoryJournalSelected);
        _clearSearchCommand = new RelayCommand(ClearSearch, () => HasSearchQuery);
        _startInterviewCommand = new RelayCommand(
            () => _onStartInterview?.Invoke(),
            () => _onStartInterview is not null && (_canStartInterview?.Invoke() ?? true));

        LoadSoulFromStore();
    }

    public bool IsOverview => !_isSoulOpen && !_isMemoryOpen;

    public bool IsSoulOpen
    {
        get => _isSoulOpen;
        private set
        {
            if (SetProperty(ref _isSoulOpen, value))
            {
                OnPropertyChanged(nameof(IsOverview));
                NotifyViewState();
            }
        }
    }

    public bool IsMemoryOpen
    {
        get => _isMemoryOpen;
        private set
        {
            if (SetProperty(ref _isMemoryOpen, value))
            {
                OnPropertyChanged(nameof(IsOverview));
                NotifyViewState();
            }
        }
    }

    public string SoulSubtitle => "Coach personality and guardrails";

    public int MemoryFileCount => _memoryFileCount;

    public string MemoryFileCountText => MemoryDisplayFormatter.FormatNoteCount(_memoryFileCount);

    public string SoulDraftText
    {
        get => _soulDraftText;
        set
        {
            string next = value ?? string.Empty;
            if (!SetProperty(ref _soulDraftText, next))
            {
                return;
            }

            if (_soulError.Length > 0)
            {
                SoulError = string.Empty;
            }

            if (!_isApplyingStructuredSoul && !_isSyncingSoulStyle)
            {
                SyncSoulStyleFromDraft(preserveCustomInstructionsRaw: false);
            }

            NotifySoulDerived();
        }
    }

    public SoulTone SelectedSoulTone
    {
        get => _selectedSoulTone;
        set
        {
            if (value == SoulTone.Custom)
            {
                return;
            }

            if (!SetProperty(ref _selectedSoulTone, value))
            {
                return;
            }

            NotifySoulToneProperties();
            ApplyStructuredSoulChange();
        }
    }

    public bool IsSoulToneCalmDirect => _selectedSoulTone == SoulTone.CalmDirect;

    public bool IsSoulToneHypeFriendly => _selectedSoulTone == SoulTone.HypeFriendly;

    public bool IsSoulToneDryTactical => _selectedSoulTone == SoulTone.DryTactical;

    public bool IsSoulToneCustom => _selectedSoulTone == SoulTone.Custom;

    public SoulReplyLength SelectedSoulReplyLength
    {
        get => _selectedSoulReplyLength;
        set
        {
            if (value == SoulReplyLength.Custom)
            {
                return;
            }

            if (!SetProperty(ref _selectedSoulReplyLength, value))
            {
                return;
            }

            NotifySoulReplyLengthProperties();
            ApplyStructuredSoulChange();
        }
    }

    public bool IsSoulReplyLengthShortVoice => _selectedSoulReplyLength == SoulReplyLength.ShortVoice;

    public bool IsSoulReplyLengthBalanced => _selectedSoulReplyLength == SoulReplyLength.Balanced;

    public bool IsSoulReplyLengthDetailed => _selectedSoulReplyLength == SoulReplyLength.Detailed;

    public bool IsSoulReplyLengthCustom => _selectedSoulReplyLength == SoulReplyLength.Custom;

    public SoulSpoilerGuard SelectedSoulSpoilerGuard
    {
        get => _selectedSoulSpoilerGuard;
        set
        {
            if (value == SoulSpoilerGuard.Custom)
            {
                return;
            }

            if (!SetProperty(ref _selectedSoulSpoilerGuard, value))
            {
                return;
            }

            NotifySoulSpoilerGuardProperties();
            ApplyStructuredSoulChange();
        }
    }

    public bool IsSoulSpoilerGuardNoSpoilers => _selectedSoulSpoilerGuard == SoulSpoilerGuard.NoSpoilers;

    public bool IsSoulSpoilerGuardLightHints => _selectedSoulSpoilerGuard == SoulSpoilerGuard.LightHints;

    public bool IsSoulSpoilerGuardFullInfo => _selectedSoulSpoilerGuard == SoulSpoilerGuard.FullInfo;

    public bool IsSoulSpoilerGuardCustom => _selectedSoulSpoilerGuard == SoulSpoilerGuard.Custom;

    public IReadOnlyList<SoulFocusOptionViewModel> SoulFocusOptions { get; }

    public string SoulCustomInstructions
    {
        get => _soulCustomInstructions;
        set
        {
            string next = value ?? string.Empty;
            if (!SetProperty(ref _soulCustomInstructions, next))
            {
                return;
            }

            OnPropertyChanged(nameof(HasSoulCustomInstructions));
            if (!_isSyncingSoulStyle && !_isEditingRawSoul)
            {
                ApplyStructuredSoulChange();
            }
        }
    }

    public bool HasSoulCustomInstructions => !string.IsNullOrEmpty(_soulCustomInstructions);

    public bool IsEditingRawSoul
    {
        get => _isEditingRawSoul;
        private set
        {
            if (!SetProperty(ref _isEditingRawSoul, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsVisualSoulEditorVisible));
            OnPropertyChanged(nameof(RawSoulToggleLabel));
        }
    }

    public bool IsVisualSoulEditorVisible => !_isEditingRawSoul;

    public string RawSoulToggleLabel => _isEditingRawSoul ? "Back to visual editor" : "Edit raw text";

    public bool HasOpenSoulFile => _soulStore is not null && !string.IsNullOrWhiteSpace(_soulStore.SoulPath);

    public SoulStyleState CurrentSoulStyleState => BuildCurrentSoulStyleState();

    public string SoulStyleSummaryText => SoulStyleCodec.FormatSummary(BuildCurrentSoulStyleState(), IsSoulDirty);

    public string SoulError
    {
        get => _soulError;
        private set
        {
            if (SetProperty(ref _soulError, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSoulError));
            }
        }
    }

    public bool HasSoulError => _soulError.Length > 0;

    public bool IsSoulDirty => !string.Equals(_soulDraftText, _soulSavedContent, StringComparison.Ordinal);

    public string SoulStatusText
    {
        get
        {
            if (_soulStore is null)
            {
                return "Read-only for Backseat";
            }

            return IsSoulDirty ? "Unsaved changes" : "Saved";
        }
    }

    public bool IsConfirmingResetSoul
    {
        get => _isConfirmingResetSoul;
        private set
        {
            if (SetProperty(ref _isConfirmingResetSoul, value))
            {
                OnPropertyChanged(nameof(ShowResetSoulButton));
                _requestResetSoulCommand.NotifyCanExecuteChanged();
                _confirmResetSoulCommand.NotifyCanExecuteChanged();
                _cancelResetSoulCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ShowResetSoulButton => !_isConfirmingResetSoul;

    public ObservableCollection<MemoryFileEntryViewModel> Files { get; } = [];

    public MemoryFileEntryViewModel? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (ReferenceEquals(_selectedFile, value))
            {
                return;
            }

            _selectedFile = value;
            OnPropertyChanged();
            if (!_suppressSelection)
            {
                OnSelectionChanged();
            }
        }
    }

    public ObservableCollection<MemoryFactItemViewModel> Facts { get; } = [];

    public string NewFactText
    {
        get => _newFactText;
        set
        {
            if (SetProperty(ref _newFactText, value ?? string.Empty) && _memoryError.Length > 0)
            {
                MemoryError = string.Empty;
            }
        }
    }

    public string MemoryCounterText
    {
        get
        {
            int lines = _factLines.Count;
            long bytes = Encoding.UTF8.GetByteCount(MemoryFileStore.SerializeFacts(_factLines));
            return MemoryDisplayFormatter.FormatFactCounter(
                lines,
                MemoryGuardrails.MaxMemoryLines,
                bytes,
                MemoryGuardrails.MaxMemoryBytes);
        }
    }

    public string MemoryError
    {
        get => _memoryError;
        private set
        {
            if (SetProperty(ref _memoryError, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasMemoryError));
            }
        }
    }

    public bool HasMemoryError => _memoryError.Length > 0;

    public string MemoryStatusText
    {
        get => _memoryStatusText;
        private set => SetProperty(ref _memoryStatusText, value ?? string.Empty);
    }

    public bool IsMemoryIndexSelected => string.Equals(SelectedFile?.Kind, "index", StringComparison.Ordinal);

    public bool IsMemoryTopicSelected => string.Equals(SelectedFile?.Kind, "topic", StringComparison.Ordinal);

    public bool IsMemoryJournalSelected => string.Equals(SelectedFile?.Kind, "journal", StringComparison.Ordinal);

    public bool ShowFactsEmpty => Facts.Count == 0;

    public string SelectedTopicTitle
    {
        get
        {
            MemoryFileEntryViewModel? file = SelectedFile;
            return file is not null && file.IsTopic
                ? MemoryDisplayFormatter.FormatDetailTitle(file.ToEntry(), file.FirstHeading)
                : "";
        }
    }

    public string SelectedTopicSlug => SelectedFile is { IsTopic: true } file ? file.DisplayName : "";

    public bool IsEditingTopicNote
    {
        get => _isEditingTopicNote;
        private set
        {
            if (SetProperty(ref _isEditingTopicNote, value))
            {
                NotifyTopicModeProperties();
            }
        }
    }

    public bool IsViewingRawTopicMarkdown
    {
        get => _isViewingRawTopicMarkdown;
        private set
        {
            if (SetProperty(ref _isViewingRawTopicMarkdown, value))
            {
                NotifyTopicModeProperties();
            }
        }
    }

    public bool IsSelectedTopicEmpty => IsMemoryTopicSelected && string.IsNullOrWhiteSpace(_selectedTopicDraftText);

    public string SelectedTopicReadText => IsMemoryTopicSelected
        ? MemoryDisplayFormatter.StripDuplicateLeadingHeading(_selectedTopicDraftText, SelectedTopicTitle)
        : string.Empty;

    public bool ShowFormattedTopicReadView => IsMemoryTopicSelected && !_isEditingTopicNote && !_isViewingRawTopicMarkdown;

    public bool ShowTopicReadContent => ShowFormattedTopicReadView && !string.IsNullOrWhiteSpace(SelectedTopicReadText);

    public bool ShowTopicEmptyState => ShowFormattedTopicReadView && string.IsNullOrWhiteSpace(SelectedTopicReadText);

    public bool ShowTopicEditButton => ShowFormattedTopicReadView;

    public bool ShowTopicUiEditor => IsMemoryTopicSelected && _isEditingTopicNote && !_isViewingRawTopicMarkdown;

    public bool ShowTopicRawEditor => IsMemoryTopicSelected && _isViewingRawTopicMarkdown;

    public bool ShowTopicSaveControls => IsMemoryTopicSelected && (_isEditingTopicNote || _isViewingRawTopicMarkdown);

    public string RawToggleLabel => _isViewingRawTopicMarkdown ? "Done editing raw text" : "Edit raw text";

    public bool HasOpenMemoryFolder => _onOpenMemoryFolder is not null || ResolveExistingMemoryDirectory() is not null;

    public string SelectedTopicDraftText
    {
        get => _selectedTopicDraftText;
        set
        {
            string next = value ?? string.Empty;
            if (!SetProperty(ref _selectedTopicDraftText, next))
            {
                return;
            }

            OnPropertyChanged(nameof(IsSelectedTopicEmpty));
            OnPropertyChanged(nameof(SelectedTopicReadText));
            OnPropertyChanged(nameof(ShowTopicReadContent));
            OnPropertyChanged(nameof(ShowTopicEmptyState));

            if (!_suppressTopicDraft)
            {
                if (_memoryError.Length > 0)
                {
                    MemoryError = string.Empty;
                }

                if (IsMemoryTopicSelected)
                {
                    OnPropertyChanged(nameof(IsTopicDirty));
                    MemoryStatusText = IsTopicDirty ? "Unsaved changes" : "Saved";
                }
            }
        }
    }

    public bool IsTopicDirty => IsMemoryTopicSelected
        && !string.Equals(_selectedTopicDraftText, _topicSavedContent, StringComparison.Ordinal);

    public bool IsConfirmingDeleteTopic
    {
        get => _isConfirmingDeleteTopic;
        private set
        {
            if (SetProperty(ref _isConfirmingDeleteTopic, value))
            {
                OnPropertyChanged(nameof(ShowDeleteTopicButton));
                _requestDeleteTopicCommand.NotifyCanExecuteChanged();
                _confirmDeleteTopicCommand.NotifyCanExecuteChanged();
                _cancelDeleteTopicCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ShowDeleteTopicButton => !_isConfirmingDeleteTopic;

    public bool IsCreatingTopic
    {
        get => _isCreatingTopic;
        private set
        {
            if (SetProperty(ref _isCreatingTopic, value))
            {
                OnPropertyChanged(nameof(ShowNewTopicButton));
                _beginCreateTopicCommand.NotifyCanExecuteChanged();
                _createTopicCommand.NotifyCanExecuteChanged();
                _cancelCreateTopicCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ShowNewTopicButton => !_isCreatingTopic;

    public string NewTopicSlug
    {
        get => _newTopicSlug;
        set
        {
            if (SetProperty(ref _newTopicSlug, value ?? string.Empty) && _memoryError.Length > 0)
            {
                MemoryError = string.Empty;
            }
        }
    }

    public ObservableCollection<MemoryJournalEntryViewModel> JournalEntries { get; } = [];

    public bool ShowJournalEmpty => JournalEntries.Count == 0;

    public string SelectedJournalTitle
    {
        get
        {
            MemoryFileEntryViewModel? file = SelectedFile;
            return file is not null && file.IsJournal
                ? MemoryDisplayFormatter.FormatDetailTitle(file.ToEntry())
                : "";
        }
    }

    public string NewJournalEntryText
    {
        get => _newJournalEntryText;
        set
        {
            if (SetProperty(ref _newJournalEntryText, value ?? string.Empty) && _memoryError.Length > 0)
            {
                MemoryError = string.Empty;
            }
        }
    }

    public ObservableCollection<MemorySearchResultViewModel> SearchResults { get; } = [];

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (!SetProperty(ref _searchQuery, value ?? string.Empty))
            {
                return;
            }

            OnPropertyChanged(nameof(HasSearchQuery));
            _clearSearchCommand.NotifyCanExecuteChanged();
            RunSearch();
        }
    }

    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(_searchQuery);

    public bool HasSearchResults => SearchResults.Count > 0;

    public bool ShowSearchEmpty => HasSearchQuery && SearchResults.Count == 0;

    public ICommand OpenSoulCommand => _openSoulCommand;

    public ICommand OpenMemoryCommand => _openMemoryCommand;

    public ICommand BackCommand => _backCommand;

    public ICommand SaveSoulCommand => _saveSoulCommand;

    public ICommand RequestResetSoulCommand => _requestResetSoulCommand;

    public ICommand ConfirmResetSoulCommand => _confirmResetSoulCommand;

    public ICommand CancelResetSoulCommand => _cancelResetSoulCommand;

    public ICommand SelectSoulToneCommand => _selectSoulToneCommand;

    public ICommand SelectSoulReplyLengthCommand => _selectSoulReplyLengthCommand;

    public ICommand SelectSoulSpoilerGuardCommand => _selectSoulSpoilerGuardCommand;

    public ICommand ToggleRawSoulEditorCommand => _toggleRawSoulEditorCommand;

    public ICommand OpenSoulFileCommand => _openSoulFileCommand;

    public ICommand AddFactCommand => _addFactCommand;

    public ICommand SaveTopicCommand => _saveTopicCommand;

    public ICommand BeginEditTopicNoteCommand => _beginEditTopicNoteCommand;

    public ICommand CancelEditTopicNoteCommand => _cancelEditTopicNoteCommand;

    public ICommand ToggleRawTopicMarkdownCommand => _toggleRawTopicMarkdownCommand;

    public ICommand OpenMemoryFolderCommand => _openMemoryFolderCommand;

    public ICommand RequestDeleteTopicCommand => _requestDeleteTopicCommand;

    public ICommand ConfirmDeleteTopicCommand => _confirmDeleteTopicCommand;

    public ICommand CancelDeleteTopicCommand => _cancelDeleteTopicCommand;

    public ICommand BeginCreateTopicCommand => _beginCreateTopicCommand;

    public ICommand CreateTopicCommand => _createTopicCommand;

    public ICommand CancelCreateTopicCommand => _cancelCreateTopicCommand;

    public ICommand AddJournalEntryCommand => _addJournalEntryCommand;

    public ICommand StartInterviewCommand => _startInterviewCommand;

    public ICommand ClearSearchCommand => _clearSearchCommand;

    public void NotifyInterviewAvailabilityChanged()
    {
        _startInterviewCommand.NotifyCanExecuteChanged();
    }

    public void ApplyExternalSoulUpdate(string content)
    {
        string next = content ?? string.Empty;
        bool shouldSyncDraft = !IsSoulDirty || string.Equals(_soulDraftText, next, StringComparison.Ordinal);
        _soulSavedContent = next;
        if (shouldSyncDraft)
        {
            _soulDraftText = next;
            OnPropertyChanged(nameof(SoulDraftText));
            SyncSoulStyleFromDraft(preserveCustomInstructionsRaw: false);
            if (_soulError.Length > 0)
            {
                SoulError = string.Empty;
            }
        }

        NotifySoulDerived();
    }

    public bool HandleEscape()
    {
        if (IsOverview)
        {
            return false;
        }

        Back();
        return true;
    }

    public void ApplyMemoryView(MemoryView memory)
    {
        ArgumentNullException.ThrowIfNull(memory);
        string profile = NormalizeProfileKey(
            string.IsNullOrWhiteSpace(memory.Profile) ? _getProfileKey() : memory.Profile);
        bool profileChanged = !string.Equals(profile, _profileKey, StringComparison.Ordinal);
        if (profileChanged)
        {
            ResetProfileState(profile);
        }

        string fingerprint = ComputeFingerprint(memory, profile);
        if (!profileChanged && string.Equals(fingerprint, _lastFingerprint, StringComparison.Ordinal))
        {
            return;
        }

        _lastFingerprint = fingerprint;

        int fileCount = memory.MemoryFiles.Count > 0
            ? memory.MemoryFiles.Count
            : memory.MemoryFacts.Count > 0 ? 1 : 0;
        bool indexExists = memory.MemoryFiles.Any(
            entry => string.Equals(entry.Kind, "index", StringComparison.Ordinal)
                || string.Equals(entry.RelativePath, "MEMORY.md", StringComparison.OrdinalIgnoreCase));
        if (indexExists)
        {
            fileCount = memory.MemoryFiles.Count;
        }

        _memoryFileCount = fileCount;
        _indexExists = indexExists;
        OnPropertyChanged(nameof(MemoryFileCount));
        OnPropertyChanged(nameof(MemoryFileCountText));

        ApplyFacts(memory.MemoryFacts);
        ApplyFiles(memory.MemoryFiles, indexExists);

        if (HasSearchQuery)
        {
            RunSearch();
        }
    }

    private void ResetProfileState(string profile)
    {
        _profileKey = profile;
        _lastFingerprint = "";
        _isConfirmingDeleteTopic = false;
        _isCreatingTopic = false;
        _isEditingTopicNote = false;
        _isViewingRawTopicMarkdown = false;
        _newTopicSlug = "";
        _memoryError = "";
        _memoryStatusText = "";
        _newFactText = "";
        _newJournalEntryText = "";
        _searchQuery = "";
        _topicSavedContent = "";
        _selectedTopicDraftText = "";
        _suppressSelection = true;
        try
        {
            SelectedFile = null;
            Files.Clear();
            Facts.Clear();
            _factLines.Clear();
            JournalEntries.Clear();
            SearchResults.Clear();
        }
        finally
        {
            _suppressSelection = false;
        }

        OnPropertyChanged(nameof(MemoryError));
        OnPropertyChanged(nameof(HasMemoryError));
        OnPropertyChanged(nameof(MemoryStatusText));
        OnPropertyChanged(nameof(NewFactText));
        OnPropertyChanged(nameof(NewJournalEntryText));
        OnPropertyChanged(nameof(NewTopicSlug));
        OnPropertyChanged(nameof(SearchQuery));
        OnPropertyChanged(nameof(HasSearchQuery));
        OnPropertyChanged(nameof(HasSearchResults));
        OnPropertyChanged(nameof(ShowSearchEmpty));
        OnPropertyChanged(nameof(SelectedTopicDraftText));
        OnPropertyChanged(nameof(SelectedTopicTitle));
        OnPropertyChanged(nameof(SelectedTopicSlug));
        OnPropertyChanged(nameof(SelectedJournalTitle));
        OnPropertyChanged(nameof(IsTopicDirty));
        OnPropertyChanged(nameof(HasOpenMemoryFolder));
        NotifyTopicModeProperties();
        OnPropertyChanged(nameof(IsConfirmingDeleteTopic));
        OnPropertyChanged(nameof(ShowDeleteTopicButton));
        OnPropertyChanged(nameof(IsCreatingTopic));
        OnPropertyChanged(nameof(ShowNewTopicButton));
        OnPropertyChanged(nameof(MemoryCounterText));
        OnPropertyChanged(nameof(ShowFactsEmpty));
        OnPropertyChanged(nameof(ShowJournalEmpty));
        NotifySelectionProperties();
        NotifyCommands();
    }

    private void ApplyFacts(IReadOnlyList<MemoryFactLine> facts)
    {
        _factLines.Clear();
        Facts.Clear();
        foreach (MemoryFactLine fact in facts)
        {
            _factLines.Add(fact);
            Facts.Add(new MemoryFactItemViewModel(fact, ForgetFact, SaveEditedFact));
        }

        OnPropertyChanged(nameof(MemoryCounterText));
        OnPropertyChanged(nameof(ShowFactsEmpty));
    }

    private void ApplyFiles(IReadOnlyList<MemoryFileEntry> entries, bool indexExists)
    {
        string? previousPath = _selectedFile?.RelativePath;
        var previousHeadings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (MemoryFileEntryViewModel existing in Files)
        {
            if (existing.IsTopic && !string.IsNullOrEmpty(existing.FirstHeading))
            {
                previousHeadings[existing.RelativePath] = existing.FirstHeading;
            }
        }

        _suppressSelection = true;
        try
        {
            Files.Clear();
            bool addedIndex = false;
            foreach (MemoryFileEntry entry in entries)
            {
                bool isIndex = string.Equals(entry.Kind, "index", StringComparison.Ordinal)
                    || string.Equals(entry.RelativePath, "MEMORY.md", StringComparison.OrdinalIgnoreCase);
                previousHeadings.TryGetValue(entry.RelativePath, out string? knownHeading);
                MemoryFileEntryViewModel item = new(entry, firstHeading: knownHeading);
                if (isIndex)
                {
                    item.LineCount = _factLines.Count;
                    addedIndex = true;
                }

                Files.Add(item);
            }

            if (!addedIndex)
            {
                Files.Insert(0, MemoryFileEntryViewModel.CreateVirtualIndex(_factLines.Count));
            }

            MemoryFileEntryViewModel? restored = previousPath is null
                ? null
                : Files.FirstOrDefault(file => string.Equals(
                    file.RelativePath,
                    previousPath,
                    StringComparison.OrdinalIgnoreCase));
            SelectedFile = restored ?? Files.FirstOrDefault(file => file.IsIndex) ?? Files.FirstOrDefault();
        }
        finally
        {
            _suppressSelection = false;
        }

        NotifySelectionProperties();
        NotifyCommands();
        bool selectionChanged = previousPath is null
            || !string.Equals(previousPath, SelectedFile?.RelativePath, StringComparison.OrdinalIgnoreCase);
        if (selectionChanged)
        {
            OnSelectionChanged();
        }
        else if (IsMemoryJournalSelected)
        {
            LoadSelectedJournal();
        }
    }

    private void OnSelectionChanged()
    {
        if (_memoryError.Length > 0)
        {
            MemoryError = string.Empty;
        }

        IsConfirmingDeleteTopic = false;
        IsCreatingTopic = false;
        _isEditingTopicNote = false;
        _isViewingRawTopicMarkdown = false;
        _newTopicSlug = "";
        OnPropertyChanged(nameof(NewTopicSlug));
        MemoryStatusText = "";

        NotifySelectionProperties();
        NotifyTopicModeProperties();
        NotifyCommands();

        if (IsMemoryTopicSelected)
        {
            LoadSelectedTopic();
        }
        else if (IsMemoryJournalSelected)
        {
            LoadSelectedJournal();
        }
        else
        {
            _topicSavedContent = "";
            SetTopicDraftSilently("");
            JournalEntries.Clear();
            OnPropertyChanged(nameof(ShowJournalEmpty));
        }
    }

    private void LoadSelectedTopic()
    {
        MemoryFileEntryViewModel? file = SelectedFile;
        if (file is null || _memory is null)
        {
            return;
        }

        string content = "";
        try
        {
            content = _memory.ReadMemoryFile(_profileKey, file.RelativePath);
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
        }
        catch (Exception ex)
        {
            MemoryError = $"Could not read note: {ex.Message}";
        }

        _topicSavedContent = content;
        file.SetFirstHeading(MemoryDisplayFormatter.ExtractFirstHeading(content));
        SetTopicDraftSilently(content);
        _isEditingTopicNote = false;
        _isViewingRawTopicMarkdown = false;
        OnPropertyChanged(nameof(SelectedTopicTitle));
        OnPropertyChanged(nameof(IsTopicDirty));
        NotifyTopicModeProperties();
        MemoryStatusText = "Saved";
    }

    private void LoadSelectedJournal()
    {
        MemoryFileEntryViewModel? file = SelectedFile;
        JournalEntries.Clear();
        if (file is not null && _memory is not null)
        {
            try
            {
                string content = _memory.ReadMemoryFile(_profileKey, file.RelativePath);
                foreach (string rawLine in content.Split('\n'))
                {
                    string line = rawLine.TrimEnd('\r').Trim();
                    if (line.Length == 0)
                    {
                        continue;
                    }

                    Match match = JournalLineRegex.Match(line);
                    if (match.Success)
                    {
                        JournalEntries.Add(new MemoryJournalEntryViewModel(
                            match.Groups[1].Value,
                            match.Groups[2].Value.Trim()));
                    }
                    else
                    {
                        JournalEntries.Add(new MemoryJournalEntryViewModel("", line));
                    }
                }
            }
            catch (MemoryOpError ex)
            {
                MemoryError = ex.Message;
            }
            catch (Exception ex)
            {
                MemoryError = $"Could not read session log: {ex.Message}";
            }
        }

        OnPropertyChanged(nameof(ShowJournalEmpty));
    }

    private void SetTopicDraftSilently(string content)
    {
        _suppressTopicDraft = true;
        try
        {
            SelectedTopicDraftText = content;
        }
        finally
        {
            _suppressTopicDraft = false;
        }
    }

    private void OpenSoul()
    {
        SoulError = "";
        if (!IsSoulDirty)
        {
            LoadSoulFromStore();
            SoulError = "";
        }
        IsConfirmingResetSoul = false;
        IsMemoryOpen = false;
        IsSoulOpen = true;
    }

    private void OpenMemory()
    {
        MemoryError = "";
        IsConfirmingDeleteTopic = false;
        IsCreatingTopic = false;
        if (SelectedFile is null && Files.Count > 0)
        {
            _suppressSelection = true;
            try
            {
                SelectedFile = Files.FirstOrDefault(file => file.IsIndex) ?? Files[0];
            }
            finally
            {
                _suppressSelection = false;
            }

            NotifySelectionProperties();
            NotifyCommands();
            OnSelectionChanged();
        }

        IsSoulOpen = false;
        IsMemoryOpen = true;
    }

    private void Back()
    {
        if (IsOverview)
        {
            return;
        }

        IsConfirmingResetSoul = false;
        IsConfirmingDeleteTopic = false;
        IsCreatingTopic = false;
        _newTopicSlug = "";
        OnPropertyChanged(nameof(NewTopicSlug));
        SoulError = "";
        MemoryError = "";
        IsSoulOpen = false;
        IsMemoryOpen = false;
    }

    private void LoadSoulFromStore()
    {
        string content;
        if (_soulStore is not null)
        {
            try
            {
                content = _soulStore.Read().Content;
            }
            catch (Exception ex)
            {
                SoulError = ex.Message;
                content = SoulStore.LoadDefaultTemplate();
            }
        }
        else
        {
            try
            {
                content = SoulStore.LoadDefaultTemplate();
            }
            catch (Exception)
            {
                content = "";
            }
        }

        _soulSavedContent = content;
        _soulDraftText = content;
        OnPropertyChanged(nameof(SoulDraftText));
        SyncSoulStyleFromDraft(preserveCustomInstructionsRaw: false);
        NotifySoulDerived();
    }

    private void SaveSoul()
    {
        if (_soulStore is null)
        {
            SoulError = "Soul is unavailable.";
            return;
        }

        string draft = _soulDraftText;
        try
        {
            SoulDocument saved = _soulStore.Save(draft);
            _soulSavedContent = saved.Content;
            _soulDraftText = saved.Content;
            OnPropertyChanged(nameof(SoulDraftText));
            SyncSoulStyleFromDraft(preserveCustomInstructionsRaw: false);
            SoulError = "";
            NotifySoulDerived();
        }
        catch (MemoryOpError ex)
        {
            SoulError = ex.Message;
        }
        catch (Exception ex)
        {
            SoulError = $"Could not save Soul: {ex.Message}";
        }
    }

    private void RequestResetSoul()
    {
        if (_soulStore is null)
        {
            return;
        }

        SoulError = "";
        IsConfirmingResetSoul = true;
    }

    private void ConfirmResetSoul()
    {
        if (_soulStore is null)
        {
            return;
        }

        try
        {
            SoulDocument reset = _soulStore.ResetToDefault();
            _soulSavedContent = reset.Content;
            _soulDraftText = reset.Content;
            OnPropertyChanged(nameof(SoulDraftText));
            SyncSoulStyleFromDraft(preserveCustomInstructionsRaw: false);
            SoulError = "";
            IsConfirmingResetSoul = false;
            NotifySoulDerived();
        }
        catch (MemoryOpError ex)
        {
            SoulError = ex.Message;
            IsConfirmingResetSoul = false;
        }
        catch (Exception ex)
        {
            SoulError = $"Could not reset Soul: {ex.Message}";
            IsConfirmingResetSoul = false;
        }
    }

    private void CancelResetSoul()
    {
        IsConfirmingResetSoul = false;
    }

    private void SelectSoulToneParameter(object? parameter)
    {
        switch (parameter)
        {
            case SoulTone tone:
                SelectedSoulTone = tone;
                break;
            case string text when Enum.TryParse(text, ignoreCase: true, out SoulTone parsed):
                SelectedSoulTone = parsed;
                break;
        }
    }

    private void SelectSoulReplyLengthParameter(object? parameter)
    {
        switch (parameter)
        {
            case SoulReplyLength length:
                SelectedSoulReplyLength = length;
                break;
            case string text when Enum.TryParse(text, ignoreCase: true, out SoulReplyLength parsed):
                SelectedSoulReplyLength = parsed;
                break;
        }
    }

    private void SelectSoulSpoilerGuardParameter(object? parameter)
    {
        switch (parameter)
        {
            case SoulSpoilerGuard guard:
                SelectedSoulSpoilerGuard = guard;
                break;
            case string text when Enum.TryParse(text, ignoreCase: true, out SoulSpoilerGuard parsed):
                SelectedSoulSpoilerGuard = parsed;
                break;
        }
    }

    private void ToggleSoulFocusOption(SoulFocusOptionViewModel option)
    {
        option.IsSelected = !option.IsSelected;
        ApplyStructuredSoulChange();
    }

    private void ToggleRawSoulEditor()
    {
        if (_isEditingRawSoul)
        {
            SyncSoulStyleFromDraft(preserveCustomInstructionsRaw: false);
            IsEditingRawSoul = false;
            OnPropertyChanged(nameof(SoulStyleSummaryText));
            return;
        }

        IsEditingRawSoul = true;
    }

    private void OpenSoulFile()
    {
        if (_soulStore is null || string.IsNullOrWhiteSpace(_soulStore.SoulPath))
        {
            SoulError = "Soul file is not available yet.";
            return;
        }

        string path = _soulStore.SoulPath;
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{path}\"",
                    UseShellExecute = true,
                });
                return;
            }

            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = directory,
                    UseShellExecute = true,
                });
                return;
            }

            SoulError = "Soul file has not been created yet.";
        }
        catch (Exception ex)
        {
            SoulError = $"Could not open file: {ex.Message}";
        }
    }

    private SoulStyleState BuildCurrentSoulStyleState()
    {
        var selectedFocus = new List<string>(SoulFocusOptions.Count + _extraSoulFocusAreas.Count);
        foreach (SoulFocusOptionViewModel option in SoulFocusOptions)
        {
            if (option.IsSelected)
            {
                selectedFocus.Add(option.Label);
            }
        }

        selectedFocus.AddRange(_extraSoulFocusAreas);
        return new SoulStyleState(
            _selectedSoulTone,
            _selectedSoulReplyLength,
            _selectedSoulSpoilerGuard,
            selectedFocus,
            _soulCustomInstructions);
    }

    private void SyncSoulStyleFromDraft(bool preserveCustomInstructionsRaw)
    {
        _isSyncingSoulStyle = true;
        try
        {
            SoulStyleState parsed = SoulStyleCodec.Parse(_soulDraftText);
            if (SetProperty(ref _selectedSoulTone, parsed.Tone, nameof(SelectedSoulTone)))
            {
                NotifySoulToneProperties();
            }

            if (SetProperty(ref _selectedSoulReplyLength, parsed.ReplyLength, nameof(SelectedSoulReplyLength)))
            {
                NotifySoulReplyLengthProperties();
            }

            if (SetProperty(ref _selectedSoulSpoilerGuard, parsed.SpoilerGuard, nameof(SelectedSoulSpoilerGuard)))
            {
                NotifySoulSpoilerGuardProperties();
            }

            _extraSoulFocusAreas.Clear();
            var knownSet = new HashSet<string>(SoulStyleCodec.KnownFocusAreas, StringComparer.OrdinalIgnoreCase);
            foreach (string area in parsed.FocusAreas)
            {
                if (!knownSet.Contains(area))
                {
                    _extraSoulFocusAreas.Add(area);
                }
            }

            foreach (SoulFocusOptionViewModel option in SoulFocusOptions)
            {
                option.IsSelected = parsed.FocusAreas.Any(
                    area => string.Equals(area, option.Label, StringComparison.OrdinalIgnoreCase));
            }

            if (!preserveCustomInstructionsRaw
                && SetProperty(ref _soulCustomInstructions, parsed.CustomInstructions, nameof(SoulCustomInstructions)))
            {
                OnPropertyChanged(nameof(HasSoulCustomInstructions));
            }
        }
        finally
        {
            _isSyncingSoulStyle = false;
        }
    }

    private void ApplyStructuredSoulChange()
    {
        if (_isSyncingSoulStyle || _isEditingRawSoul)
        {
            return;
        }

        string updated = SoulStyleCodec.Apply(_soulDraftText, BuildCurrentSoulStyleState());
        _isApplyingStructuredSoul = true;
        try
        {
            if (_soulError.Length > 0)
            {
                SoulError = string.Empty;
            }

            if (!string.Equals(_soulDraftText, updated, StringComparison.Ordinal))
            {
                _soulDraftText = updated;
                OnPropertyChanged(nameof(SoulDraftText));
            }

            NotifySoulDerived();
        }
        finally
        {
            _isApplyingStructuredSoul = false;
        }
    }

    private void NotifySoulToneProperties()
    {
        OnPropertyChanged(nameof(IsSoulToneCalmDirect));
        OnPropertyChanged(nameof(IsSoulToneHypeFriendly));
        OnPropertyChanged(nameof(IsSoulToneDryTactical));
        OnPropertyChanged(nameof(IsSoulToneCustom));
    }

    private void NotifySoulReplyLengthProperties()
    {
        OnPropertyChanged(nameof(IsSoulReplyLengthShortVoice));
        OnPropertyChanged(nameof(IsSoulReplyLengthBalanced));
        OnPropertyChanged(nameof(IsSoulReplyLengthDetailed));
        OnPropertyChanged(nameof(IsSoulReplyLengthCustom));
    }

    private void NotifySoulSpoilerGuardProperties()
    {
        OnPropertyChanged(nameof(IsSoulSpoilerGuardNoSpoilers));
        OnPropertyChanged(nameof(IsSoulSpoilerGuardLightHints));
        OnPropertyChanged(nameof(IsSoulSpoilerGuardFullInfo));
        OnPropertyChanged(nameof(IsSoulSpoilerGuardCustom));
    }

    private void AddFact()
    {
        if (_memory is null)
        {
            MemoryError = "Memory is unavailable.";
            return;
        }

        string normalized;
        try
        {
            normalized = MemoryGuardrails.ValidateFactText(NewFactText, "Fact");
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
            return;
        }

        string date = Today();
        try
        {
            _memory.AddMemoryFact(_profileKey, normalized, date, MemoryOrigin.Ui);
            if (!_factLines.Any(line => string.Equals(line.Text, normalized, StringComparison.OrdinalIgnoreCase)))
            {
                var line = new MemoryFactLine { Date = date, Text = normalized };
                _factLines.Insert(0, line);
                Facts.Insert(0, new MemoryFactItemViewModel(line, ForgetFact, SaveEditedFact));
            }

            EnsureIndexEntryReal();
            _newFactText = "";
            OnPropertyChanged(nameof(NewFactText));
            MemoryError = "";
            MemoryStatusText = "Saved";
            OnPropertyChanged(nameof(MemoryCounterText));
            OnPropertyChanged(nameof(ShowFactsEmpty));
            NotifyFileMetadataChanged();
            NotifyMemoryMutated();
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
        }
        catch (Exception ex)
        {
            MemoryError = $"Could not save memory: {ex.Message}";
        }
    }

    private void ForgetFact(MemoryFactItemViewModel item)
    {
        if (_memory is null)
        {
            MemoryError = "Memory is unavailable.";
            return;
        }

        try
        {
            _memory.ForgetMemoryFact(_profileKey, item.Text, MemoryOrigin.Ui);
            int index = _factLines.FindIndex(line => string.Equals(line.Text, item.Text, StringComparison.Ordinal));
            if (index >= 0)
            {
                _factLines.RemoveAt(index);
            }

            Facts.Remove(item);
            MemoryError = "";
            MemoryStatusText = "Key fact deleted";
            OnPropertyChanged(nameof(MemoryCounterText));
            OnPropertyChanged(nameof(ShowFactsEmpty));
            MemoryFileEntryViewModel? indexFile = Files.FirstOrDefault(file => file.IsIndex);
            indexFile?.LineCount = _factLines.Count;
            NotifyFileMetadataChanged();
            NotifyMemoryMutated();
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
        }
        catch (Exception ex)
        {
            MemoryError = $"Could not delete key fact: {ex.Message}";
        }
    }

    private void SaveEditedFact(MemoryFactItemViewModel item, string rawDraft)
    {
        if (_memory is null)
        {
            MemoryError = "Saved notes are unavailable.";
            return;
        }

        string normalized;
        try
        {
            normalized = MemoryGuardrails.ValidateFactText(rawDraft, "Key fact");
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
            return;
        }

        if (string.Equals(normalized, item.Text, StringComparison.Ordinal))
        {
            item.CancelEdit();
            MemoryError = "";
            return;
        }

        if (_factLines.Any(line =>
                !string.Equals(line.Text, item.Text, StringComparison.Ordinal)
                && string.Equals(line.Text, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            MemoryError = "That key fact is already saved.";
            return;
        }

        string date = Today();
        try
        {
            _memory.ReplaceMemoryFact(_profileKey, item.Text, normalized, date, MemoryOrigin.Ui);
            int index = _factLines.FindIndex(line => string.Equals(line.Text, item.Text, StringComparison.Ordinal));
            if (index >= 0)
            {
                _factLines[index] = new MemoryFactLine { Date = date, Text = normalized };
            }

            item.CompleteEdit(date, normalized);
            MemoryError = "";
            MemoryStatusText = "Saved";
            OnPropertyChanged(nameof(MemoryCounterText));
            NotifyFileMetadataChanged();
            NotifyMemoryMutated();
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
        }
        catch (Exception ex)
        {
            MemoryError = $"Could not update key fact: {ex.Message}";
        }
    }

    private void EnsureIndexEntryReal()
    {
        MemoryFileEntryViewModel? indexFile = Files.FirstOrDefault(file => file.IsIndex);
        if (indexFile is not null)
        {
            indexFile.LineCount = _factLines.Count;
        }

        if (_indexExists)
        {
            return;
        }

        _indexExists = true;
        _memoryFileCount++;
        indexFile?.MarkReal();
        OnPropertyChanged(nameof(MemoryFileCount));
        OnPropertyChanged(nameof(MemoryFileCountText));
    }

    private void NotifyFileMetadataChanged()
    {
        MemoryFileEntryViewModel? indexFile = Files.FirstOrDefault(file => file.IsIndex);
        if (indexFile is not null)
        {
            indexFile.UpdateMetadata(
                Encoding.UTF8.GetByteCount(MemoryFileStore.SerializeFacts(_factLines)),
                _factLines.Count,
                _utcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        }
    }

    private void SaveTopic()
    {
        if (_memory is null)
        {
            MemoryError = "Saved notes are unavailable.";
            return;
        }

        string slug = SelectedTopicSlug;
        if (slug.Length == 0)
        {
            MemoryError = "Select a note first.";
            return;
        }

        string content;
        try
        {
            content = MemoryGuardrails.ValidateTopicContent(SelectedTopicDraftText, "Note content");
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
            return;
        }

        try
        {
            _memory.WriteMemoryTopic(_profileKey, slug, content, MemoryOrigin.Ui);
            _topicSavedContent = content;
            if (!string.Equals(_selectedTopicDraftText, content, StringComparison.Ordinal))
            {
                SetTopicDraftSilently(content);
            }

            MemoryFileEntryViewModel? file = SelectedFile;
            file?.SetFirstHeading(MemoryDisplayFormatter.ExtractFirstHeading(content));
            file?.UpdateMetadata(
                Encoding.UTF8.GetByteCount(content),
                CountLines(content),
                _utcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            _isEditingTopicNote = false;
            _isViewingRawTopicMarkdown = false;
            OnPropertyChanged(nameof(SelectedTopicTitle));
            OnPropertyChanged(nameof(IsTopicDirty));
            NotifyTopicModeProperties();
            MemoryError = "";
            MemoryStatusText = "Saved";
            NotifyMemoryMutated();
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
        }
        catch (Exception ex)
        {
            MemoryError = $"Could not save note: {ex.Message}";
        }
    }

    private void BeginEditTopicNote()
    {
        if (_memory is null || !IsMemoryTopicSelected)
        {
            return;
        }

        MemoryError = "";
        _isViewingRawTopicMarkdown = false;
        _isEditingTopicNote = true;
        NotifyTopicModeProperties();
    }

    private void CancelEditTopicNote()
    {
        SetTopicDraftSilently(_topicSavedContent);
        _isEditingTopicNote = false;
        _isViewingRawTopicMarkdown = false;
        MemoryError = "";
        OnPropertyChanged(nameof(IsTopicDirty));
        NotifyTopicModeProperties();
        MemoryStatusText = "Saved";
    }

    private void ToggleRawTopicMarkdown()
    {
        if (_memory is null || !IsMemoryTopicSelected)
        {
            return;
        }

        MemoryError = "";
        _isViewingRawTopicMarkdown = !_isViewingRawTopicMarkdown;
        _isEditingTopicNote = false;
        NotifyTopicModeProperties();
    }

    private void OpenMemoryFolder()
    {
        string? directory = ResolveMemoryDirectoryCandidate();
        if (_onOpenMemoryFolder is not null)
        {
            _onOpenMemoryFolder(directory ?? string.Empty);
            return;
        }

        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            MemoryError = "Saved notes folder is not available yet.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = directory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MemoryError = $"Could not open folder: {ex.Message}";
        }
    }

    private void RequestDeleteTopic()
    {
        if (!IsMemoryTopicSelected)
        {
            return;
        }

        MemoryError = "";
        IsConfirmingDeleteTopic = true;
    }

    private void ConfirmDeleteTopic()
    {
        if (_memory is null || SelectedFile is not { IsTopic: true } file)
        {
            IsConfirmingDeleteTopic = false;
            return;
        }

        string slug = file.DisplayName;
        try
        {
            _memory.RemoveMemoryTopic(_profileKey, slug, MemoryOrigin.Ui);
            IsConfirmingDeleteTopic = false;
            _suppressSelection = true;
            try
            {
                Files.Remove(file);
                SelectedFile = Files.FirstOrDefault(item => item.IsIndex) ?? Files.FirstOrDefault();
            }
            finally
            {
                _suppressSelection = false;
            }

            if (_memoryFileCount > 0)
            {
                _memoryFileCount--;
            }

            OnPropertyChanged(nameof(MemoryFileCount));
            OnPropertyChanged(nameof(MemoryFileCountText));
            MemoryError = "";
            MemoryStatusText = "Note deleted";
            _topicSavedContent = "";
            SetTopicDraftSilently("");
            NotifySelectionProperties();
            NotifyCommands();
            OnSelectionChanged();
            MemoryStatusText = "Note deleted";
            NotifyMemoryMutated();
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
            IsConfirmingDeleteTopic = false;
        }
        catch (Exception ex)
        {
            MemoryError = $"Could not delete note: {ex.Message}";
            IsConfirmingDeleteTopic = false;
        }
    }

    private void CancelDeleteTopic()
    {
        IsConfirmingDeleteTopic = false;
    }

    private void BeginCreateTopic()
    {
        if (_memory is null)
        {
            MemoryError = "Memory is unavailable.";
            return;
        }

        MemoryError = "";
        _newTopicSlug = "";
        OnPropertyChanged(nameof(NewTopicSlug));
        IsCreatingTopic = true;
    }

    private void CreateTopic()
    {
        if (_memory is null)
        {
            MemoryError = "Saved notes are unavailable.";
            return;
        }

        string rawTitle = NewTopicSlug.Trim();
        string slug = MemoryDisplayFormatter.SlugifyTitle(rawTitle);
        if (slug.Length == 0)
        {
            MemoryError = "Enter a note title with letters or numbers.";
            return;
        }

        try
        {
            slug = MemoryGuardrails.ValidateSlug(slug, "Note title");
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
            return;
        }

        string relativePath = slug + ".md";
        if (Files.Any(file => string.Equals(file.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase)))
        {
            MemoryError = $"A note called '{rawTitle}' already exists.";
            return;
        }

        string seededContent = $"# {rawTitle}\n\n";
        try
        {
            seededContent = MemoryGuardrails.ValidateTopicContent(seededContent, "Note title");
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
            return;
        }

        try
        {
            _memory.WriteMemoryTopic(_profileKey, slug, seededContent, MemoryOrigin.Ui);
            string heading = MemoryDisplayFormatter.ExtractFirstHeading(seededContent) ?? rawTitle;
            var entry = new MemoryFileEntry
            {
                RelativePath = relativePath,
                Kind = "topic",
                DisplayName = slug,
                SizeBytes = Encoding.UTF8.GetByteCount(seededContent),
                LineCount = CountLines(seededContent),
                UpdatedAt = _utcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            };
            var item = new MemoryFileEntryViewModel(entry, firstHeading: heading);
            MemoryFileEntryViewModel? existing = Files.FirstOrDefault(
                file => string.Equals(file.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase));
            bool addedLocally = existing is null;
            _suppressSelection = true;
            try
            {
                if (addedLocally)
                {
                    Files.Add(item);
                    existing = item;
                }
                else
                {
                    existing?.SetFirstHeading(heading);
                }

                SelectedFile = existing;
            }
            finally
            {
                _suppressSelection = false;
            }

            if (addedLocally)
            {
                _memoryFileCount++;
            }

            _isCreatingTopic = false;
            _newTopicSlug = "";
            OnPropertyChanged(nameof(IsCreatingTopic));
            OnPropertyChanged(nameof(ShowNewTopicButton));
            OnPropertyChanged(nameof(NewTopicSlug));
            OnPropertyChanged(nameof(MemoryFileCount));
            OnPropertyChanged(nameof(MemoryFileCountText));
            MemoryError = "";
            _topicSavedContent = seededContent;
            SetTopicDraftSilently(seededContent);
            _isEditingTopicNote = true;
            _isViewingRawTopicMarkdown = false;
            NotifySelectionProperties();
            NotifyTopicModeProperties();
            NotifyCommands();
            MemoryStatusText = "Note created";
            NotifyMemoryMutated();
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
        }
        catch (Exception ex)
        {
            MemoryError = $"Could not create note: {ex.Message}";
        }
    }

    private void CancelCreateTopic()
    {
        IsCreatingTopic = false;
        _newTopicSlug = "";
        OnPropertyChanged(nameof(NewTopicSlug));
        MemoryError = "";
    }

    private void AddJournalEntry()
    {
        if (_memory is null)
        {
            MemoryError = "Memory is unavailable.";
            return;
        }

        string normalized;
        try
        {
            normalized = MemoryGuardrails.ValidateFactText(NewJournalEntryText, "Milestone");
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
            return;
        }

        string date = Today();
        string todayMonth = date[..7];
        try
        {
            _memory.AppendJournalEntry(_profileKey, normalized, date, MemoryOrigin.Ui);
            MemoryFileEntryViewModel? journalFile = SelectedFile;
            if (journalFile is null
                || !journalFile.IsJournal
                || !string.Equals(journalFile.DisplayName, todayMonth, StringComparison.Ordinal))
            {
                journalFile = Files.FirstOrDefault(
                    file => file.IsJournal
                        && string.Equals(file.DisplayName, todayMonth, StringComparison.OrdinalIgnoreCase));
                if (journalFile is null)
                {
                    journalFile = new MemoryFileEntryViewModel(
                        new MemoryFileEntry
                        {
                            RelativePath = $"journal/{todayMonth}.md",
                            Kind = "journal",
                            DisplayName = todayMonth,
                            LineCount = 1,
                            SizeBytes = 0,
                            UpdatedAt = _utcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                        });
                    Files.Add(journalFile);
                    _memoryFileCount++;
                    OnPropertyChanged(nameof(MemoryFileCount));
                    OnPropertyChanged(nameof(MemoryFileCountText));
                }

                SelectedFile = journalFile;
                if (!JournalEntries.Any(
                        entry => string.Equals(entry.Date, date, StringComparison.Ordinal)
                            && string.Equals(entry.Text, normalized, StringComparison.OrdinalIgnoreCase)))
                {
                    JournalEntries.Add(new MemoryJournalEntryViewModel(date, normalized));
                }
            }
            else
            {
                bool duplicate = JournalEntries.Any(
                    entry => string.Equals(entry.Date, date, StringComparison.Ordinal)
                        && string.Equals(entry.Text, normalized, StringComparison.OrdinalIgnoreCase));
                if (!duplicate)
                {
                    JournalEntries.Add(new MemoryJournalEntryViewModel(date, normalized));
                }
            }

            journalFile.LineCount = JournalEntries.Count;
            _newJournalEntryText = "";
            OnPropertyChanged(nameof(NewJournalEntryText));
            MemoryError = "";
            MemoryStatusText = "Milestone logged";
            OnPropertyChanged(nameof(ShowJournalEmpty));
            NotifyMemoryMutated();
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
        }
        catch (Exception ex)
        {
            MemoryError = $"Could not log milestone: {ex.Message}";
        }
    }

    private void RunSearch()
    {
        SearchResults.Clear();
        MemoryError = "";
        if (HasSearchQuery && _memory is not null)
        {
            try
            {
                IReadOnlyList<MemorySearchHit> hits = _memory.SearchMemory(
                    _profileKey,
                    _searchQuery,
                    MemoryGuardrails.DefaultSearchLimit);
                foreach (MemorySearchHit hit in hits)
                {
                    SearchResults.Add(new MemorySearchResultViewModel(hit, OpenSearchHit));
                }
            }
            catch (MemoryOpError ex)
            {
                MemoryError = ex.Message;
            }
            catch (Exception ex)
            {
                MemoryError = $"Could not search memory: {ex.Message}";
            }
        }

        OnPropertyChanged(nameof(HasSearchResults));
        OnPropertyChanged(nameof(ShowSearchEmpty));
    }

    private void ClearSearch()
    {
        SearchQuery = "";
    }

    private void OpenSearchHit(string relativePath)
    {
        MemoryFileEntryViewModel? match = Files.FirstOrDefault(
            file => string.Equals(file.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            return;
        }

        SelectedFile = match;
    }

    private void NotifySoulDerived()
    {
        OnPropertyChanged(nameof(IsSoulDirty));
        OnPropertyChanged(nameof(SoulStatusText));
        OnPropertyChanged(nameof(CurrentSoulStyleState));
        OnPropertyChanged(nameof(SoulStyleSummaryText));
        OnPropertyChanged(nameof(HasOpenSoulFile));
        _saveSoulCommand.NotifyCanExecuteChanged();
        _openSoulFileCommand.NotifyCanExecuteChanged();
    }

    private void NotifyViewState()
    {
        _backCommand.NotifyCanExecuteChanged();
    }

    private void NotifySelectionProperties()
    {
        OnPropertyChanged(nameof(IsMemoryIndexSelected));
        OnPropertyChanged(nameof(IsMemoryTopicSelected));
        OnPropertyChanged(nameof(IsMemoryJournalSelected));
        OnPropertyChanged(nameof(SelectedTopicTitle));
        OnPropertyChanged(nameof(SelectedTopicSlug));
        OnPropertyChanged(nameof(SelectedJournalTitle));
        OnPropertyChanged(nameof(IsTopicDirty));
        OnPropertyChanged(nameof(HasOpenMemoryFolder));
        NotifyTopicModeProperties();
        OnPropertyChanged(nameof(ShowJournalEmpty));
        OnPropertyChanged(nameof(ShowFactsEmpty));
    }

    private void NotifyTopicModeProperties()
    {
        OnPropertyChanged(nameof(IsEditingTopicNote));
        OnPropertyChanged(nameof(IsViewingRawTopicMarkdown));
        OnPropertyChanged(nameof(IsSelectedTopicEmpty));
        OnPropertyChanged(nameof(SelectedTopicReadText));
        OnPropertyChanged(nameof(ShowFormattedTopicReadView));
        OnPropertyChanged(nameof(ShowTopicReadContent));
        OnPropertyChanged(nameof(ShowTopicEmptyState));
        OnPropertyChanged(nameof(ShowTopicEditButton));
        OnPropertyChanged(nameof(ShowTopicUiEditor));
        OnPropertyChanged(nameof(ShowTopicRawEditor));
        OnPropertyChanged(nameof(ShowTopicSaveControls));
        OnPropertyChanged(nameof(RawToggleLabel));
        _beginEditTopicNoteCommand.NotifyCanExecuteChanged();
        _cancelEditTopicNoteCommand.NotifyCanExecuteChanged();
        _toggleRawTopicMarkdownCommand.NotifyCanExecuteChanged();
    }

    private void NotifyCommands()
    {
        _backCommand.NotifyCanExecuteChanged();
        _saveTopicCommand.NotifyCanExecuteChanged();
        _beginEditTopicNoteCommand.NotifyCanExecuteChanged();
        _cancelEditTopicNoteCommand.NotifyCanExecuteChanged();
        _toggleRawTopicMarkdownCommand.NotifyCanExecuteChanged();
        _openMemoryFolderCommand.NotifyCanExecuteChanged();
        _requestDeleteTopicCommand.NotifyCanExecuteChanged();
        _confirmDeleteTopicCommand.NotifyCanExecuteChanged();
        _cancelDeleteTopicCommand.NotifyCanExecuteChanged();
        _addFactCommand.NotifyCanExecuteChanged();
        _addJournalEntryCommand.NotifyCanExecuteChanged();
        _beginCreateTopicCommand.NotifyCanExecuteChanged();
        _createTopicCommand.NotifyCanExecuteChanged();
        _cancelCreateTopicCommand.NotifyCanExecuteChanged();
    }

    private string? ResolveMemoryDirectoryCandidate()
    {
        if (_soulStore is null || string.IsNullOrWhiteSpace(_soulStore.SoulPath))
        {
            return null;
        }

        string? configDir = Path.GetDirectoryName(_soulStore.SoulPath);
        if (string.IsNullOrWhiteSpace(configDir))
        {
            return null;
        }

        string safeProfile = MemoryDisplayFormatter.SlugifyTitle(_profileKey);
        if (safeProfile.Length == 0)
        {
            return null;
        }

        return Path.Combine(configDir, "profiles", "memory", safeProfile);
    }

    private string? ResolveExistingMemoryDirectory()
    {
        string? candidate = ResolveMemoryDirectoryCandidate();
        return !string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate)
            ? candidate
            : null;
    }

    private void NotifyMemoryMutated()
    {
        _onMemoryMutated?.Invoke();
    }

    private string Today()
    {
        return _utcNow().UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private string CurrentProfile()
    {
        return string.IsNullOrWhiteSpace(_profileKey)
            ? NormalizeProfileKey(_getProfileKey())
            : _profileKey;
    }

    private static string NormalizeProfileKey(string? profileKey)
    {
        return string.IsNullOrWhiteSpace(profileKey) ? "poe2" : profileKey.Trim();
    }

    private static int CountLines(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return 0;
        }

        int lines = 0;
        foreach (string raw in content.Split('\n'))
        {
            if (raw.TrimEnd('\r').Trim().Length > 0)
            {
                lines++;
            }
        }

        return lines;
    }

    private static string ComputeFingerprint(MemoryView memory, string profile)
    {
        var builder = new StringBuilder();
        builder.Append(profile)
            .Append('|')
            .Append(memory.Rev)
            .Append('|')
            .Append(memory.MemoryFiles.Count)
            .Append('|')
            .Append(memory.MemoryFacts.Count);
        foreach (MemoryFileEntry file in memory.MemoryFiles)
        {
            builder.Append('\u001f')
                .Append(file.RelativePath)
                .Append(':')
                .Append(file.Kind)
                .Append(':')
                .Append(file.LineCount)
                .Append(':')
                .Append(file.SizeBytes)
                .Append(':')
                .Append(file.UpdatedAt);
        }

        foreach (MemoryFactLine fact in memory.MemoryFacts)
        {
            builder.Append('\u001e')
                .Append(fact.Date)
                .Append(':')
                .Append(fact.Text);
        }

        return builder.ToString();
    }
}
