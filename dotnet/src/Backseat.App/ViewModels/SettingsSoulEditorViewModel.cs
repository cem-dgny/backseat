using System.ComponentModel;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Memory;

namespace Backseat.App.ViewModels;

public sealed class SettingsSoulEditorViewModel : ObservableObject, IDisposable
{
    private readonly SoulMemoryViewModel _soul;
    private readonly Action _onBack;
    private bool _disposed;

    public SettingsSoulEditorViewModel(SoulMemoryViewModel soul, Action onBack)
    {
        ArgumentNullException.ThrowIfNull(soul);
        ArgumentNullException.ThrowIfNull(onBack);
        _soul = soul;
        _onBack = onBack;
        BackCommand = new RelayCommand(ExecuteBack);
        _soul.PropertyChanged += OnSoulPropertyChanged;
    }

    public ICommand BackCommand { get; }

    public string SoulDraftText
    {
        get => _soul.SoulDraftText;
        set => _soul.SoulDraftText = value;
    }

    public SoulTone SelectedSoulTone
    {
        get => _soul.SelectedSoulTone;
        set => _soul.SelectedSoulTone = value;
    }

    public bool IsSoulToneCalmDirect => _soul.IsSoulToneCalmDirect;

    public bool IsSoulToneHypeFriendly => _soul.IsSoulToneHypeFriendly;

    public bool IsSoulToneDryTactical => _soul.IsSoulToneDryTactical;

    public bool IsSoulToneCustom => _soul.IsSoulToneCustom;

    public SoulReplyLength SelectedSoulReplyLength
    {
        get => _soul.SelectedSoulReplyLength;
        set => _soul.SelectedSoulReplyLength = value;
    }

    public bool IsSoulReplyLengthShortVoice => _soul.IsSoulReplyLengthShortVoice;

    public bool IsSoulReplyLengthBalanced => _soul.IsSoulReplyLengthBalanced;

    public bool IsSoulReplyLengthDetailed => _soul.IsSoulReplyLengthDetailed;

    public bool IsSoulReplyLengthCustom => _soul.IsSoulReplyLengthCustom;

    public SoulSpoilerGuard SelectedSoulSpoilerGuard
    {
        get => _soul.SelectedSoulSpoilerGuard;
        set => _soul.SelectedSoulSpoilerGuard = value;
    }

    public bool IsSoulSpoilerGuardNoSpoilers => _soul.IsSoulSpoilerGuardNoSpoilers;

    public bool IsSoulSpoilerGuardLightHints => _soul.IsSoulSpoilerGuardLightHints;

    public bool IsSoulSpoilerGuardFullInfo => _soul.IsSoulSpoilerGuardFullInfo;

    public bool IsSoulSpoilerGuardCustom => _soul.IsSoulSpoilerGuardCustom;

    public IReadOnlyList<SoulFocusOptionViewModel> SoulFocusOptions => _soul.SoulFocusOptions;

    public string SoulCustomInstructions
    {
        get => _soul.SoulCustomInstructions;
        set => _soul.SoulCustomInstructions = value;
    }

    public bool HasSoulCustomInstructions => _soul.HasSoulCustomInstructions;

    public bool IsEditingRawSoul => _soul.IsEditingRawSoul;

    public bool IsVisualSoulEditorVisible => _soul.IsVisualSoulEditorVisible;

    public string RawSoulToggleLabel => _soul.RawSoulToggleLabel;

    public bool HasOpenSoulFile => _soul.HasOpenSoulFile;

    public bool IsSoulDirty => _soul.IsSoulDirty;

    public string SoulStyleSummaryText => _soul.SoulStyleSummaryText;

    public string SoulError => _soul.SoulError;

    public bool HasSoulError => _soul.HasSoulError;

    public string SoulStatusText => _soul.SoulStatusText;

    public bool ShowResetSoulButton => _soul.ShowResetSoulButton;

    public bool IsConfirmingResetSoul => _soul.IsConfirmingResetSoul;

    public ICommand SaveSoulCommand => _soul.SaveSoulCommand;

    public ICommand RequestResetSoulCommand => _soul.RequestResetSoulCommand;

    public ICommand ConfirmResetSoulCommand => _soul.ConfirmResetSoulCommand;

    public ICommand CancelResetSoulCommand => _soul.CancelResetSoulCommand;

