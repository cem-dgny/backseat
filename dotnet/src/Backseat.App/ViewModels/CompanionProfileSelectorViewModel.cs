using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;

namespace Backseat.App.ViewModels;

/// <summary>
/// Top-left game profile selector: shows the active profile and real game connection,
/// and hosts the build guide controls directly inside the Companion shell.
/// </summary>
public sealed class CompanionProfileSelectorViewModel : ObservableObject, IDisposable
{
    private readonly RelayCommand _toggleExpandedCommand;
    private bool _isExpanded;
    private bool _railCompact;
    private bool _profileMenuOpen;
    private string _profileKey = "poe2";
    private string _profileDisplayName = "Profile";
    private string _memorySummary = string.Empty;
    private string _characterSummary = "Companion profile";
    private bool _isPoe2Profile = true;
    private bool _isGameConnected;
    private ClientLogState? _clientLog;

    public CompanionProfileSelectorViewModel(IUiDispatcher dispatcher, GuidesViewModel? guides = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        Guide = new CompanionProfileGuideViewModel(dispatcher, guides);
        _toggleExpandedCommand = new RelayCommand(ToggleExpanded);
        SwitchProfileCommand = new RelayCommand(() => SwitchProfileRequested?.Invoke());
    }

    public event Action? SwitchProfileRequested;
    public event Action? RevealRequested;

    public CompanionProfileGuideViewModel Guide { get; }
    public ICommand ToggleExpandedCommand => _toggleExpandedCommand;
    public ICommand SwitchProfileCommand { get; }

    public string ProfileKey => _profileKey;
    public string ProfileDisplayName => _profileDisplayName;
    public string CharacterSummary => _characterSummary;
    public bool IsPoe2Profile => _isPoe2Profile;
    public bool IsGameConnected => _isGameConnected;
    public bool ShowGameConnection => _isPoe2Profile;
    public string ConnectionStatusText => _isGameConnected ? "Game connected" : "Game not connected";
    public string ConnectionToolTip => _isGameConnected
        ? "Path of Exile 2 is connected and sharing your character state."
        : "Start Path of Exile 2, or check the Client.txt path in Settings.";
    public bool IsExpanded => _isExpanded;
    public bool IsDetailsVisible => _isExpanded && !_railCompact;
    public bool ShowHeaderLabels => !_railCompact;
    public string HeaderToolTip => _profileMenuOpen ? null! : _profileDisplayName;
    public bool IsHeaderToolTipEnabled => !_profileMenuOpen;

    public void ApplyProfile(string profileKey, string displayName, bool isPoe2, MemoryView? memory)
    {
        string key = string.IsNullOrWhiteSpace(profileKey) ? "poe2" : profileKey;
        string name = string.IsNullOrWhiteSpace(displayName) ? key : displayName;
        bool profileChanged = !string.Equals(_profileKey, key, StringComparison.Ordinal);
        _profileKey = key;
        _profileDisplayName = name;
        _isPoe2Profile = isPoe2;
        _memorySummary = memory?.Character?.Summary ?? string.Empty;
        Guide.ApplyProfileContext(isPoe2, profileChanged);
        RecomputeCharacterSummary();
        OnPropertyChanged(string.Empty);
    }

    public void ApplyClientLog(ClientLogState? state)
    {
        _clientLog = state;
        _isGameConnected = state?.Connected == true;
        RecomputeCharacterSummary();
        OnPropertyChanged(nameof(IsGameConnected));
        OnPropertyChanged(nameof(ConnectionStatusText));
        OnPropertyChanged(nameof(ConnectionToolTip));
        OnPropertyChanged(nameof(CharacterSummary));
    }

    public void SetRailCompact(bool compact)
    {
        if (_railCompact == compact)
        {
            return;
        }

        _railCompact = compact;
        if (compact)
        {
            _isExpanded = false;
            Guide.CloseSubmenus(cancelRemove: true);
        }

        OnPropertyChanged(nameof(ShowHeaderLabels));
        OnPropertyChanged(nameof(IsExpanded));
        OnPropertyChanged(nameof(IsDetailsVisible));
    }

    public void SetProfileMenuOpen(bool open)
    {
        if (_profileMenuOpen == open)
        {
            return;
        }

        _profileMenuOpen = open;
        OnPropertyChanged(nameof(HeaderToolTip));
        OnPropertyChanged(nameof(IsHeaderToolTipEnabled));
    }

