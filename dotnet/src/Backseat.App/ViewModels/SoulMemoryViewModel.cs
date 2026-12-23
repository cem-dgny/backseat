using System.Collections.ObjectModel;
using System.Globalization;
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

    public MemoryFileEntryViewModel(MemoryFileEntry source, bool isVirtual = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        RelativePath = source.RelativePath;
        Kind = source.Kind;
        DisplayName = source.DisplayName;
        SizeBytes = source.SizeBytes;
        _lineCount = source.LineCount;
        UpdatedAt = source.UpdatedAt;
        _isVirtual = isVirtual;
    }

    public string RelativePath { get; }

    public string Kind { get; }

    public string DisplayName { get; }

    public long SizeBytes { get; private set; }

    public string UpdatedAt { get; private set; }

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

    public string RowLabel => Kind switch
    {
        "index" => "MEMORY.md",
        "journal" => $"journal/{DisplayName}",
        _ => $"{DisplayName}.md",
    };

    public string PickerLabel
    {
        get
        {
            if (Kind == "index")
            {
                string noun = LineCount == 1 ? "line" : "lines";
                return string.Create(CultureInfo.InvariantCulture, $"{RowLabel} ({LineCount} {noun})");
            }

            return RowLabel;
        }
    }

    public string AutomationName => Kind switch
    {
        "index" => "MEMORY.md",
        "journal" => $"Journal {DisplayName}",
        _ => $"Topic {DisplayName}",
    };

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
    public MemoryFactItemViewModel(MemoryFactLine source, Action<MemoryFactItemViewModel> forget)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(forget);
        Date = source.Date;
        Text = source.Text;
        ForgetCommand = new RelayCommand(() => forget(this));
        ForgetAutomationName = $"Forget memory: {source.Text}";
    }

    public string Date { get; }

    public string Text { get; }

    public string RawLine => $"- {Date} {Text}";

    public string ForgetAutomationName { get; }

    public ICommand ForgetCommand { get; }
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
        FileLabel = LabelFor(hit.RelativePath);
        MetaText = string.Create(
            CultureInfo.InvariantCulture,
            $"{FileLabel} · line {hit.LineNumber}");
        OpenCommand = new RelayCommand(() => open(hit.RelativePath));
        AutomationName = $"Open memory match in {FileLabel}";
    }

    public string RelativePath { get; }

    public int LineNumber { get; }

    public string Snippet { get; }

    public string FileLabel { get; }

    public string MetaText { get; }

    public string AutomationName { get; }

    public ICommand OpenCommand { get; }

    private static string LabelFor(string relativePath)
    {
        if (string.Equals(relativePath, "MEMORY.md", StringComparison.OrdinalIgnoreCase))
        {
            return "MEMORY.md";
        }

        return relativePath;
    }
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
    private readonly RelayCommand _openSoulCommand;
    private readonly RelayCommand _openMemoryCommand;
    private readonly RelayCommand _backCommand;
    private readonly RelayCommand _saveSoulCommand;
    private readonly RelayCommand _requestResetSoulCommand;
    private readonly RelayCommand _confirmResetSoulCommand;
    private readonly RelayCommand _cancelResetSoulCommand;
    private readonly RelayCommand _addFactCommand;
    private readonly RelayCommand _saveTopicCommand;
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
        Func<DateTimeOffset>? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(getProfileKey);
        _memory = memory;
        _getProfileKey = getProfileKey;
        _soulStore = soulStore;
        _onStartInterview = onStartInterview;
        _canStartInterview = canStartInterview;
        _onMemoryMutated = onMemoryMutated;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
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
        _addFactCommand = new RelayCommand(AddFact, () => _memory is not null);
        _saveTopicCommand = new RelayCommand(SaveTopic, () => _memory is not null && IsMemoryTopicSelected);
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

    public string MemoryFileCountText => _memoryFileCount switch
    {
        0 => "0 files",
        1 => "1 file",
        _ => string.Create(CultureInfo.InvariantCulture, $"{_memoryFileCount} files"),
    };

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

            NotifySoulDerived();
        }
    }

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
            int bytes = Encoding.UTF8.GetByteCount(MemoryFileStore.SerializeFacts(_factLines));
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{lines} / {MemoryGuardrails.MaxMemoryLines} lines \u00b7 {bytes} / {MemoryGuardrails.MaxMemoryBytes} B");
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
                ? $"{file.DisplayName}.md"
                : "";
        }
    }

    public string SelectedTopicSlug => SelectedFile is { IsTopic: true } file ? file.DisplayName : "";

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
                ? $"journal/{file.DisplayName}.md"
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

    public ICommand AddFactCommand => _addFactCommand;

    public ICommand SaveTopicCommand => _saveTopicCommand;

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
            Facts.Add(new MemoryFactItemViewModel(fact, ForgetFact));
        }

        OnPropertyChanged(nameof(MemoryCounterText));
        OnPropertyChanged(nameof(ShowFactsEmpty));
    }

    private void ApplyFiles(IReadOnlyList<MemoryFileEntry> entries, bool indexExists)
    {
        string? previousPath = _selectedFile?.RelativePath;
        _suppressSelection = true;
        try
        {
            Files.Clear();
            bool addedIndex = false;
            foreach (MemoryFileEntry entry in entries)
            {
                bool isIndex = string.Equals(entry.Kind, "index", StringComparison.Ordinal)
                    || string.Equals(entry.RelativePath, "MEMORY.md", StringComparison.OrdinalIgnoreCase);
                MemoryFileEntryViewModel item = new(entry);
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
        _newTopicSlug = "";
        OnPropertyChanged(nameof(NewTopicSlug));
        MemoryStatusText = "";

        NotifySelectionProperties();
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
            MemoryError = $"Could not read topic: {ex.Message}";
        }

        _topicSavedContent = content;
        SetTopicDraftSilently(content);
        OnPropertyChanged(nameof(IsTopicDirty));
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
                MemoryError = $"Could not read journal: {ex.Message}";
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
            SoulDraftText = saved.Content;
            SoulError = "";
            NotifySoulDerived();
        }
        catch (MemoryOpError ex)
        {
            SoulError = ex.Message;
        }
        catch (Exception ex)
        {
            SoulError = $"Could not save SOUL.md: {ex.Message}";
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
            SoulError = $"Could not reset SOUL.md: {ex.Message}";
            IsConfirmingResetSoul = false;
        }
    }

    private void CancelResetSoul()
    {
        IsConfirmingResetSoul = false;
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
                Facts.Insert(0, new MemoryFactItemViewModel(line, ForgetFact));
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
            MemoryStatusText = "Fact forgotten";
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
            MemoryError = $"Could not forget memory: {ex.Message}";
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
            MemoryError = "Memory is unavailable.";
            return;
        }

        string slug = SelectedTopicSlug;
        if (slug.Length == 0)
        {
            MemoryError = "Select a topic first.";
            return;
        }

        string content;
        try
        {
            content = MemoryGuardrails.ValidateTopicContent(SelectedTopicDraftText, "Topic content");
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

            OnPropertyChanged(nameof(IsTopicDirty));
            MemoryError = "";
            MemoryStatusText = "Saved";
            MemoryFileEntryViewModel? file = SelectedFile;
            file?.UpdateMetadata(
                Encoding.UTF8.GetByteCount(content),
                CountLines(content),
                _utcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            NotifyMemoryMutated();
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
        }
        catch (Exception ex)
        {
            MemoryError = $"Could not save topic: {ex.Message}";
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
            MemoryStatusText = "Topic deleted";
            _topicSavedContent = "";
            SetTopicDraftSilently("");
            NotifySelectionProperties();
            NotifyCommands();
            OnSelectionChanged();
            MemoryStatusText = "Topic deleted";
            NotifyMemoryMutated();
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
            IsConfirmingDeleteTopic = false;
        }
        catch (Exception ex)
        {
            MemoryError = $"Could not delete topic: {ex.Message}";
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
            MemoryError = "Memory is unavailable.";
            return;
        }

        string slug;
        try
        {
            slug = MemoryGuardrails.ValidateSlug(NewTopicSlug.Trim(), "Topic name");
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
            return;
        }

        string relativePath = slug + ".md";
        if (Files.Any(file => string.Equals(file.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase)))
        {
            MemoryError = $"Topic '{slug}' already exists.";
            return;
        }

        try
        {
            _memory.WriteMemoryTopic(_profileKey, slug, "", MemoryOrigin.Ui);
            var entry = new MemoryFileEntry
            {
                RelativePath = relativePath,
                Kind = "topic",
                DisplayName = slug,
                SizeBytes = 0,
                LineCount = 0,
                UpdatedAt = _utcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            };
            var item = new MemoryFileEntryViewModel(entry);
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
            MemoryStatusText = "Topic created";
            _topicSavedContent = "";
            SetTopicDraftSilently("");
            NotifySelectionProperties();
            NotifyCommands();
            OnSelectionChanged();
            MemoryStatusText = "Topic created";
            NotifyMemoryMutated();
        }
        catch (MemoryOpError ex)
        {
            MemoryError = ex.Message;
        }
        catch (Exception ex)
        {
            MemoryError = $"Could not create topic: {ex.Message}";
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
        _saveSoulCommand.NotifyCanExecuteChanged();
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
        OnPropertyChanged(nameof(ShowJournalEmpty));
        OnPropertyChanged(nameof(ShowFactsEmpty));
    }

    private void NotifyCommands()
    {
        _backCommand.NotifyCanExecuteChanged();
        _saveTopicCommand.NotifyCanExecuteChanged();
        _requestDeleteTopicCommand.NotifyCanExecuteChanged();
        _confirmDeleteTopicCommand.NotifyCanExecuteChanged();
        _cancelDeleteTopicCommand.NotifyCanExecuteChanged();
        _addFactCommand.NotifyCanExecuteChanged();
        _addJournalEntryCommand.NotifyCanExecuteChanged();
        _beginCreateTopicCommand.NotifyCanExecuteChanged();
        _createTopicCommand.NotifyCanExecuteChanged();
        _cancelCreateTopicCommand.NotifyCanExecuteChanged();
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