    public ICommand SelectSoulToneCommand => _soul.SelectSoulToneCommand;

    public ICommand SelectSoulReplyLengthCommand => _soul.SelectSoulReplyLengthCommand;

    public ICommand SelectSoulSpoilerGuardCommand => _soul.SelectSoulSpoilerGuardCommand;

    public ICommand ToggleRawSoulEditorCommand => _soul.ToggleRawSoulEditorCommand;

    public ICommand OpenSoulFileCommand => _soul.OpenSoulFileCommand;

    // Split scope API for Wave 2: Global Personality (SOUL.md) and per-game coaching.md.

    public string GlobalSoulDraftText
    {
        get => _soul.GlobalSoulDraftText;
        set => _soul.GlobalSoulDraftText = value;
    }

    public string GlobalSoulRawText
    {
        get => _soul.GlobalSoulRawText;
        set => _soul.GlobalSoulRawText = value;
    }

    public SoulTone SelectedGlobalSoulTone
    {
        get => _soul.SelectedGlobalSoulTone;
        set => _soul.SelectedGlobalSoulTone = value;
    }

    public SoulTone GlobalSoulTone
    {
        get => _soul.GlobalSoulTone;
        set => _soul.GlobalSoulTone = value;
    }

    public bool IsGlobalSoulToneCalmDirect => _soul.IsGlobalSoulToneCalmDirect;

    public bool IsGlobalSoulToneHypeFriendly => _soul.IsGlobalSoulToneHypeFriendly;

    public bool IsGlobalSoulToneDryTactical => _soul.IsGlobalSoulToneDryTactical;

    public bool IsGlobalSoulToneCustom => _soul.IsGlobalSoulToneCustom;

    public SoulReplyLength SelectedGlobalSoulReplyLength
    {
        get => _soul.SelectedGlobalSoulReplyLength;
        set => _soul.SelectedGlobalSoulReplyLength = value;
    }

    public SoulReplyLength GlobalSoulReplyLength
    {
        get => _soul.GlobalSoulReplyLength;
        set => _soul.GlobalSoulReplyLength = value;
    }

    public bool IsGlobalSoulReplyLengthShortVoice => _soul.IsGlobalSoulReplyLengthShortVoice;

    public bool IsGlobalSoulReplyLengthBalanced => _soul.IsGlobalSoulReplyLengthBalanced;

    public bool IsGlobalSoulReplyLengthDetailed => _soul.IsGlobalSoulReplyLengthDetailed;

    public bool IsGlobalSoulReplyLengthCustom => _soul.IsGlobalSoulReplyLengthCustom;

    public bool IsEditingRawGlobalSoul => _soul.IsEditingRawGlobalSoul;

    public bool IsVisualGlobalSoulEditorVisible => _soul.IsVisualGlobalSoulEditorVisible;

    public string RawGlobalSoulToggleLabel => _soul.RawGlobalSoulToggleLabel;

    public bool HasOpenGlobalSoulFile => _soul.HasOpenGlobalSoulFile;

    public string GlobalSoulError => _soul.GlobalSoulError;

    public bool HasGlobalSoulError => _soul.HasGlobalSoulError;

    public bool IsGlobalSoulDirty => _soul.IsGlobalSoulDirty;

    public string GlobalSoulStatusText => _soul.GlobalSoulStatusText;

    public string GlobalSoulSummaryText => _soul.GlobalSoulSummaryText;

    public bool IsConfirmingResetGlobalSoul => _soul.IsConfirmingResetGlobalSoul;

    public bool ShowResetGlobalSoulButton => _soul.ShowResetGlobalSoulButton;

    public ICommand SaveGlobalSoulCommand => _soul.SaveGlobalSoulCommand;

    public ICommand RequestResetGlobalSoulCommand => _soul.RequestResetGlobalSoulCommand;

    public ICommand ConfirmResetGlobalSoulCommand => _soul.ConfirmResetGlobalSoulCommand;

    public ICommand CancelResetGlobalSoulCommand => _soul.CancelResetGlobalSoulCommand;

    public ICommand SelectGlobalSoulToneCommand => _soul.SelectGlobalSoulToneCommand;

    public ICommand SelectGlobalSoulReplyLengthCommand => _soul.SelectGlobalSoulReplyLengthCommand;

    public ICommand ToggleRawGlobalSoulEditorCommand => _soul.ToggleRawGlobalSoulEditorCommand;