    public void Reveal()
    {
        if (_railCompact)
        {
            SwitchProfileRequested?.Invoke();
            return;
        }

        Guide.CloseSubmenus(cancelRemove: true);
        if (!_isExpanded)
        {
            _isExpanded = true;
            OnPropertyChanged(nameof(IsExpanded));
            OnPropertyChanged(nameof(IsDetailsVisible));
        }

        RevealRequested?.Invoke();
    }

    public bool HandleEscape()
    {
        if (Guide.HandleEscape())
        {
            return true;
        }

        if (!_isExpanded)
        {
            return false;
        }

        _isExpanded = false;
        Guide.CloseSubmenus(cancelRemove: true);
        OnPropertyChanged(nameof(IsExpanded));
        OnPropertyChanged(nameof(IsDetailsVisible));
        return true;
    }

    public bool HandleSubmenuEscape() => Guide.HandleEscape();

    public void Dispose() => Guide.Dispose();

    public static string ResolveConsultedStage(string? guideMarkdown, string? question, string? answer)
    {
        if (string.IsNullOrWhiteSpace(guideMarkdown))
        {
            return string.Empty;
        }

        IReadOnlyList<BuildGuidePromptContext.StageBlock> stages =
            BuildGuidePromptContext.Split(guideMarkdown).Stages;
        if (stages.Count == 0)
        {
            return string.Empty;
        }

        string fromQuestion = FindStageMention(question, stages);
        if (fromQuestion.Length > 0)
        {
            return fromQuestion;
        }

        return FindStageMention(answer, stages);
    }

    private static string FindStageMention(
        string? text,
        IReadOnlyList<BuildGuidePromptContext.StageBlock> stages)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string bestLabel = string.Empty;
        int bestIndex = int.MaxValue;
        foreach (BuildGuidePromptContext.StageBlock stage in stages)
        {
            string label = CompanionProfileGuideViewModel.SanitizeUserVisibleLabel(
                CompactStageLabel(stage.DisplayTitle),
                maxLength: 40);
            if (label.Length == 0)
            {
                continue;
            }

            string pattern = $@"(?<![A-Za-z0-9]){Regex.Escape(label).Replace("\\ ", @"\s+", StringComparison.Ordinal)}(?![A-Za-z0-9])";
            Match match = Regex.Match(
                text,
                pattern,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success && match.Index < bestIndex)
            {
                bestIndex = match.Index;
                bestLabel = label;
            }
        }

        return bestLabel;
    }

    private static string CompactStageLabel(string? displayTitle)
    {
        string title = (displayTitle ?? string.Empty).Trim();
        foreach (string separator in new[] { " - ", " \u00b7 ", ": " })
        {
            int index = title.IndexOf(separator, StringComparison.Ordinal);
            if (index > 0)
            {
                title = title[..index].Trim();
                break;
            }
        }

        return title;
    }

    private void RecomputeCharacterSummary()
    {
        string characterClass = _isPoe2Profile ? _clientLog?.CharacterClass?.Trim() ?? string.Empty : string.Empty;
        int? level = _isPoe2Profile ? _clientLog?.Level : null;
        string summary;
        if (characterClass.Length > 0 && level is int value)
        {
            summary = $"{characterClass} \u00b7 Lv {value.ToString(CultureInfo.InvariantCulture)}";
        }
        else if (characterClass.Length > 0)
        {
            summary = characterClass;
        }
        else if (level is int onlyLevel)
        {
            summary = $"Lv {onlyLevel.ToString(CultureInfo.InvariantCulture)}";
        }
        else if (!string.IsNullOrWhiteSpace(_memorySummary))
        {
            summary = _memorySummary;
        }
        else
        {
            summary = "Companion profile";
        }

        if (!string.Equals(_characterSummary, summary, StringComparison.Ordinal))
        {
            _characterSummary = summary;
        }
    }

    private void ToggleExpanded()
    {
        if (_railCompact)
        {
            SwitchProfileRequested?.Invoke();
            return;
        }

        _isExpanded = !_isExpanded;
        if (!_isExpanded)
        {
            Guide.CloseSubmenus(cancelRemove: true);
        }

        OnPropertyChanged(nameof(IsExpanded));
        OnPropertyChanged(nameof(IsDetailsVisible));
    }
}
