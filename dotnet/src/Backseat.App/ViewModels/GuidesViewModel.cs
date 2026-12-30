using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Profiles;
using Microsoft.Win32;

namespace Backseat.App.ViewModels;

public sealed record GuideFileAttachment
{
    public GuideFileAttachment()
    {
    }

    public GuideFileAttachment(string name, string content)
    {
        Name = name;
        Content = content;
    }

    public string Name { get; init; } = "";

    public string Content { get; init; } = "";
}

public sealed class GuidePillViewModel
{
    private readonly RelayCommand _activateCommand;

    internal GuidePillViewModel(
        GuidesViewModel owner,
        string id,
        string name,
        string source,
        int sizeBytes,
        bool isActive)
    {
        ArgumentNullException.ThrowIfNull(owner);
        Id = id;
        Name = name;
        Source = GuideStore.FriendlySourceLabel(source);
        SizeBytes = sizeBytes;
        IsActive = isActive;
        Tooltip = BuildTooltip(name, Source, sizeBytes);
        _activateCommand = new RelayCommand(
            () => _ = owner.ActivateGuideAsync(this),
            () => IsActive || owner.CanActivateGuide(this));
    }

    public string Id { get; }

    public string Name { get; }

    public string Source { get; }

    public int SizeBytes { get; }

    public bool IsActive { get; }

    public string Tooltip { get; }

    public RelayCommand ActivateCommand => _activateCommand;

    internal void NotifyCanExecuteChanged() => _activateCommand.NotifyCanExecuteChanged();

    private static string BuildTooltip(string name, string source, int sizeBytes)
    {
        var parts = new List<string> { GuideStore.FriendlySourceLabel(source) };

        if (sizeBytes > 0)
        {
            parts.Add($"{sizeBytes} bytes");
        }

        return $"{name} ({string.Join(", ", parts)})";
    }
}

public sealed class GuideFileChipViewModel
{
    public GuideFileChipViewModel(string name, string content, Action<GuideFileChipViewModel> remove)
    {
        ArgumentNullException.ThrowIfNull(remove);
        Name = name;
        Content = content;
        RemoveAutomationName = $"Remove {name}";
        RemoveCommand = new RelayCommand(() => remove(this));
    }

    public string Name { get; }

    public string Content { get; }

    public string RemoveAutomationName { get; }

    public RelayCommand RemoveCommand { get; }
}

public sealed class GuideBulletViewModel
{
    public GuideBulletViewModel(string label, string detail)
    {
        Label = label;
        Detail = detail;
    }

    public string Label { get; }

    public string Detail { get; }

    public bool HasLabel => !string.IsNullOrWhiteSpace(Label);

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
}

public sealed class GuideSectionViewModel
{
    public GuideSectionViewModel(BuildSection section, string stageTitle)
    {
        ArgumentNullException.ThrowIfNull(section);
        Title = section.Title;
        ShowTitle = !string.IsNullOrWhiteSpace(section.Title)
            && !string.Equals(section.Title, stageTitle, StringComparison.Ordinal);
        Paragraphs = section.Paragraphs.Where(text => !string.IsNullOrWhiteSpace(text)).ToList();
        Bullets = section.Bullets
            .Where(bullet => !string.IsNullOrWhiteSpace(bullet.Label) || !string.IsNullOrWhiteSpace(bullet.Detail))
            .Select(bullet => new GuideBulletViewModel(bullet.Label, bullet.Detail))
            .ToList();
    }

    public string Title { get; }

    public bool ShowTitle { get; }

    public IReadOnlyList<string> Paragraphs { get; }

    public IReadOnlyList<GuideBulletViewModel> Bullets { get; }

    public bool HasParagraphs => Paragraphs.Count > 0;

    public bool HasBullets => Bullets.Count > 0;
}

public enum GuidesViewMode
{
    Preview,
    Edit,
}

public sealed class GuidesViewModel : ObservableObject
{
    public const string BuildGuidePromptText =
        "Turn the build guide below into a clean build guide summary for my gaming companion using # and ## headings.\n"
        + "Include Class/Ascendancy, Main Skill & Links, Key Defenses, Gear Priorities, and Leveling Notes (use ## Act 1, ## Act 2, ## Endgame headings if it has stages).\n"
        + "Keep exact skill names, important stats, and short bullet points with no fluff.";

    public const string GenericBuildGuidePromptText =
        "Turn the strategy notes below into a clean game plan summary for my gaming companion using # and ## headings.\n"
        + "Include Goals, Priorities, Tactics, and Setup Notes (use ## Early Game, ## Mid Game, ## Late Game headings if it has stages).\n"
        + "Keep exact names, important numbers, and short bullet points with no fluff.";

    private const string FilePickerFilter =
        "Guide files (*.md;*.txt;*.build;*.json)|*.md;*.txt;*.build;*.json|All files (*.*)|*.*";

    private readonly IUiDispatcher _dispatcher;
    private readonly ToastService _toasts;
    private readonly IProfileDocumentService _profiles;
    private readonly IGuideService _guides;
    private readonly Func<IReadOnlyList<GuideFileAttachment>> _filePicker;
    private readonly Action<string> _copyText;

    private string _activeProfileKey = "";
    private string _profileDisplayName = "";
    private int _profileGeneration;
    private int _loadSeq;
    private bool _entered;
    private bool _loadAttempted;
    private Task? _currentLoad;

    private ProfileDocument? _document;
    private bool _loading;
    private string _loadError = "";
    private bool _guidesSupported = true;
    private string _guideLoadError = "";
    private string _guideActionError = "";
    private string? _activeGuideId;
    private string _savedContent = "";
    private string _draft = "";
    private string _editorError = "";
    private GuidesViewMode _mode = GuidesViewMode.Preview;
    private bool _saving;
    private bool _guideBusy;

    private GuidesPanelMode _panelMode = GuidesPanelMode.None;
    private string _guidePanelName = "";
    private string _guidePanelNotes = "";
    private string _guidePanelError = "";
    private bool _isBuildGuideHintExpanded;
    private bool _buildGuidePromptCopied;
    private bool _removeConfirming;