    public ICommand OpenGlobalSoulFileCommand => _soul.OpenGlobalSoulFileCommand;

    public string ActiveGameDisplayName => _soul.ActiveGameDisplayName;

    public string GameCoachingSubtitle => _soul.GameCoachingSubtitle;

    public SoulSpoilerGuard SelectedCoachingSpoilerGuard
    {
        get => _soul.SelectedCoachingSpoilerGuard;
        set => _soul.SelectedCoachingSpoilerGuard = value;
    }

    public SoulSpoilerGuard CoachingSpoilerGuard
    {
        get => _soul.CoachingSpoilerGuard;
        set => _soul.CoachingSpoilerGuard = value;
    }

    public bool IsCoachingSpoilerGuardNoSpoilers => _soul.IsCoachingSpoilerGuardNoSpoilers;

    public bool IsCoachingSpoilerGuardLightHints => _soul.IsCoachingSpoilerGuardLightHints;

    public bool IsCoachingSpoilerGuardFullInfo => _soul.IsCoachingSpoilerGuardFullInfo;

    public bool IsCoachingSpoilerGuardCustom => _soul.IsCoachingSpoilerGuardCustom;

    public IReadOnlyList<SoulFocusOptionViewModel> CoachingFocusOptions => _soul.CoachingFocusOptions;

    public IReadOnlyList<SoulFocusOptionViewModel> GameCoachingFocusOptions => _soul.GameCoachingFocusOptions;

    public bool HasCoachingFocusOptions => _soul.HasCoachingFocusOptions;

    public string CoachingCustomInstructions
    {
        get => _soul.CoachingCustomInstructions;
        set => _soul.CoachingCustomInstructions = value;
    }

    public bool HasCoachingCustomInstructions => _soul.HasCoachingCustomInstructions;

    public string CoachingCustomInstructionsPlaceholder => _soul.CoachingCustomInstructionsPlaceholder;

    public string GameCoachingDraftText
    {
        get => _soul.GameCoachingDraftText;
        set => _soul.GameCoachingDraftText = value;
    }

    public string GameCoachingRawText
    {
        get => _soul.GameCoachingRawText;
        set => _soul.GameCoachingRawText = value;
    }

    public bool IsEditingRawGameCoaching => _soul.IsEditingRawGameCoaching;

    public bool IsVisualGameCoachingEditorVisible => _soul.IsVisualGameCoachingEditorVisible;

    public string RawGameCoachingToggleLabel => _soul.RawGameCoachingToggleLabel;

    public bool HasOpenGameCoachingFile => _soul.HasOpenGameCoachingFile;

    public string GameCoachingError => _soul.GameCoachingError;

    public bool HasGameCoachingError => _soul.HasGameCoachingError;

    public bool IsGameCoachingDirty => _soul.IsGameCoachingDirty;

    public string GameCoachingStatusText => _soul.GameCoachingStatusText;

    public string GameCoachingSummaryText => _soul.GameCoachingSummaryText;

    public bool IsConfirmingResetGameCoaching => _soul.IsConfirmingResetGameCoaching;

    public bool ShowResetGameCoachingButton => _soul.ShowResetGameCoachingButton;

    public ICommand SaveGameCoachingCommand => _soul.SaveGameCoachingCommand;

    public ICommand RequestResetGameCoachingCommand => _soul.RequestResetGameCoachingCommand;

    public ICommand ConfirmResetGameCoachingCommand => _soul.ConfirmResetGameCoachingCommand;

    public ICommand CancelResetGameCoachingCommand => _soul.CancelResetGameCoachingCommand;

    public ICommand SelectCoachingSpoilerGuardCommand => _soul.SelectCoachingSpoilerGuardCommand;

    public ICommand ToggleRawGameCoachingEditorCommand => _soul.ToggleRawGameCoachingEditorCommand;

    public ICommand OpenGameCoachingFileCommand => _soul.OpenGameCoachingFileCommand;

    private void ExecuteBack()
    {
        if (_soul.BackCommand.CanExecute(null))
        {
            _soul.BackCommand.Execute(null);
        }

        _onBack();
    }

    private void OnSoulPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName))
        {
            OnPropertyChanged(e.PropertyName);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _soul.PropertyChanged -= OnSoulPropertyChanged;
    }
}
