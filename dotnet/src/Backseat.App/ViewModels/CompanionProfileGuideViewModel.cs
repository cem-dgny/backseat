using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
namespace Backseat.App.ViewModels;
public sealed class GuideChoiceViewModel
{
    public GuideChoiceViewModel(GuidePillViewModel source, Action<GuidePillViewModel> select)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(select);
        Name = CompanionProfileGuideViewModel.SanitizeUserVisibleLabel(source.Name, "Saved guide", maxLength: 140);
        Tooltip = $"{Name} ({source.Source})";
        AutomationName = $"Use {Name}";
        SelectCommand = new RelayCommand(() => select(source));
    }
    public string Name { get; }
    public string Tooltip { get; }
    public string AutomationName { get; }
    public ICommand SelectCommand { get; }
}
/// <summary>
/// Build guide state and actions for the active game profile: guide name, source byline,
/// attach/replace chooser, import popup bridge, and confirm-remove flow.
/// </summary>
public sealed class CompanionProfileGuideViewModel : ObservableObject, IDisposable
{
    private static readonly Regex UrlRegex = new(
        @"https?://\S+|www\.\S+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MultiSpaceRegex = new(@"\s{2,}", RegexOptions.Compiled);
    private static readonly Regex AuthorRegex = new(
        @"^\s*[-*]?\s*[*_`]*Author[*_`]*\s*:\s*[*_`]*\s*(.+?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly HashSet<string> GuideStatePropertyNames =
    [
        nameof(GuidesViewModel.IsLoading),
        nameof(GuidesViewModel.IsLoaded),
        nameof(GuidesViewModel.GuidesSupported),
        nameof(GuidesViewModel.HasLoadError),
        nameof(GuidesViewModel.GuideLoadError),
        nameof(GuidesViewModel.GuideActionError),
        nameof(GuidesViewModel.Guides),
        nameof(GuidesViewModel.ActiveGuide),
        nameof(GuidesViewModel.ActiveGuideId),
        nameof(GuidesViewModel.ActiveGuideName),
        nameof(GuidesViewModel.SavedContent),
        nameof(GuidesViewModel.IsGuideBusy),
        nameof(GuidesViewModel.IsRemoveConfirming),
        nameof(GuidesViewModel.IsGuidePanelOpen),
    ];
    private readonly IUiDispatcher _dispatcher;
    private readonly GuidesViewModel? _guides;
    private readonly RelayCommand _toggleMenuCommand;
    private readonly RelayCommand _openReplaceCommand;
    private readonly RelayCommand _openAttachCommand;
    private readonly RelayCommand _removeCommand;
    private readonly RelayCommand _importCommand;
    private readonly RelayCommand _retryCommand;
    private readonly RelayCommand _closeChooserCommand;
    private bool _disposed;
    private bool _isMenuOpen;
    private bool _isChooserOpen;
    private bool _replaceChooser;
    private bool _isPoe2Profile = true;
    private string _guideName = string.Empty;
    private string _guideByline = string.Empty;
    private string? _authorContent;
    public CompanionProfileGuideViewModel(IUiDispatcher dispatcher, GuidesViewModel? guides = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
        _guides = guides;
        GuideChoices = [];
        _toggleMenuCommand = new RelayCommand(ToggleMenu, () => HasGuide && !IsBusy);
        _openReplaceCommand = new RelayCommand(OpenReplaceChooser, () => HasGuide && !IsBusy);
        _openAttachCommand = new RelayCommand(OpenAttachChooser, () => ShowEmpty && !IsBusy);
        _removeCommand = new RelayCommand(RemoveGuide, () => HasGuide && !IsBusy);
        _importCommand = new RelayCommand(OpenImport, () => CanImport);
        _retryCommand = new RelayCommand(Retry, () => HasLoadError && !IsBusy);
        _closeChooserCommand = new RelayCommand(CloseChooser);
        if (_guides is not null)
        {
            _guides.PropertyChanged += OnGuidesPropertyChanged;
            RefreshState();
        }
    }
    public event Action? AnswerSourceChanged;
    public GuidesViewModel? Guides => _guides;
    public ObservableCollection<GuideChoiceViewModel> GuideChoices { get; }
    public ICommand ToggleMenuCommand => _toggleMenuCommand;
    public ICommand OpenReplaceCommand => _openReplaceCommand;
    public ICommand OpenAttachCommand => _openAttachCommand;
    public ICommand RemoveCommand => _removeCommand;
    public ICommand ImportCommand => _importCommand;
    public ICommand RetryCommand => _retryCommand;
    public ICommand CloseChooserCommand => _closeChooserCommand;
    public bool ShowSection => _guides is not null;
    public string SectionTitle => _isPoe2Profile ? "Build guide" : "Strategy notes";
    public bool HasGuide => _guides?.ActiveGuide is not null;
    public bool IsLoading => _guides?.IsLoading == true;
    public bool IsLoaded => _guides?.IsLoaded == true;
    public bool IsBusy => _guides?.IsGuideBusy == true;
    public bool ShowEmpty => ShowSection && IsLoaded && !HasGuide;
    public bool ShowAttachLink => ShowEmpty && !_isChooserOpen && !_isMenuOpen;
    public bool HasLoadError => ShowSection && (_guides?.HasLoadError == true || _guides?.ShowGuideLoadError == true);
    public bool HasActionError => ShowSection && !string.IsNullOrEmpty(_guides?.GuideActionError);
    public bool HasError => HasLoadError || HasActionError;
    public string ErrorText => HasLoadError
        ? (!string.IsNullOrEmpty(_guides?.LoadError) ? _guides!.LoadError : _guides?.GuideLoadError ?? string.Empty)
        : _guides?.GuideActionError ?? string.Empty;
    public string GuideName => _guideName;
    public string GuideMarkdown => _guides?.SavedContent ?? string.Empty;
    public string AnswerSourceGuideName => HasGuide ? _guideName : string.Empty;
    public string GuideByline => _guideByline;
    public bool IsMenuOpen => _isMenuOpen;
    public bool IsChooserOpen => _isChooserOpen;
    public string ChooserTitle => _replaceChooser ? "Replace with a saved guide" : "Attach a saved guide";
    public bool ShowChooserEmpty => _isChooserOpen && GuideChoices.Count == 0;
    public string ChooserEmptyText => _replaceChooser
        ? "No other saved guides yet. Import or paste a replacement."
        : "No saved guides yet. Import a guide file or paste notes.";
    public bool IsRemoveConfirming => _guides?.IsRemoveConfirming == true;
    public string RemoveLabel => IsRemoveConfirming ? "Confirm removal" : "Remove guide";
    public string RemoveAutomationName => IsRemoveConfirming ? "Confirm removal of the build guide" : "Remove build guide";
    public bool CanImport => _guides is not null && _guides.IsLoaded && !_guides.IsGuideBusy;
    public bool IsImportOpen
    {
        get => _guides?.IsGuidePanelOpen == true;
        set
        {
            if (!value && _guides?.IsGuidePanelOpen == true)
            {
                _guides.CancelGuidePanelCommand.Execute(null);
            }
        }
    }
    internal void ApplyProfileContext(bool isPoe2, bool profileChanged)
    {
        _isPoe2Profile = isPoe2;
        if (profileChanged)
        {
            CloseSubmenus(cancelRemove: true);
        }
        OnPropertyChanged(string.Empty);
        NotifyCommands();
    }
    public bool HandleEscape()
    {
        if (IsImportOpen)
        {
            _guides?.CancelGuidePanelCommand.Execute(null);
            return true;
        }
        if (_isChooserOpen || _isMenuOpen || IsRemoveConfirming)
        {
            CloseSubmenus(cancelRemove: true);
            return true;
        }
        return false;
    }
    internal void CloseSubmenus(bool cancelRemove)
    {
        bool changed = false;
        if (_isChooserOpen)
        {
            _isChooserOpen = false;
            changed = true;
        }
        if (_isMenuOpen)
        {
            _isMenuOpen = false;
            changed = true;
        }
        if (cancelRemove && _guides?.IsRemoveConfirming == true)
        {
            _guides.CancelRemoveCommand.Execute(null);
        }
        if (cancelRemove && IsImportOpen)
        {
            _guides?.CancelGuidePanelCommand.Execute(null);
        }
        if (changed)
        {
            NotifyState();
        }
    }
    public static string SanitizeUserVisibleLabel(string? raw, string fallback = "", int maxLength = 80)
    {
        string text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return fallback;
        }
        if (text.Contains("://", StringComparison.Ordinal)
            || text.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            return fallback;
        }
        int separator = text.LastIndexOfAny(['\\', '/']);
        if (separator >= 0)
        {
            text = text[(separator + 1)..];
        }
        if (text.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^3];
        }
        text = UrlRegex.Replace(text, " ");
        text = MultiSpaceRegex.Replace(text, " ").Trim();
        if (text.Length == 0
            || text.Contains(".md", StringComparison.OrdinalIgnoreCase)
            || text.Contains("://", StringComparison.Ordinal))
        {
            return fallback;
        }
        return text.Length > maxLength ? text[..maxLength].Trim() : text;
    }
    public static string ParseAuthorByline(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }
        Match match = AuthorRegex.Match(markdown);
        if (!match.Success)
        {
            return string.Empty;
        }
        string author = match.Groups[1].Value.Trim(' ', '*', '_', '`');
        author = UrlRegex.Replace(author, " ").Trim();
        author = MultiSpaceRegex.Replace(author, " ").Trim();
        if (author.Length == 0
            || author.Length > 60
            || author.Contains(".md", StringComparison.OrdinalIgnoreCase)
            || author.Contains('/')
            || author.Contains('\\'))
        {
            return string.Empty;
        }
        return $"by {author}";
    }
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (_guides is not null)
        {
            _guides.PropertyChanged -= OnGuidesPropertyChanged;
        }
    }
    private void ToggleMenu()
    {
        if (!HasGuide)
        {
            return;
        }
        _isMenuOpen = !_isMenuOpen;
        _isChooserOpen = false;
        if (!_isMenuOpen && _guides?.IsRemoveConfirming == true)
        {
            _guides.CancelRemoveCommand.Execute(null);
        }
        NotifyState();
    }
    private void OpenAttachChooser()
    {
        if (!ShowEmpty || IsBusy)
        {
            return;
        }
        _replaceChooser = false;
        _isMenuOpen = false;
        _isChooserOpen = true;
        RebuildChoices();
        NotifyState();
    }
    private void OpenReplaceChooser()
    {
        if (!HasGuide || IsBusy)
        {
            return;
        }
        _replaceChooser = true;
        _isMenuOpen = false;
        _isChooserOpen = true;
        RebuildChoices();
        NotifyState();
    }
    private void CloseChooser()
    {
        if (!_isChooserOpen)
        {
            return;
        }
        _isChooserOpen = false;
        NotifyState();
    }
    private void RemoveGuide()
    {
        if (_guides is null || !HasGuide || IsBusy)
        {
            return;
        }
        if (_guides.IsRemoveConfirming)
        {
            _guides.ConfirmRemoveCommand.Execute(null);
            return;
        }
        _guides.RequestRemoveCommand.Execute(null);
        NotifyState();
    }
    private void OpenImport()
    {
        if (!CanImport || _guides is null)
        {
            return;
        }
        CloseSubmenus(cancelRemove: true);
        if (HasGuide)
        {
            if (_guides.OpenReplaceGuideCommand.CanExecute(null))
            {
                _guides.OpenReplaceGuideCommand.Execute(null);
            }
        }
        else if (_guides.OpenAddGuideCommand.CanExecute(null))
        {
            _guides.OpenAddGuideCommand.Execute(null);
        }
        OnPropertyChanged(nameof(IsImportOpen));
    }
    private void Retry()
    {
        if (HasLoadError)
        {
            _guides?.RetryCommand.Execute(null);
        }
    }
    private void SelectGuide(GuidePillViewModel pill)
    {
        if (_guides is null || pill is null)
        {
            return;
        }
        CloseSubmenus(cancelRemove: false);
        if (pill.IsActive || !pill.ActivateCommand.CanExecute(null))
        {
            return;
        }
        pill.ActivateCommand.Execute(null);
    }
    private void RebuildChoices()
    {
        GuideChoices.Clear();
        if (_guides is null)
        {
            return;
        }
        foreach (GuidePillViewModel pill in _guides.Guides)
        {
            if (_replaceChooser && pill.IsActive)
            {
                continue;
            }
            GuideChoices.Add(new GuideChoiceViewModel(pill, SelectGuide));
        }
    }
    private void OnGuidesPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        string? propertyName = e.PropertyName;
        if (string.IsNullOrEmpty(propertyName) || !GuideStatePropertyNames.Contains(propertyName))
        {
            return;
        }
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => OnGuidesPropertyChanged(sender, e));
            return;
        }
        if (_disposed)
        {
            return;
        }
        if (propertyName == nameof(GuidesViewModel.IsGuidePanelOpen))
        {
            if (_guides?.IsGuidePanelOpen == true)
            {
                CloseSubmenus(cancelRemove: false);
            }
            OnPropertyChanged(nameof(IsImportOpen));
            return;
        }
        RefreshState();
    }
    private void RefreshState()
    {
        string previousSourceGuide = _guideName;
        bool hasGuide = HasGuide;
        _guideName = hasGuide
            ? SanitizeUserVisibleLabel(_guides?.ActiveGuideName, "Saved guide")
            : string.Empty;
        string content = _guides?.SavedContent ?? string.Empty;
        bool contentChanged = !ReferenceEquals(_authorContent, content);
        if (contentChanged)
        {
            _authorContent = content;
            _guideByline = hasGuide ? ParseAuthorByline(content) : string.Empty;
        }
        if (!hasGuide)
        {
            _isMenuOpen = false;
            _isChooserOpen = false;
            _guideByline = string.Empty;
        }
        else if (_isChooserOpen)
        {
            RebuildChoices();
        }
        else if (_replaceChooser && _guides is not null && _guides.Guides.Count != GuideChoices.Count)
        {
            RebuildChoices();
        }
        NotifyState();
        if (contentChanged || !string.Equals(previousSourceGuide, AnswerSourceGuideName, StringComparison.Ordinal))
        {
            AnswerSourceChanged?.Invoke();
        }
    }
    private void NotifyState()
    {
        OnPropertyChanged(string.Empty);
        NotifyCommands();
    }
    private void NotifyCommands()
    {
        _toggleMenuCommand.NotifyCanExecuteChanged();
        _openReplaceCommand.NotifyCanExecuteChanged();
        _openAttachCommand.NotifyCanExecuteChanged();
        _removeCommand.NotifyCanExecuteChanged();
        _importCommand.NotifyCanExecuteChanged();
        _retryCommand.NotifyCanExecuteChanged();
    }
}