    private BuildStage? _selectedStage;
    private Func<BuildComparisonInput?>? _buildComparisonInputProvider;

    public GuidesViewModel(
        IUiDispatcher dispatcher,
        ToastService toasts,
        IProfileDocumentService profiles,
        IGuideService guides,
        Func<IReadOnlyList<GuideFileAttachment>>? filePicker = null,
        Action<string>? copyText = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(guides);

        _dispatcher = dispatcher;
        _toasts = toasts;
        _profiles = profiles;
        _guides = guides;
        _filePicker = filePicker ?? PickFilesWithOpenFileDialog;
        _copyText = copyText ?? CopyTextToClipboard;

        Guides = [];
        GuideFiles = [];
        Stages = [];
        SelectedStageSections = [];

        RetryCommand = new AsyncRelayCommand(ReloadAsync, () => CanRetry);
        OpenAddGuideCommand = new RelayCommand(OpenAddGuide, () => CanOpenAddGuide);
        OpenReplaceGuideCommand = new RelayCommand(OpenReplaceGuide, () => CanOpenReplaceGuide);
        RequestRemoveCommand = new RelayCommand(RequestRemove, () => CanRequestRemove);
        CancelRemoveCommand = new RelayCommand(CancelRemove, () => CanCancelRemove);
        ConfirmRemoveCommand = new AsyncRelayCommand(RemoveActiveGuideAsync, () => CanConfirmRemove);
        PickGuideFilesCommand = new AsyncRelayCommand(PickGuideFilesAsync, () => CanPickGuideFiles);
        SubmitGuideCommand = new AsyncRelayCommand(SubmitGuideAsync, () => CanSubmitGuide);
        CancelGuidePanelCommand = new RelayCommand(CancelGuidePanel, () => CanCancelGuidePanel);
        ToggleBuildGuideHintCommand = new RelayCommand(ToggleBuildGuideHint);
        CopyBuildGuidePromptCommand = new RelayCommand(CopyBuildGuidePrompt);
        ToggleModeCommand = new RelayCommand(ToggleMode, () => CanToggleMode);
        RevertCommand = new RelayCommand(RevertDraft, () => CanRevert);
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave);
    }

    public string ActiveProfileKey => _activeProfileKey;

    public bool IsPoe2Profile => GameCoachingFocusCatalog.IsPoe2(_activeProfileKey, _profileDisplayName);

    public string HeaderMeta
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_profileDisplayName))
            {
                return _profileDisplayName;
            }

            return string.IsNullOrWhiteSpace(_activeProfileKey) ? "Profile" : _activeProfileKey;
        }
    }

    public bool IsLoading => _loading;

    public bool HasLoadError => !string.IsNullOrEmpty(_loadError);

    public string LoadError => _loadError;

    public bool IsLoaded => _document is not null && !_loading && _loadError.Length == 0;

    public bool ShowNoProfile => _entered && !_loading && !HasLoadError && !IsLoaded && string.IsNullOrWhiteSpace(_activeProfileKey);

    public GuidesViewMode Mode => _mode;

    public bool IsEditMode => _mode == GuidesViewMode.Edit;

    public bool IsPreviewMode => _mode == GuidesViewMode.Preview;

    public bool IsGuideBusy => _guideBusy;

    public bool IsSaving => _saving;

    public bool GuidesSupported => _guidesSupported;

    public string GuideLoadError => _guideLoadError;

    public bool ShowGuideLoadError => IsLoaded && !string.IsNullOrEmpty(_guideLoadError);

    public string GuideActionError => _guideActionError;

    public bool ShowGuideActionError => IsLoaded && !string.IsNullOrEmpty(_guideActionError);

    public ObservableCollection<GuidePillViewModel> Guides { get; }

    public string? ActiveGuideId => _activeGuideId;

    public GuidePillViewModel? ActiveGuide
    {
        get
        {
            if (_activeGuideId is null)
            {
                return null;
            }

            return Guides.FirstOrDefault(guide => string.Equals(guide.Id, _activeGuideId, StringComparison.Ordinal));
        }
    }

    public string ActiveGuideName => ActiveGuide?.Name ?? "";

    public bool ShowGuideStrip => IsLoaded && IsPreviewMode && _guidesSupported && Guides.Count > 0;

    public bool ShowEmptyNoGuides => IsLoaded
        && IsPreviewMode
        && _guidesSupported
        && !IsGuidePanelOpen
        && Guides.Count == 0;

    public bool ShowEmptyNoActive => IsLoaded
        && IsPreviewMode
        && _guidesSupported
        && !IsGuidePanelOpen
        && Guides.Count > 0
        && ActiveGuide is null;

    public bool ShowEmptyNoStages => IsLoaded
        && IsPreviewMode
        && _guidesSupported
        && !IsGuidePanelOpen
        && ActiveGuide is not null
        && Stages.Count == 0;

    public bool ShowLegacyPreview => IsLoaded && IsPreviewMode && !_guidesSupported;

    public bool ShowLegacyEmpty => ShowLegacyPreview && Stages.Count == 0;

    public bool ShowStagePreview => IsLoaded
        && IsPreviewMode
        && !IsGuidePanelOpen
        && Stages.Count > 0
        && ((_guidesSupported && ActiveGuide is not null) || !_guidesSupported);

    public string NoGuidesMessage => IsPoe2Profile
        ? $"Add a build guide from a link, guide file, or pasted build notes for {HeaderMeta}."
        : $"Add strategy notes from a link, guide file, or pasted plan for {HeaderMeta}.";

    public bool IsGuidePanelOpen => _panelMode != GuidesPanelMode.None;

    public bool IsAddPanel => _panelMode == GuidesPanelMode.Add;

    public bool IsReplacePanel => _panelMode == GuidesPanelMode.Replace;

    public bool ShowGuidePanelCurrent => IsReplacePanel && ActiveGuide is not null;

    public string GuidePanelTitle
    {
        get
        {
            if (!IsReplacePanel)
            {
                return IsPoe2Profile ? "Add build guide" : "Add strategy notes";
            }

            string name = ActiveGuide?.Name ?? "";
            if (name.Length > 0)
            {
                return $"Replace {name}";
            }

            return IsPoe2Profile ? "Replace build guide" : "Replace strategy notes";
        }
    }

    public string GuidePanelCurrentLabel => $"Current guide: {ActiveGuideName}";

    public string GuidePanelNotesLabel => IsPoe2Profile
        ? "Or paste your build notes"
        : "Or paste your strategy notes";

    public string GuidePanelNotesPlaceholder => IsPoe2Profile
        ? "Paste skills, gear priorities, or leveling tips here..."
        : "Paste a plan, strategy notes, or tips here...";

    public string GuidePanelSaveTooltip => IsPoe2Profile
        ? "Save this build guide and set it as active for this profile."
        : "Save these strategy notes and set them as active for this profile.";

    public string GuideHintTitle => IsPoe2Profile
        ? "Bring in any online build guide in a few seconds."
        : "Bring in notes from a website in a few seconds.";

    public string GuideHintStepOne => IsPoe2Profile
        ? "Copy a guide from Mobalytics, Maxroll, or poe.ninja, click Copy prompt, paste both into ChatGPT, Claude, Gemini, or Backseat, then paste the result below or save it as a text file to upload."
        : "Copy a guide or strategy notes from your game's wiki or community site, click Copy prompt, paste both into an AI chat or Backseat, then paste the result below or save it as a text file to upload.";

    public string GuideHintStepTwo => IsPoe2Profile
        ? "Upload the saved text file above, or paste the formatted guide straight into the box below."
        : "Upload the saved text file above, or paste the formatted notes straight into the box below.";

    public string StageListTooltip => IsPoe2Profile
        ? "Select a build stage to inspect its gear, skill, and leveling notes."
        : "Select a stage to inspect its plan, tactics, and notes.";

    public string ActiveGuideLabel => IsPoe2Profile ? "Active build guide" : "Active strategy notes";

    public string GuideSubmitLabel
    {
        get
        {
            if (_guideBusy)
            {
                return "Saving...";
            }

            return IsReplacePanel ? "Replace Guide" : "Save & Activate";
        }
    }

    public string GuidePanelName
    {
        get => _guidePanelName;
        set
        {
            if (SetProperty(ref _guidePanelName, value ?? ""))
            {
                OnPropertyChanged(nameof(GuideSubmitLabel));
            }
        }
    }

    public string GuidePanelNotes
    {
        get => _guidePanelNotes;
        set => SetProperty(ref _guidePanelNotes, value ?? "");
    }

    public ObservableCollection<GuideFileChipViewModel> GuideFiles { get; }

    public bool HasGuideFiles => GuideFiles.Count > 0;

    public bool HasNoGuideFiles => GuideFiles.Count == 0;

    public string GuidePanelError => _guidePanelError;

    public bool HasGuidePanelError => !string.IsNullOrEmpty(_guidePanelError);

    public bool IsBuildGuideHintExpanded
    {
        get => _isBuildGuideHintExpanded;
        set
        {
            if (SetProperty(ref _isBuildGuideHintExpanded, value) && !value)
            {
                BuildGuidePromptCopied = false;
            }
        }
    }

    public bool BuildGuidePromptCopied
    {
        get => _buildGuidePromptCopied;
        private set
        {
            if (SetProperty(ref _buildGuidePromptCopied, value))
            {
                OnPropertyChanged(nameof(CopyBuildGuidePromptLabel));
            }
        }
    }

    public string CopyBuildGuidePromptLabel => _buildGuidePromptCopied ? "Copied" : "Copy prompt";

    public string EffectiveBuildGuidePromptText => IsPoe2Profile ? BuildGuidePromptText : GenericBuildGuidePromptText;

    public string BuildGuidePromptPreview => EffectiveBuildGuidePromptText;

    public bool IsRemoveConfirming => _removeConfirming;

    public bool ShowAddGuideHeader => IsLoaded && IsPreviewMode && !IsGuidePanelOpen && _guidesSupported;

    public bool AddGuideIsPrimary => IsLoaded && _guidesSupported && Guides.Count == 0;

    public bool ShowReplaceHeader => IsLoaded
        && IsPreviewMode
        && !IsGuidePanelOpen
        && _guidesSupported
        && ActiveGuide is not null
        && !_removeConfirming;

    public bool ShowRemoveHeader => IsLoaded
        && IsPreviewMode
        && !IsGuidePanelOpen
        && _guidesSupported
        && ActiveGuide is not null
        && !_removeConfirming;

    public bool ShowConfirmRemoveHeader => IsLoaded
        && IsPreviewMode
        && !IsGuidePanelOpen
        && _guidesSupported
        && ActiveGuide is not null
        && _removeConfirming;

    public bool ShowCancelRemoveHeader => IsLoaded
        && IsPreviewMode
        && !IsGuidePanelOpen
        && _guidesSupported
        && ActiveGuide is not null
        && _removeConfirming;

    public bool ShowEditMarkdownHeader => IsLoaded && IsPreviewMode;

    public bool ShowPreviewHeader => IsEditMode;

    public bool ShowRevertSaveHeader => IsEditMode && IsDirty;

    public string Draft
    {
        get => _draft;
        set
        {
            if (SetProperty(ref _draft, value ?? ""))
            {
                NotifyEditState();
            }
        }
    }

    public string SavedContent => _savedContent;

    public bool IsDirty => !string.Equals(_draft, _savedContent, StringComparison.Ordinal);

    public string ProfilePath => ResolveProfilePath();

    public string EditorStatus
    {
        get
        {
            string name = !string.IsNullOrWhiteSpace(ActiveGuideName)
                ? ActiveGuideName
                : HeaderMeta;
            return $"{name} \u00b7 {(IsDirty ? "Unsaved changes" : "Saved")}";
        }
    }

    public string EditorAutomationName => $"Build guide text for {HeaderMeta}";

    public string EditorError => _editorError;

    public bool HasEditorError => !string.IsNullOrEmpty(_editorError);

    public ObservableCollection<BuildStage> Stages { get; }

    public BuildStage? SelectedStage
    {
        get => _selectedStage;
        set
        {
            if (ReferenceEquals(_selectedStage, value))
            {
                return;
            }

            AssignSelectedStage(value);
        }
    }

    public ObservableCollection<GuideSectionViewModel> SelectedStageSections { get; }

    public BuildGuideComparisonViewModel BuildComparison { get; } = new();

    public Func<BuildComparisonInput?>? BuildComparisonInputProvider
    {
        get => _buildComparisonInputProvider;
        set
        {
            _buildComparisonInputProvider = value;
            RefreshBuildComparison();
        }
    }

    public void RefreshBuildComparison()
    {
        BuildComparisonInput? input = null;
        if (_buildComparisonInputProvider is not null)
        {
            try
            {
                input = _buildComparisonInputProvider();
            }
            catch (Exception)
            {
                input = null;
            }
        }

        bool canShow = IsLoaded && IsPreviewMode && !IsGuidePanelOpen;
        BuildComparison.Update(input, _selectedStage, ActiveGuideName, canShow);
    }

    public string SelectedStageSubtitle => _selectedStage?.Subtitle ?? "";

    public bool IsCurrentStageEmpty => ShowStagePreview
        && _selectedStage is not null
        && SelectedStageSections.Count == 0;

    public AsyncRelayCommand RetryCommand { get; }

    public RelayCommand OpenAddGuideCommand { get; }

    public RelayCommand OpenReplaceGuideCommand { get; }

    public RelayCommand RequestRemoveCommand { get; }

    public RelayCommand CancelRemoveCommand { get; }

    public AsyncRelayCommand ConfirmRemoveCommand { get; }

    public AsyncRelayCommand PickGuideFilesCommand { get; }

    public AsyncRelayCommand SubmitGuideCommand { get; }

    public RelayCommand CancelGuidePanelCommand { get; }

    public RelayCommand ToggleBuildGuideHintCommand { get; }

    public RelayCommand CopyBuildGuidePromptCommand { get; }

    public RelayCommand ToggleModeCommand { get; }

    public RelayCommand RevertCommand { get; }

    public AsyncRelayCommand SaveCommand { get; }

    public static IReadOnlyList<GuideFileAttachment> PickFilesWithOpenFileDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose build guide files",
            Multiselect = true,
            Filter = FilePickerFilter,
        };

        if (dialog.ShowDialog() != true)
        {
            return [];
        }

        var results = new List<GuideFileAttachment>();
        foreach (string path in dialog.FileNames)
        {
            string name = Path.GetFileName(path);
            try
            {
                string content = File.ReadAllText(path, Encoding.UTF8);
                results.Add(new GuideFileAttachment(name, content));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                throw new InvalidOperationException($"Could not read {name}: {ex.Message}", ex);
            }
        }

        return results;
    }

    public static void CopyTextToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ThreadStateException)
        {
            throw new InvalidOperationException($"Could not copy to clipboard: {ex.Message}", ex);
        }
    }

    public void ToggleBuildGuideHint()
    {
        IsBuildGuideHintExpanded = !IsBuildGuideHintExpanded;
    }

    public void CopyBuildGuidePrompt()
    {
        try
        {
            _copyText(EffectiveBuildGuidePromptText);
            BuildGuidePromptCopied = true;
            _toasts.ShowSuccess(IsPoe2Profile
                ? "Prompt copied. Paste it with a build guide into any AI or Backseat."
                : "Prompt copied. Paste it with your strategy notes into any AI or Backseat.");
        }
        catch (Exception ex)
        {
            string message = RelativeTimeFormatter.ErrorText(ex);
            _toasts.ShowError(
                message.StartsWith("Could not copy", StringComparison.Ordinal)
                    ? message
                    : $"Could not copy prompt: {message}");
        }
    }

    public void SetActiveProfile(string profileKey, string? displayName = null)
    {
        string normalized = (profileKey ?? "").Trim();
        if (string.Equals(_activeProfileKey, normalized, StringComparison.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(displayName)
                && !string.Equals(_profileDisplayName, displayName, StringComparison.Ordinal))
            {
                _profileDisplayName = displayName;
                NotifyViewState();
            }

            return;
        }

        _activeProfileKey = normalized;
        _profileDisplayName = displayName ?? "";
        _profileGeneration++;
        ResetStateForProfile();
        OnPropertyChanged(nameof(ActiveProfileKey));
        NotifyViewState();

        if (_entered && normalized.Length > 0)
        {
            _ = StartLoadAsync();
        }
    }

    public Task EnsureLoadedAsync()
    {
        _entered = true;
        if (string.IsNullOrWhiteSpace(_activeProfileKey))
        {
            NotifyViewState();
            return Task.CompletedTask;
        }

        if (_currentLoad is { IsCompleted: false } inFlight)
        {
            return inFlight;
        }

        if (_loadAttempted)
        {
            return Task.CompletedTask;
        }

        return StartLoadAsync();
    }

    public Task ReloadAsync()
    {
        _entered = true;
        if (string.IsNullOrWhiteSpace(_activeProfileKey))
        {
            NotifyViewState();
            return Task.CompletedTask;
        }

        ResetStateForProfile();
        NotifyViewState();
        return StartLoadAsync();
    }

    public void OpenAddGuide()
    {
        if (!CanOpenAddGuide)
        {
            return;
        }

        _panelMode = GuidesPanelMode.Add;
        _guidePanelError = "";
        _guidePanelName = "";
        _guidePanelNotes = "";
        _isBuildGuideHintExpanded = false;
        _buildGuidePromptCopied = false;
        GuideFiles.Clear();
        _removeConfirming = false;
        _editorError = "";
        OnPropertyChanged(nameof(GuidePanelName));
        OnPropertyChanged(nameof(GuidePanelNotes));
        NotifyViewState();
    }

    public void OpenReplaceGuide()
    {
        if (!CanOpenReplaceGuide)
        {
            return;
        }

        _panelMode = GuidesPanelMode.Replace;
        _guidePanelError = "";
        _guidePanelName = ActiveGuide?.Name ?? "";
        _guidePanelNotes = "";
        _isBuildGuideHintExpanded = false;
        _buildGuidePromptCopied = false;
        GuideFiles.Clear();
        _removeConfirming = false;
        _editorError = "";
        OnPropertyChanged(nameof(GuidePanelName));
        OnPropertyChanged(nameof(GuidePanelNotes));
        NotifyViewState();
    }

    public void CancelGuidePanel()
    {
        if (!CanCancelGuidePanel)
        {
            return;
        }

        CloseGuidePanelCore();
        NotifyViewState();
    }

    public Task PickGuideFilesAsync()
    {
        if (!CanPickGuideFiles)
        {
            return Task.CompletedTask;
        }

        GuidesPanelMode panelAtStart = _panelMode;
        IReadOnlyList<GuideFileAttachment> picked;
        try
        {
            picked = _filePicker() ?? [];
        }
        catch (Exception ex)
        {
            if (_panelMode != panelAtStart)
            {
                return Task.CompletedTask;
            }

            string message = RelativeTimeFormatter.ErrorText(ex);
            _guidePanelError = message.StartsWith("Could not read", StringComparison.Ordinal)
                ? message
                : $"Could not read file: {message}";
            NotifyViewState();
            return Task.CompletedTask;
        }

        if (_panelMode != panelAtStart)
        {
            return Task.CompletedTask;
        }

        bool added = false;
        foreach (GuideFileAttachment attachment in picked)
        {
            if (attachment is null || string.IsNullOrWhiteSpace(attachment.Name))
            {
                continue;
            }

            string name = attachment.Name.Trim();
            string content = attachment.Content ?? "";
            var chip = new GuideFileChipViewModel(name, content, RemoveGuideFile);
            GuideFiles.Add(chip);
            added = true;
        }

        if (added)
        {
            _guidePanelError = "";
            NotifyViewState();
        }

        return Task.CompletedTask;
    }

    public async Task SubmitGuideAsync()
    {
        if (!CanSubmitGuide)
        {
            return;
        }

        string key = _activeProfileKey;
        int generation = _profileGeneration;
        bool replacing = _panelMode == GuidesPanelMode.Replace;
        string? replacingId = _activeGuideId;
        if (replacing && string.IsNullOrEmpty(replacingId))
        {
            _guidePanelError = "No active build guide to replace.";
            NotifyViewState();
            return;
        }

        GuideWritePayload payload = BuildGuidePayload();
        _guideBusy = true;
        _guidePanelError = "";
        _guideActionError = "";
        NotifyViewState();

        try
        {
            GuideMutation mutation = replacing
                ? await _guides.UpdateAsync(key, replacingId!, payload)
                : await _guides.CreateAsync(key, payload);

            if (IsStale(key, generation))
            {
                return;
            }

            await _dispatcher.InvokeAsync(() =>
            {
                if (IsStale(key, generation))
                {
                    return;
                }

                _guideBusy = false;
                ApplyGuideMutation(mutation, keepSelection: true);
                CloseGuidePanelCore();
                _toasts.ShowSuccess("Build guide saved");
                NotifyViewState();
            });
        }
        catch (Exception ex)
        {
            if (IsStale(key, generation))
            {
                return;
            }

            string message = RelativeTimeFormatter.ErrorText(ex);
            await _dispatcher.InvokeAsync(() =>
            {
                if (IsStale(key, generation))
                {
                    return;
                }

                _guideBusy = false;
                _guidePanelError = message;
                _toasts.ShowError($"Could not save build guide: {message}");
                NotifyViewState();
            });
        }
    }

    public async Task ActivateGuideAsync(GuidePillViewModel? pill)
    {
        if (pill is null || !CanActivateGuide(pill))
        {
            return;
        }

        string key = _activeProfileKey;
        int generation = _profileGeneration;
        string guideId = pill.Id;
        string fallbackName = pill.Name;
        _guideBusy = true;
        _removeConfirming = false;
        _guideActionError = "";
        NotifyViewState();

        try
        {
            GuideMutation mutation = await _guides.ActivateAsync(key, guideId);
            if (IsStale(key, generation))
            {
                return;
            }

            await _dispatcher.InvokeAsync(() =>
            {
                if (IsStale(key, generation))
                {
                    return;
                }

                _guideBusy = false;
                ApplyGuideMutation(mutation, keepSelection: true);
                string name = mutation.Guide?.Name is { Length: > 0 } mutatedName
                    ? mutatedName
                    : fallbackName;
                _toasts.ShowSuccess($"Activated {name}");
                NotifyViewState();
            });
        }
        catch (Exception ex)
        {
            if (IsStale(key, generation))
            {
                return;
            }

            string message = RelativeTimeFormatter.ErrorText(ex);
            await _dispatcher.InvokeAsync(() =>
            {
                if (IsStale(key, generation))
                {
                    return;
                }

                _guideBusy = false;
                _toasts.ShowError($"Could not activate guide: {message}");
                NotifyViewState();
            });
        }
    }

    public void RequestRemove()
    {
        if (!CanRequestRemove)
        {
            return;
        }

        _removeConfirming = true;
        _guideActionError = "";
        NotifyViewState();
    }

    public void CancelRemove()
    {
        if (!CanCancelRemove)
        {
            return;
        }

        _removeConfirming = false;
        NotifyViewState();
    }

    public async Task RemoveActiveGuideAsync()
    {
        if (!CanConfirmRemove)
        {
            return;
        }

        GuidePillViewModel? active = ActiveGuide;
        if (active is null)
        {
            return;
        }

        string key = _activeProfileKey;
        int generation = _profileGeneration;
        string guideId = active.Id;
        string guideName = active.Name;
        _guideBusy = true;
        _guideActionError = "";
        NotifyViewState();

        try
        {
            GuideMutation mutation = await _guides.DeleteAsync(key, guideId);
            if (IsStale(key, generation))
            {
                return;
            }

            await _dispatcher.InvokeAsync(() =>
            {
                if (IsStale(key, generation))
                {
                    return;
                }

                _guideBusy = false;
                _removeConfirming = false;
                ApplyGuideMutation(mutation, keepSelection: true);
                _toasts.ShowSuccess($"Removed {guideName}");
                NotifyViewState();
            });
        }
        catch (Exception ex)
        {
            if (IsStale(key, generation))
            {
                return;
            }

            string message = RelativeTimeFormatter.ErrorText(ex);
            await _dispatcher.InvokeAsync(() =>
            {
                if (IsStale(key, generation))
                {
                    return;
                }

                _guideBusy = false;
                _guideActionError = $"Could not remove guide: {message}";
                _toasts.ShowError(_guideActionError);
                NotifyViewState();
            });
        }
    }

    public void ToggleMode()
    {
        if (!CanToggleMode)
        {
            return;
        }

        if (_mode == GuidesViewMode.Preview)
        {
            ResetPanelCore();
            _mode = GuidesViewMode.Edit;
        }
        else
        {
            _mode = GuidesViewMode.Preview;
        }

        NotifyViewState();
    }

    public void RevertDraft()
    {
        if (!CanRevert)
        {
            return;
        }

        _draft = _savedContent;
        _editorError = "";
        OnPropertyChanged(nameof(Draft));
        NotifyEditState();
    }

    public async Task SaveAsync()
    {
        if (!CanSave || _document is null)
        {
            return;
        }

        string key = _activeProfileKey;
        int generation = _profileGeneration;
        string content = _draft;
        _saving = true;
        _editorError = "";
        NotifyViewState();

        try
        {
            await _profiles.SaveAsync(key, content);
            if (IsStale(key, generation))
            {
                return;
            }

            await _dispatcher.InvokeAsync(() =>
            {
                if (IsStale(key, generation))
                {
                    return;
                }

                _saving = false;
                _savedContent = content;
                _draft = content;
                if (_document is not null)
                {
                    _document = _document with { Content = content };
                }

                _editorError = "";
                SetStagesCore(BuildStageParser.Parse(content), keepSelection: true);
                _toasts.ShowSuccess("Build guide saved");
                NotifyViewState();
            });
        }
        catch (Exception ex)
        {
            if (IsStale(key, generation))
            {
                return;
            }

            string message = $"Could not save build guide: {RelativeTimeFormatter.ErrorText(ex)}";
            await _dispatcher.InvokeAsync(() =>
            {
                if (IsStale(key, generation))
                {
                    return;
                }

                _saving = false;
                _editorError = message;
                _toasts.ShowError(message);
                NotifyViewState();
            });
        }
    }

    public void SelectStageAt(int index)
    {
        if (index < 0 || index >= Stages.Count)
        {
            return;
        }

        SelectedStage = Stages[index];
    }

    public bool CanActivateGuide(GuidePillViewModel? pill)
    {
        return pill is not null
            && !pill.IsActive
            && IsLoaded
            && _guidesSupported
            && !_guideBusy
            && !_saving
            && IsPreviewMode
            && !IsGuidePanelOpen;
    }

    private bool CanRetry => !_loading && !string.IsNullOrWhiteSpace(_activeProfileKey);

    private bool CanOpenAddGuide => IsLoaded
        && _guidesSupported
        && !_guideBusy
        && !_saving
        && IsPreviewMode
        && !IsGuidePanelOpen;

    private bool CanOpenReplaceGuide => CanOpenAddGuide && ActiveGuide is not null;

    private bool CanRequestRemove => IsLoaded
        && _guidesSupported
        && ActiveGuide is not null
        && !_guideBusy
        && !_saving
        && IsPreviewMode
        && !IsGuidePanelOpen
        && !_removeConfirming;

    private bool CanCancelRemove => _removeConfirming && !_guideBusy;

    private bool CanConfirmRemove => _removeConfirming
        && IsLoaded
        && _guidesSupported
        && ActiveGuide is not null
        && !_guideBusy
        && !_saving
        && IsPreviewMode
        && !IsGuidePanelOpen;

    private bool CanPickGuideFiles => IsLoaded && IsGuidePanelOpen && !_guideBusy;

    private bool CanSubmitGuide => IsLoaded && IsGuidePanelOpen && !_guideBusy;

    private bool CanCancelGuidePanel => IsGuidePanelOpen && !_guideBusy;

    private bool CanToggleMode => IsLoaded && !_guideBusy && !_saving;

    private bool CanSave => IsEditMode && IsLoaded && IsDirty && !_saving && _document is not null;

    private bool CanRevert => IsEditMode && IsDirty && !_saving;

    private Task StartLoadAsync()
    {
        string key = _activeProfileKey;
        int generation = _profileGeneration;
        int seq = ++_loadSeq;
        _loadAttempted = true;
        _loading = true;
        _loadError = "";
        NotifyViewState();
        Task task = LoadCoreAsync(key, generation, seq);
        _currentLoad = task;
        return task;
    }

    private async Task LoadCoreAsync(string key, int generation, int seq)
    {
        try
        {
            Task<ProfileDocument> documentTask;
            try
            {
                documentTask = _profiles.GetAsync(key)
                    ?? Task.FromException<ProfileDocument>(new InvalidOperationException("Profile document service returned no task."));
            }
            catch (Exception ex)
            {
                documentTask = Task.FromException<ProfileDocument>(ex);
            }

            List<GuideSummary> guideList = [];
            bool guidesOk = true;
            string guideError = "";
            try
            {
                IReadOnlyList<GuideSummary>? listed = _guides.List(key);
                guideList = listed is null ? [] : listed.ToList();
            }
            catch (Exception ex)
            {
                guidesOk = false;
                guideError = $"Could not load saved build guides: {RelativeTimeFormatter.ErrorText(ex)}";
            }

            ProfileDocument? document = null;
            string documentError = "";
            try
            {
                document = await documentTask;
            }
            catch (Exception ex)
            {
                documentError = RelativeTimeFormatter.ErrorText(ex);
            }

            if (IsStaleLoad(key, generation, seq))
            {
                return;
            }

            await _dispatcher.InvokeAsync(() =>
            {
                if (IsStaleLoad(key, generation, seq))
                {
                    return;
                }

                _loading = false;
                if (document is null)
                {
                    _document = null;
                    _loadError = string.IsNullOrWhiteSpace(documentError)
                        ? "Could not load this profile document. Check that the profile file exists."
                        : documentError;
                    _guidesSupported = true;
                    _guideLoadError = "";
                    Guides.Clear();
                    _activeGuideId = null;
                    ClearStages();
                    NotifyViewState();
                    return;
                }

                _document = document;
                _loadError = "";
                if (!string.IsNullOrWhiteSpace(document.DisplayName))
                {
                    _profileDisplayName = document.DisplayName;
                }

                _guidesSupported = guidesOk;
                _guideLoadError = guideError;
                if (guidesOk)
                {
                    _guideSummaries = guideList;
                    _activeGuideId = guideList.FirstOrDefault(guide => guide.IsActive)?.Id;
                    RebuildGuidesCore();
                }
                else
                {
                    _guideSummaries = [];
                    Guides.Clear();
                    _activeGuideId = null;
                }

                _savedContent = document.Content ?? "";
                _draft = _savedContent;
                _editorError = "";
                SetStagesCore(BuildStageParser.Parse(_savedContent), keepSelection: false);
                NotifyViewState();
            });
        }
        catch (Exception ex)
        {
            if (IsStaleLoad(key, generation, seq))
            {
                return;
            }

            string message = RelativeTimeFormatter.ErrorText(ex);
            await _dispatcher.InvokeAsync(() =>
            {
                if (IsStaleLoad(key, generation, seq))
                {
                    return;
                }

                _loading = false;
                _document = null;
                _loadError = string.IsNullOrWhiteSpace(message)
                    ? "Could not load this profile document. Check that the profile file exists."
                    : message;
                NotifyViewState();
            });
        }
    }

    private List<GuideSummary> _guideSummaries = [];

    private void ResetStateForProfile()
    {
        _document = null;
        _loading = false;
        _loadError = "";
        _guidesSupported = true;
        _guideLoadError = "";
        _guideActionError = "";
        _guideSummaries = [];
        Guides.Clear();
        _activeGuideId = null;
        _savedContent = "";
        _draft = "";
        _editorError = "";
        _mode = GuidesViewMode.Preview;
        _saving = false;
        _guideBusy = false;
        _panelMode = GuidesPanelMode.None;
        _guidePanelName = "";
        _guidePanelNotes = "";
        _guidePanelError = "";
        _isBuildGuideHintExpanded = false;
        _buildGuidePromptCopied = false;
        GuideFiles.Clear();
        _removeConfirming = false;
        ClearStages();
        _loadAttempted = false;
        _currentLoad = null;
    }

    private void ResetPanelCore()
    {
        _panelMode = GuidesPanelMode.None;
        _guidePanelName = "";
        _guidePanelNotes = "";
        _guidePanelError = "";
        _isBuildGuideHintExpanded = false;
        _buildGuidePromptCopied = false;
        GuideFiles.Clear();
    }

    private void CloseGuidePanelCore() => ResetPanelCore();

    private void RemoveGuideFile(GuideFileChipViewModel chip)
    {
        if (_guideBusy || chip is null)
        {
            return;
        }

        if (GuideFiles.Remove(chip))
        {
            _guidePanelError = "";
            NotifyViewState();
        }
    }

    private GuideWritePayload BuildGuidePayload()
    {
        string explicitName = _guidePanelName.Trim();
        string notes = _guidePanelNotes.Trim();
        var payload = new GuideWritePayload { Activate = true };
        if (explicitName.Length > 0)
        {
            payload = payload with { Name = explicitName };
        }

        if (notes.Length > 0)
        {
            payload = payload with { Content = _guidePanelNotes };
        }

        if (GuideFiles.Count > 0)
        {
            payload = payload with
            {
                Files = GuideFiles
                    .Select(file => new GuideFilePayload { Name = file.Name, Content = file.Content })
                    .ToList(),
            };
        }

        return payload;
    }

    private void RebuildGuidesCore()
    {
        Guides.Clear();
        foreach (GuideSummary summary in _guideSummaries)
        {
            string name = string.IsNullOrWhiteSpace(summary.Name) ? summary.Id : summary.Name;
            bool isActive = string.Equals(summary.Id, _activeGuideId, StringComparison.Ordinal);
            Guides.Add(new GuidePillViewModel(
                this,
                summary.Id,
                name,
                GuideStore.FriendlySourceLabel(summary.Source),
                summary.SizeBytes,
                isActive));
        }
    }

    private void ApplyGuideMutation(GuideMutation mutation, bool keepSelection)
    {
        _guidesSupported = true;
        _guideLoadError = "";
        _guideActionError = "";
        _activeGuideId = mutation.ActiveGuideId;
        _guideSummaries = mutation.Guides is null ? [] : mutation.Guides.ToList();
        RebuildGuidesCore();
        _savedContent = mutation.Content ?? "";
        if (_document is not null)
        {
            _document = _document with { Content = _savedContent };
        }

        _draft = _savedContent;
        _editorError = "";
        SetStagesCore(BuildStageParser.Parse(_savedContent), keepSelection);
    }

    private void SetStagesCore(IReadOnlyList<BuildStage> parsed, bool keepSelection)
    {
        string? previousId = keepSelection && _selectedStage is not null ? _selectedStage.Id : null;
        Stages.Clear();
        foreach (BuildStage stage in parsed)
        {
            Stages.Add(stage);
        }

        BuildStage? next = null;
        if (previousId is not null)
        {
            next = Stages.FirstOrDefault(stage => string.Equals(stage.Id, previousId, StringComparison.Ordinal));
        }

        AssignSelectedStage(next ?? Stages.FirstOrDefault());
    }

    private void ClearStages()
    {
        Stages.Clear();
        AssignSelectedStage(null);
    }

    private void AssignSelectedStage(BuildStage? stage)
    {
        _selectedStage = stage;
        SelectedStageSections.Clear();
        if (stage is not null)
        {
            foreach (BuildSection section in stage.Sections)
            {
                if (section.Bullets.Count == 0 && section.Paragraphs.Count == 0)
                {
                    continue;
                }

                var sectionModel = new GuideSectionViewModel(section, stage.Title);
                if (sectionModel.Paragraphs.Count == 0 && sectionModel.Bullets.Count == 0)
                {
                    continue;
                }

                SelectedStageSections.Add(sectionModel);
            }
        }

        OnPropertyChanged(nameof(SelectedStage));
        OnPropertyChanged(nameof(SelectedStageSubtitle));
        OnPropertyChanged(nameof(IsCurrentStageEmpty));
        RefreshBuildComparison();
    }

    private string ResolveProfilePath()
    {
        string raw = _document?.PromptFile ?? "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = string.IsNullOrWhiteSpace(_activeProfileKey)
                ? "profiles"
                : $"profiles/{_activeProfileKey}.md";
        }

        raw = raw.Replace('\\', '/');
        int index = raw.LastIndexOf("/profiles/", StringComparison.OrdinalIgnoreCase);
        if (index >= 0)
        {
            return raw[(index + 1)..];
        }

        return raw;
    }

    private bool IsStale(string key, int generation)
    {
        return generation != _profileGeneration
            || !string.Equals(_activeProfileKey, key, StringComparison.Ordinal);
    }

    private bool IsStaleLoad(string key, int generation, int seq)
    {
        return seq != _loadSeq || IsStale(key, generation);
    }

    private void NotifyEditState()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(EditorStatus));
        OnPropertyChanged(nameof(EditorError));
        OnPropertyChanged(nameof(HasEditorError));
        OnPropertyChanged(nameof(ShowRevertSaveHeader));
        OnPropertyChanged(nameof(IsCurrentStageEmpty));
        NotifyCommands();
    }

    private void NotifyViewState()
    {
        foreach (string name in ViewStatePropertyNames)
        {
            OnPropertyChanged(name);
        }

        NotifyCommands();
    }

    private void NotifyCommands()
    {
        RetryCommand.NotifyCanExecuteChanged();
        OpenAddGuideCommand.NotifyCanExecuteChanged();
        OpenReplaceGuideCommand.NotifyCanExecuteChanged();
        RequestRemoveCommand.NotifyCanExecuteChanged();
        CancelRemoveCommand.NotifyCanExecuteChanged();
        ConfirmRemoveCommand.NotifyCanExecuteChanged();
        PickGuideFilesCommand.NotifyCanExecuteChanged();
        SubmitGuideCommand.NotifyCanExecuteChanged();
        CancelGuidePanelCommand.NotifyCanExecuteChanged();
        ToggleModeCommand.NotifyCanExecuteChanged();
        RevertCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        foreach (GuidePillViewModel pill in Guides)
        {
            pill.NotifyCanExecuteChanged();
        }

        RefreshBuildComparison();
    }

    private static readonly string[] ViewStatePropertyNames =
    [
        nameof(IsPoe2Profile),
        nameof(HeaderMeta),
        nameof(IsLoading),
        nameof(HasLoadError),
        nameof(LoadError),
        nameof(IsLoaded),
        nameof(ShowNoProfile),
        nameof(Mode),
        nameof(IsEditMode),
        nameof(IsPreviewMode),
        nameof(IsGuideBusy),
        nameof(IsSaving),
        nameof(GuidesSupported),
        nameof(GuideLoadError),
        nameof(ShowGuideLoadError),
        nameof(GuideActionError),
        nameof(ShowGuideActionError),
        nameof(Guides),
        nameof(ActiveGuideId),
        nameof(ActiveGuide),
        nameof(ActiveGuideName),
        nameof(ShowGuideStrip),
        nameof(ShowEmptyNoGuides),
        nameof(ShowEmptyNoActive),
        nameof(ShowEmptyNoStages),
        nameof(ShowLegacyPreview),
        nameof(ShowLegacyEmpty),
        nameof(ShowStagePreview),
        nameof(NoGuidesMessage),
        nameof(IsGuidePanelOpen),
        nameof(IsAddPanel),
        nameof(IsReplacePanel),
        nameof(ShowGuidePanelCurrent),
        nameof(GuidePanelTitle),
        nameof(GuidePanelCurrentLabel),
        nameof(GuidePanelNotesLabel),
        nameof(GuidePanelNotesPlaceholder),
        nameof(GuidePanelSaveTooltip),
        nameof(GuideHintTitle),
        nameof(GuideHintStepOne),
        nameof(GuideHintStepTwo),
        nameof(StageListTooltip),
        nameof(ActiveGuideLabel),
        nameof(GuideSubmitLabel),
        nameof(GuidePanelName),
        nameof(GuidePanelNotes),
        nameof(GuideFiles),
        nameof(HasGuideFiles),
        nameof(HasNoGuideFiles),
        nameof(GuidePanelError),
        nameof(HasGuidePanelError),
        nameof(IsBuildGuideHintExpanded),
        nameof(BuildGuidePromptCopied),
        nameof(CopyBuildGuidePromptLabel),
        nameof(EffectiveBuildGuidePromptText),
        nameof(BuildGuidePromptPreview),
        nameof(IsRemoveConfirming),
        nameof(ShowAddGuideHeader),
        nameof(AddGuideIsPrimary),
        nameof(ShowReplaceHeader),
        nameof(ShowRemoveHeader),
        nameof(ShowConfirmRemoveHeader),
        nameof(ShowCancelRemoveHeader),
        nameof(ShowEditMarkdownHeader),
        nameof(ShowPreviewHeader),
        nameof(ShowRevertSaveHeader),
        nameof(Draft),
        nameof(SavedContent),
        nameof(IsDirty),
        nameof(ProfilePath),
        nameof(EditorStatus),
        nameof(EditorAutomationName),
        nameof(EditorError),
        nameof(HasEditorError),
        nameof(Stages),
        nameof(SelectedStage),
        nameof(SelectedStageSections),
        nameof(SelectedStageSubtitle),
        nameof(IsCurrentStageEmpty),
    ];

    private enum GuidesPanelMode
    {
        None,
        Add,
        Replace,
    }
}
