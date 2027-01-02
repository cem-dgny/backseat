using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;
using System.Windows.Media;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Knowledge;
using Backseat.Core.Poe2.Trade;

namespace Backseat.App.ViewModels;

public sealed record TurnModeInfo(string Key, string Icon, string Word);

public sealed class AttachmentViewModel
{
    private readonly Action<ImageLightboxRequest>? _onOpenImage;

    public AttachmentViewModel(AttachmentSummary attachment)
        : this(attachment, null)
    {
    }

    public AttachmentViewModel(AttachmentSummary attachment, Action<ImageLightboxRequest>? onOpenImage)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        Kind = string.IsNullOrWhiteSpace(attachment.Kind) ? "image" : attachment.Kind;
        Label = attachment.Label ?? string.Empty;
        Detail = attachment.Detail ?? string.Empty;
        Preview = attachment.Preview;
        _onOpenImage = onOpenImage;
        if (Preview is not null)
        {
            OpenImageCommand = new RelayCommand(ExecuteOpenImage);
        }
    }

    public string Kind { get; }

    public string Label { get; }

    public string Detail { get; }

    public ImagePreview? Preview { get; }

    public bool HasImagePreview => Preview is not null;

    public ImageSource? Thumbnail => ImagePreviewLoader.ToThumbnail(Preview);

    public ICommand? OpenImageCommand { get; }

    public string OpenImageAutomationName => $"Open image {Label}";

    public string Icon => string.Equals(Kind, "image", StringComparison.OrdinalIgnoreCase)
        ? "IconScreen"
        : "IconClipboard";

    public string DetailDisplay => !string.IsNullOrWhiteSpace(Detail)
        ? Detail
        : string.Equals(Kind, "image", StringComparison.OrdinalIgnoreCase)
            ? "Screenshot"
            : "Clipboard";

    private void ExecuteOpenImage()
    {
        if (Preview is ImagePreview preview)
        {
            _onOpenImage?.Invoke(new ImageLightboxRequest(preview, $"{Label} \u00b7 {DetailDisplay}"));
        }
    }
}

public sealed class ToolStepViewModel : ObservableObject
{
    private string _label;
    private bool _done;
    private bool _isActive;

    public ToolStepViewModel(string label, bool done, bool isActive)
    {
        _label = label ?? string.Empty;
        _done = done;
        _isActive = isActive;
    }

    public string Label => _label;

    public bool Done => _done;

    public bool IsActive => _isActive;

    public bool IsWaiting => !_done && !_isActive;

    public string StatusText => _done ? "Completed" : _isActive ? "Active" : "Waiting";

    public string Status => StatusText;

    internal void Apply(ToolStep step, bool turnActive)
    {
        ArgumentNullException.ThrowIfNull(step);
        bool done = step.Done;
        bool active = !done && turnActive;
        string label = step.Label ?? string.Empty;
        bool labelChanged = !string.Equals(_label, label, StringComparison.Ordinal);
        if (_done == done && _isActive == active && !labelChanged)
        {
            return;
        }

        _label = label;
        _done = done;
        _isActive = active;
        if (labelChanged)
        {
            OnPropertyChanged(nameof(Label));
        }

        OnPropertyChanged(nameof(Done));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsWaiting));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(Status));
    }
}

public sealed class MemoryChipViewModel : ObservableObject
{
    private readonly Action<int>? _undoRequested;
    private readonly Action<ChangeKind, int>? _undoByKindRequested;
    private bool _undone;
    private bool _undoPending;

    public MemoryChipViewModel(MemoryChangeInfo change, Action<int>? undoRequested = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        Kind = change.Kind;
        Label = change.Label ?? string.Empty;
        Rev = change.Rev;
        Origin = change.Origin;
        Undoable = change.Undoable;
        _undone = change.Undone;
        _undoRequested = undoRequested;
        UndoCommand = new RelayCommand(ExecuteUndo, () => CanUndo);
    }

    public MemoryChipViewModel(MemoryChangeInfo change, Action<ChangeKind, int>? undoRequested)
    {
        ArgumentNullException.ThrowIfNull(change);
        Kind = change.Kind;
        Label = change.Label ?? string.Empty;
        Rev = change.Rev;
        Origin = change.Origin;
        Undoable = change.Undoable;
        _undone = change.Undone;
        _undoByKindRequested = undoRequested;
        UndoCommand = new RelayCommand(ExecuteUndo, () => CanUndo);
    }

    public ChangeKind Kind { get; }

    public string Label { get; }

    public int Rev { get; }

    public MemoryOrigin Origin { get; }

    public bool Undoable { get; }

    public bool Undone
    {
        get => _undone;
        internal set
        {
            if (!SetProperty(ref _undone, value))
            {
                return;
            }

            NotifyUndoState();
        }
    }

    public bool UndoPending
    {
        get => _undoPending;
        internal set
        {
            if (!SetProperty(ref _undoPending, value))
            {
                return;
            }

            NotifyUndoState();
        }
    }

    public bool CanUndo => Undoable && !Undone && !UndoPending;

    public ICommand UndoCommand { get; }

    public string UndoAutomationName => $"Undo: {Label}";

    public string UndoTooltip => "Undo";

    public string LabelTooltip => Label;

    private void ExecuteUndo()
    {
        if (!CanUndo)
        {
            return;
        }

        if (_undoByKindRequested is not null)
        {
            _undoByKindRequested(Kind, Rev);
            return;
        }

        _undoRequested?.Invoke(Rev);
    }

    private void NotifyUndoState()
    {
        OnPropertyChanged(nameof(CanUndo));
        if (UndoCommand is RelayCommand relay)
        {
            relay.NotifyCanExecuteChanged();
        }
    }
}

/// <summary>
/// View model for one conversation turn (question, attachments, tool steps, streamed answer,
/// memory confirmation chips, timings and per-turn actions).
/// </summary>
public sealed class TurnItemViewModel : ObservableObject
{
    private readonly Action<int>? _onUndo;
    private readonly Action<ChangeKind, int>? _onUndoByKind;
    private readonly Action<string>? _onCopy;
    private readonly Action? _onStopSpeaking;
    private readonly Action<string>? _onReplay;
    private readonly Action<string>? _onCopyQuestion;
    private readonly Action<ImageLightboxRequest>? _onOpenImage;
    private readonly Action<Uri>? _onOpenTrade2Uri;
    private readonly Action<string>? _onCopyTrade2Link;
    private readonly Action<string>? _onTrade2Error;
    private readonly Action<Uri>? _onOpenWikiUri;
    private readonly Action<string>? _onWikiError;
    private readonly Action<string>? _onRetry;
    private readonly Action? _onOpenAnswerSource;
    private readonly string? _wikiIconCacheRoot;
    private readonly IUiDispatcher? _dispatcher;
    private readonly List<AttachmentSummary> _attachmentSummaries = [];
    private Trade2SearchCardViewModel? _trade2Search;
    private WikiKnowledgeCardViewModel? _wikiKnowledge;

    private PttMode _mode = PttMode.Vision;
    private TurnModeInfo _modeInfo = new("F9", "IconScreen", "screen");
    private string _question = string.Empty;
    private string _answer = string.Empty;
    private string _status = "thinking";
    private string? _errorMessage;
    private string _model = string.Empty;
    private int? _sttMs;
    private int? _ttftMs;
    private int? _ttsMs;
    private int? _totalMs;
    private double _micLevel;
    private double _recordingElapsed;
    private bool _isPending;
    private bool _isStreaming;
    private bool _isReplaying;
    private bool _isChipsExpanded;
    private bool _turnInProgress;
    private bool _retryDisabled;
    private string _captureMode = TurnCaptureModes.Hold;
    private bool _hasImageAttachment;
    private bool _hasClipboardAttachment;
    private bool _suppressInlineError;
    private string _answerSourceGuide = string.Empty;
    private string _answerSourceStage = string.Empty;

    public TurnItemViewModel() : this(string.Empty, null, null, null)
    {
    }

    public TurnItemViewModel(
        string turnId,
        Action<int>? onUndo = null,
        Action<string>? onCopy = null,
        Action? onStopSpeaking = null,
        Action<string>? onReplay = null,
        Action<string>? onCopyQuestion = null,
        Action<ImageLightboxRequest>? onOpenImage = null,
        Action<ChangeKind, int>? onUndoByKind = null,
        Action<Uri>? onOpenTrade2Uri = null,
        Action<string>? onCopyTrade2Link = null,
        Action<string>? onTrade2Error = null,
        IUiDispatcher? dispatcher = null,
        Action<Uri>? onOpenWikiUri = null,
        Action<string>? onWikiError = null,
        string? wikiIconCacheRoot = null,
        Action<string>? onRetry = null,
        Action? onOpenAnswerSource = null)
    {
        TurnId = turnId ?? string.Empty;
        _onUndo = onUndo;
        _onUndoByKind = onUndoByKind;
        _onCopy = onCopy;
        _onStopSpeaking = onStopSpeaking;
        _onReplay = onReplay;
        _onCopyQuestion = onCopyQuestion;
        _onOpenImage = onOpenImage;
        _onOpenTrade2Uri = onOpenTrade2Uri;
        _onCopyTrade2Link = onCopyTrade2Link;
        _onTrade2Error = onTrade2Error;
        _onOpenWikiUri = onOpenWikiUri;
        _onWikiError = onWikiError;
        _onRetry = onRetry;
        _onOpenAnswerSource = onOpenAnswerSource;
        _wikiIconCacheRoot = string.IsNullOrWhiteSpace(wikiIconCacheRoot) ? null : wikiIconCacheRoot;
        _dispatcher = dispatcher;
        CopyAnswerCommand = new RelayCommand(() => _onCopy?.Invoke(TurnId), () => CanCopy);
        CopyQuestionCommand = new RelayCommand(() => _onCopyQuestion?.Invoke(TurnId), () => CanCopyQuestion);
        ReplayCommand = new RelayCommand(() => _onReplay?.Invoke(TurnId), () => CanReplay);
        RetryCommand = new RelayCommand(ExecuteRetry, () => CanRetry);
        StopSpeakingCommand = new RelayCommand(() => _onStopSpeaking?.Invoke());
        ToggleChipsCommand = new RelayCommand(ToggleChips, () => HasMoreChips);
        OpenAnswerSourceCommand = new RelayCommand(
            () => _onOpenAnswerSource?.Invoke(),
            () => HasAnswerSource && _onOpenAnswerSource is not null);
    }

    public string TurnId { get; }

    public PttMode Mode => _mode;

    public TurnModeInfo ModeInfo => _modeInfo;

    public string Question => _question;

    public string QuestionDisplay => string.IsNullOrWhiteSpace(_question) ? "Voice question" : _question;

    public string Answer => _answer;

    public string Status => _status;

    public string? ErrorMessage => _errorMessage;

    public string Model => _model;

    public int? SttMs => _sttMs;

    public int? TtftMs => _ttftMs;

    public int? TtsMs => _ttsMs;

    public int? TotalMs => _totalMs;

    public double MicLevel => _micLevel;

    public double RecordingElapsed => _recordingElapsed;

    public string MicLevelPercentText => $"{Math.Round(Math.Clamp(_micLevel, 0, 1) * 100)}%";

    public string RecordingElapsedText => RelativeTimeFormatter.FormatClock(_recordingElapsed);

    public bool IsPending => _isPending;

    public bool IsListening => string.Equals(_status, "listening", StringComparison.OrdinalIgnoreCase);

    public bool IsThinking => string.Equals(_status, "thinking", StringComparison.OrdinalIgnoreCase);

    public bool IsSpeaking => string.Equals(_status, "speaking", StringComparison.OrdinalIgnoreCase);

    public bool IsDone => string.Equals(_status, "done", StringComparison.OrdinalIgnoreCase);

    public bool IsCancelled => string.Equals(_status, "cancelled", StringComparison.OrdinalIgnoreCase);

    public bool IsError => string.Equals(_status, "error", StringComparison.OrdinalIgnoreCase);

    public bool IsStreaming => _isStreaming;

    public bool HasAnswerSource => _answerSourceGuide.Length > 0;

    public bool ShowAnswerSource => IsDone && HasAnswerSource;

    public string AnswerSourceLabel => _answerSourceGuide;

    public string AnswerSourceStage => _answerSourceStage;

    public bool HasAnswerSourceStage => _answerSourceStage.Length > 0;

    public string AnswerSourceAutomationName => HasAnswerSourceStage
        ? $"Show source: {_answerSourceGuide} · {_answerSourceStage}"
        : $"Show source: {_answerSourceGuide}";

    public string AnswerSourceTooltip => "Shows where this answer came from. Opens your game profile.";

    public ICommand OpenAnswerSourceCommand { get; }

    internal void ApplyAnswerSource(string? guideName, string? stageTitle)
    {
        string guide = (guideName ?? string.Empty).Trim();
        string stage = (stageTitle ?? string.Empty).Trim();
        if (string.Equals(_answerSourceGuide, guide, StringComparison.Ordinal)
            && string.Equals(_answerSourceStage, stage, StringComparison.Ordinal))
        {
            return;
        }

        _answerSourceGuide = guide;
        _answerSourceStage = stage;
        OnPropertyChanged(nameof(HasAnswerSource));
        OnPropertyChanged(nameof(ShowAnswerSource));
        OnPropertyChanged(nameof(AnswerSourceLabel));
        OnPropertyChanged(nameof(AnswerSourceStage));
        OnPropertyChanged(nameof(HasAnswerSourceStage));
        OnPropertyChanged(nameof(AnswerSourceAutomationName));
        if (OpenAnswerSourceCommand is RelayCommand command)
        {
            command.NotifyCanExecuteChanged();
        }
    }

    public bool IsReplaying => _isReplaying;

    public bool StopSpeakingVisible => _isStreaming || _isReplaying;

    public bool CancelInlineVisible => IsThinking || IsSpeaking;

    public string CancelInlineLabel => IsThinking ? "Cancel" : "Stop";

    public string CancelInlineTooltip => IsThinking ? "Cancel response (Esc)" : "Stop speaking (Esc)";

    public string CancelInlineAutomationName => IsThinking ? "Cancel response" : "Stop speaking";

    public bool CancelledBadgeVisible => IsCancelled;

    public bool CanCopy => !string.IsNullOrWhiteSpace(_answer);

    public bool CanCopyQuestion => !string.IsNullOrWhiteSpace(_question);

    public bool CanReplay => !_isPending && !IsStreaming && !_isReplaying && !string.IsNullOrWhiteSpace(_answer);

    public bool HasRetryableContent =>
        !string.IsNullOrWhiteSpace(_question)
        || _attachmentSummaries.Any(static attachment => attachment.Preview is not null);

    public bool CanRetry => IsFailed && HasRetryableContent && !_turnInProgress && !_retryDisabled;

    public bool MetaTextVisible => !string.IsNullOrWhiteSpace(MetaText);

    public bool HasAssistantActions => CanCopy || CanReplay || StopSpeakingVisible;

    public ICommand CopyAnswerCommand { get; }

    public ICommand CopyQuestionCommand { get; }

    public ICommand ReplayCommand { get; }

    public ICommand RetryCommand { get; }

    public ICommand StopSpeakingCommand { get; }

    public ICommand ToggleChipsCommand { get; }

    public bool HasErrorMessage =>
        IsError && !string.IsNullOrWhiteSpace(_errorMessage) && !_suppressInlineError;

    public bool IsFailed => IsError;

    public bool HasError => IsFailed;

    public ICommand? SwitchProviderCommand { get; init; }

    public bool ShowSwitchProvider => IsError && SwitchProviderCommand is not null
        && ErrorCardViewModel.IsProviderLimit(_errorMessage);

    public string ErrorMessageDisplay => _errorMessage ?? string.Empty;

    public ObservableCollection<AttachmentViewModel> Attachments { get; } = [];

    public IReadOnlyList<AttachmentSummary> AttachmentSummaries => _attachmentSummaries;

    public bool HasAttachments => Attachments.Count > 0;

    public ObservableCollection<ToolStepViewModel> ToolSteps { get; } = [];

    public bool HasToolSteps => ToolSteps.Count > 0;

    public ObservableCollection<MemoryChipViewModel> MemoryChanges { get; } = [];

    public ObservableCollection<MemoryChipViewModel> VisibleMemoryChanges { get; } = [];

    public bool HasMemoryChanges => MemoryChanges.Count > 0;

    public Trade2SearchCardViewModel? Trade2Search => _trade2Search;

    public bool HasTrade2Search => _trade2Search is not null;

    public WikiKnowledgeCardViewModel? WikiKnowledge => _wikiKnowledge;

    public bool HasWikiKnowledge => _wikiKnowledge is not null;

    public bool IsChipsExpanded => _isChipsExpanded;

    public bool HasMoreChips => MemoryChanges.Count > 3;

    public bool ChipsOverflow => MemoryChanges.Count > 3 && !_isChipsExpanded;

    public int HiddenChipCount => ChipsOverflow ? MemoryChanges.Count - 3 : 0;

    public string MoreChipsLabel => ChipsOverflow
        ? $"+{HiddenChipCount} more"
        : HasMoreChips && _isChipsExpanded
            ? "Show less"
            : string.Empty;

    public string MoreChipsTooltip => ChipsOverflow
        ? $"Show {HiddenChipCount} more changes"
        : "Show fewer changes";

    public string TotalSecondsText => _totalMs is int total
        ? ((total / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "s")
        : string.Empty;

    public string TimingsText
    {
        get
        {
            var parts = new List<string>(4);
            if (_sttMs is int stt)
            {
                parts.Add($"stt {stt} ms");
            }

            if (_ttftMs is int ttft)
            {
                parts.Add($"ttft {ttft} ms");
            }

            if (_ttsMs is int tts)
            {
                parts.Add($"tts {tts} ms");
            }

            if (_totalMs is int total)
            {
                parts.Add($"total {(total / 1000.0).ToString("0.0", CultureInfo.InvariantCulture)}s");
            }

            return string.Join(" \u00b7 ", parts);
        }
    }

    public bool HasDetailedTimings => _sttMs is not null || _ttftMs is not null || _ttsMs is not null;

    public string MetaText
    {
        get
        {
            var parts = new List<string>(2);
            if (TotalSecondsText.Length > 0)
            {
                parts.Add(TotalSecondsText);
            }

            if (!string.IsNullOrWhiteSpace(_model))
            {
                parts.Add(LlmModelCatalog.LabelFor(_model));
            }

            return string.Join(" \u00b7 ", parts);
        }
    }

    public string MetaTooltip
    {
        get
        {
            string timings = TimingsText;
            return timings.Length > 0 ? timings : _model;
        }
    }

    public bool MetaVisible => !string.IsNullOrWhiteSpace(MetaText) || CanCopy || CanReplay || StopSpeakingVisible;

    public string ModeActionText
    {
        get
        {
            if (_mode == PttMode.Typed)
            {
                return "Typed";
            }

            if (_captureMode is TurnCaptureModes.OpenMic or TurnCaptureModes.Conversation)
            {
                return _isPending ? "Listening" : "Hands-free";
            }

            if (_isPending)
            {
                return _captureMode == TurnCaptureModes.Tap ? "Listening" : "Holding";
            }

            return _captureMode == TurnCaptureModes.Tap ? "Tapped" : "Held";
        }
    }

    public string ModeMetaText
    {
        get
        {
            if (_mode == PttMode.Typed)
            {
                return "Typed question";
            }

            if (_captureMode is TurnCaptureModes.OpenMic or TurnCaptureModes.Conversation)
            {
                string baseLabel = _captureMode == TurnCaptureModes.OpenMic
                    ? "Hands-free voice"
                    : "Hands-free conversation";
                if (_isPending)
                {
                    return _captureMode == TurnCaptureModes.OpenMic
                        ? "Listening hands-free"
                        : "Listening hands-free conversation";
                }

                if (_hasImageAttachment || _mode == PttMode.Vision)
                {
                    return baseLabel + " + screenshot";
                }

                if (_hasClipboardAttachment)
                {
                    return baseLabel + " + item";
                }

                return baseLabel;
            }

            string key = _modeInfo.Key;
            return string.IsNullOrWhiteSpace(key)
                ? $"{ModeActionText} with {_modeInfo.Word}"
                : $"{ModeActionText} {key} with {_modeInfo.Word}";
        }
    }

    public bool ShowQuestionBlock => !_isPending || IsListening;

    public bool ShowAssistantBlock => !_isPending || !IsListening;

    public bool QuestionTextVisible => !IsListening && !_isPending;

    public bool ListeningVisible => IsListening;

    public bool ModeMetaVisible => ShowQuestionBlock;

    public bool StateBadgeVisible => IsThinking || IsSpeaking;

    public bool ThinkingBadgeVisible => IsThinking;

    public bool SpeakingBadgeVisible => IsSpeaking;

    public bool AnswerVisible => !string.IsNullOrWhiteSpace(_answer);

    public bool ShowStreamingCaret => _isStreaming;

    public bool ShowPlaceholder => !AnswerVisible && !_isStreaming && (IsThinking || IsSpeaking || IsCancelled);

    public string PlaceholderText => IsThinking
        ? "Thinking..."
        : IsSpeaking
            ? "Speaking..."
            : IsCancelled
                ? "Response cancelled."
                : string.Empty;

    public bool HasAnswerAndStreaming => AnswerVisible && _isStreaming;

    internal void Apply(
        TurnRecord turn,
        UiSnapshot snapshot,
        bool isLast,
        bool isPending,
        IReadOnlySet<int> pendingUndos)
    {
        ArgumentNullException.ThrowIfNull(pendingUndos);
        IReadOnlySet<(bool IsSoul, int Rev)> keyed = pendingUndos.Count == 0
            ? EmptyPendingUndos
            : pendingUndos.Select(rev => (false, rev)).ToHashSet();
        Apply(turn, snapshot, isLast, isPending, keyed);
    }

    private static readonly HashSet<(bool IsSoul, int Rev)> EmptyPendingUndos = [];

    internal void Apply(
        TurnRecord turn,
        UiSnapshot snapshot,
        bool isLast,
        bool isPending,
        IReadOnlySet<(bool IsSoul, int Rev)> pendingUndos)
    {
        ArgumentNullException.ThrowIfNull(turn);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(pendingUndos);

        _isPending = isPending;
        _turnInProgress = snapshot.State is UiState.Listening or UiState.Thinking or UiState.Speaking;
        _mode = turn.Mode;
        string captureMode = TurnCaptureModes.Normalize(turn.CaptureMode);
        if (captureMode.Length == 0)
        {
            captureMode = turn.Mode == PttMode.Typed
                ? TurnCaptureModes.Typed
                : TurnCaptureModes.Normalize(snapshot.Ui?.RecordingMode);
        }

        _captureMode = captureMode.Length > 0 ? captureMode : TurnCaptureModes.Hold;
        _suppressInlineError = false;
        _modeInfo = BuildModeInfo(snapshot, turn.Mode);
        _question = turn.Question ?? string.Empty;
        _answer = turn.Answer ?? string.Empty;
        _status = string.IsNullOrWhiteSpace(turn.Status) ? "thinking" : turn.Status;
        if (snapshot.State == UiState.Ready && IsActiveStatus(_status))
        {
            _status = "done";
        }

        _errorMessage = turn.ErrorMessage;
        _model = turn.Model ?? string.Empty;
        _sttMs = turn.SttMs;
        _ttftMs = turn.TtftMs;
        _ttsMs = turn.TtsMs;
        _totalMs = turn.TotalMs;

        double rawLevel = snapshot.MicLevel;
        _micLevel = double.IsFinite(rawLevel) ? Math.Clamp(rawLevel, 0, 1) : 0;
        _recordingElapsed = snapshot.RecordingElapsedS >= 0 && double.IsFinite(snapshot.RecordingElapsedS)
            ? snapshot.RecordingElapsedS
            : 0;

        _isStreaming = snapshot.State == UiState.Speaking
            && isLast
            && !string.Equals(_status, "done", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(_status, "error", StringComparison.OrdinalIgnoreCase)
            && !IsCancelled;

        bool turnActive = IsThinking || IsSpeaking;

        Attachments.Clear();
        _attachmentSummaries.Clear();
        _hasImageAttachment = false;
        _hasClipboardAttachment = false;
        if (turn.Attachments is not null)
        {
            foreach (AttachmentSummary attachment in turn.Attachments)
            {
                _attachmentSummaries.Add(attachment);
                Attachments.Add(new AttachmentViewModel(attachment, _onOpenImage));
                if (string.Equals(attachment.Kind, "image", StringComparison.OrdinalIgnoreCase))
                {
                    _hasImageAttachment = true;
                }
                else if (string.Equals(attachment.Kind, "clipboard", StringComparison.OrdinalIgnoreCase))
                {
                    _hasClipboardAttachment = true;
                }
            }
        }

        if (ToolSteps.Count == turn.ToolSteps?.Count)
        {
            for (int index = 0; index < ToolSteps.Count; index++)
            {
                ToolSteps[index].Apply(turn.ToolSteps[index], turnActive);
            }
        }
        else
        {
            ToolSteps.Clear();
            if (turn.ToolSteps is not null)
            {
                foreach (ToolStep step in turn.ToolSteps)
                {
                    ToolSteps.Add(new ToolStepViewModel(step.Label, step.Done, !step.Done && turnActive));
                }
            }
        }

        RebuildChips(turn.MemoryChanges, pendingUndos);
        SetTrade2Search(turn.Trade2Search);
        SetWikiKnowledge(turn.WikiKnowledge);
        NotifyAll();
    }

    internal void AppendToken(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        _answer += text;
        if (!IsDone && !IsError && !IsCancelled)
        {
            _status = "speaking";
            _isStreaming = true;
        }

        NotifyAll();
    }

    internal void MarkDone(string answer, TurnTimings? timings, string model)
    {
        _answer = answer ?? _answer;
        if (timings is not null)
        {
            _sttMs = timings.SttMs;
            _ttftMs = timings.TtftMs;
            _ttsMs = timings.TtsMs;
            _totalMs = timings.TotalMs;
        }

        if (!string.IsNullOrWhiteSpace(model))
        {
            _model = model;
        }

        _status = "done";
        _isStreaming = false;
        _isPending = false;
        NotifyAll();
    }

    internal void MarkCancelled(string partialAnswer, TurnTimings? timings, string model)
    {
        _answer = partialAnswer ?? _answer;
        if (timings is not null)
        {
            _sttMs = timings.SttMs;
            _ttftMs = timings.TtftMs;
            _ttsMs = timings.TtsMs;
            _totalMs = timings.TotalMs;
        }

        if (!string.IsNullOrWhiteSpace(model))
        {
            _model = model;
        }

        _status = "cancelled";
        _isStreaming = false;
        _isPending = false;
        NotifyAll();
    }

    internal void CloseActiveStatus()
    {
        if (!IsActiveStatus(_status))
        {
            return;
        }

        _status = "done";
        _isStreaming = false;
        NotifyAll();
    }

    internal void SyncInlineErrorSuppression(string? errorCardMessage)
    {
        bool suppress = !string.IsNullOrEmpty(errorCardMessage)
            && IsError
            && !string.IsNullOrWhiteSpace(_errorMessage)
            && string.Equals(_errorMessage, errorCardMessage, StringComparison.Ordinal);
        if (_suppressInlineError == suppress)
        {
            return;
        }

        _suppressInlineError = suppress;
        OnPropertyChanged(nameof(HasErrorMessage));
    }

    public void SetReplaying(bool isReplaying)
    {
        if (_isReplaying == isReplaying)
        {
            return;
        }

        _isReplaying = isReplaying;
        OnPropertyChanged(nameof(IsReplaying));
        OnPropertyChanged(nameof(StopSpeakingVisible));
        OnPropertyChanged(nameof(CanReplay));
        OnPropertyChanged(nameof(HasAssistantActions));
        OnPropertyChanged(nameof(MetaVisible));
        if (ReplayCommand is RelayCommand replay)
        {
            replay.NotifyCanExecuteChanged();
        }
    }

    internal void SetTurnInProgress(bool inProgress)
    {
        if (_turnInProgress == inProgress)
        {
            return;
        }

        _turnInProgress = inProgress;
        OnPropertyChanged(nameof(CanRetry));
        if (RetryCommand is RelayCommand retry)
        {
            retry.NotifyCanExecuteChanged();
        }
    }

    internal void DisableRetry()
    {
        if (_retryDisabled)
        {
            return;
        }

        _retryDisabled = true;
        OnPropertyChanged(nameof(CanRetry));
        if (RetryCommand is RelayCommand retry)
        {
            retry.NotifyCanExecuteChanged();
        }
    }

    private void ExecuteRetry()
    {
        if (!CanRetry)
        {
            return;
        }

        _onRetry?.Invoke(TurnId);
    }

    internal void UpdateLiveLevel(double micLevel, double recordingElapsed)
    {
        double nextLevel = double.IsFinite(micLevel) ? Math.Clamp(micLevel, 0, 1) : 0;
        double nextElapsed = double.IsFinite(recordingElapsed) && recordingElapsed >= 0
            ? recordingElapsed
            : 0;
        if (Math.Abs(_micLevel - nextLevel) < 0.0001 && Math.Abs(_recordingElapsed - nextElapsed) < 0.0001)
        {
            return;
        }

        bool levelChanged = Math.Abs(_micLevel - nextLevel) >= 0.0001;
        bool elapsedChanged = Math.Abs(_recordingElapsed - nextElapsed) >= 0.0001;
        _micLevel = nextLevel;
        _recordingElapsed = nextElapsed;
        if (levelChanged)
        {
            OnPropertyChanged(nameof(MicLevel));
            OnPropertyChanged(nameof(MicLevelPercentText));
        }

        if (elapsedChanged)
        {
            OnPropertyChanged(nameof(RecordingElapsed));
            OnPropertyChanged(nameof(RecordingElapsedText));
        }
    }

    internal void ToggleChips()
    {
        if (!HasMoreChips)
        {
            return;
        }

        _isChipsExpanded = !_isChipsExpanded;
        UpdateVisibleChips();
        OnPropertyChanged(nameof(IsChipsExpanded));
        NotifyChipLayout();
    }

    internal void SetUndoPending(int rev, bool pending)
    {
        SetUndoPending(isSoul: false, rev, pending);
    }

    internal void SetUndoPending(ChangeKind kind, int rev, bool pending)
    {
        SetUndoPending(kind == ChangeKind.Soul, rev, pending);
    }

    private void SetUndoPending(bool isSoul, int rev, bool pending)
    {
        foreach (MemoryChipViewModel chip in MemoryChanges)
        {
            if ((chip.Kind == ChangeKind.Soul) == isSoul && chip.Rev == rev)
            {
                chip.UndoPending = pending;
            }
        }
    }

    internal void MarkUndone(int rev)
    {
        MarkUndone(isSoul: false, rev);
    }

    internal void MarkUndone(ChangeKind kind, int rev)
    {
        MarkUndone(kind == ChangeKind.Soul, rev);
    }

    private void MarkUndone(bool isSoul, int rev)
    {
        foreach (MemoryChipViewModel chip in MemoryChanges)
        {
            if ((chip.Kind == ChangeKind.Soul) == isSoul && chip.Rev == rev)
            {
                chip.UndoPending = false;
                chip.Undone = true;
            }
        }

        UpdateVisibleChips();
    }

    internal void AddMemoryChip(MemoryChangeInfo change, bool isPending)
    {
        ArgumentNullException.ThrowIfNull(change);
        foreach (MemoryChipViewModel existing in MemoryChanges)
        {
            if (existing.Kind == change.Kind && existing.Rev == change.Rev)
            {
                return;
            }
        }

        MemoryChanges.Add(CreateChip(change, isPending));
        UpdateVisibleChips();
        NotifyChipLayout();
    }

    internal static TurnModeInfo BuildModeInfo(UiSnapshot snapshot, PttMode mode)
    {
        HotkeysConfigView keys = snapshot.Hotkeys ?? new HotkeysConfigView();
        return mode switch
        {
            PttMode.Typed => new TurnModeInfo("Enter", "IconEdit", "typed"),
            PttMode.Clipboard => new TurnModeInfo(
                string.IsNullOrWhiteSpace(keys.PttClipboard) ? "Voice + Clipboard" : keys.PttClipboard,
                "IconClipboard",
                "item"),
            PttMode.Voice => new TurnModeInfo(
                !string.IsNullOrWhiteSpace(keys.PttVoiceOnly)
                    ? keys.PttVoiceOnly
                    : !string.IsNullOrWhiteSpace(keys.Conversation)
                        ? keys.Conversation
                        : string.Empty,
                "IconMic",
                "voice"),
            _ => new TurnModeInfo(
                string.IsNullOrWhiteSpace(keys.PttVision) ? "F9" : keys.PttVision,
                "IconScreen",
                "screen"),
        };
    }

    private static bool IsActiveStatus(string status)
    {
        return string.Equals(status, "thinking", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "speaking", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "listening", StringComparison.OrdinalIgnoreCase);
    }

    internal void SetTrade2Search(Trade2SearchOffer? offer)
    {
        Trade2SearchOffer? sanitized = SnapshotBuilder.TrySanitizeTrade2Search(offer);
        if (sanitized is null)
        {
            if (_trade2Search is null)
            {
                return;
            }

            _trade2Search.Dispose();
            _trade2Search = null;
            OnPropertyChanged(nameof(Trade2Search));
            OnPropertyChanged(nameof(HasTrade2Search));
            return;
        }

        if (_trade2Search is not null
            && string.Equals(_trade2Search.UriText, sanitized.Uri, StringComparison.Ordinal)
            && string.Equals(_trade2Search.League, sanitized.League, StringComparison.Ordinal)
            && _trade2Search.SummaryPills.SequenceEqual(sanitized.SummaryPills, StringComparer.Ordinal)
            && _trade2Search.Warnings.SequenceEqual(sanitized.Warnings, StringComparer.Ordinal))
        {
            return;
        }

        _trade2Search?.Dispose();
        _trade2Search = new Trade2SearchCardViewModel(
            sanitized,
            _onOpenTrade2Uri,
            _onCopyTrade2Link,
            _onTrade2Error,
            _dispatcher);
        OnPropertyChanged(nameof(Trade2Search));
        OnPropertyChanged(nameof(HasTrade2Search));
    }

    internal void DisposeTrade2()
    {
        if (_trade2Search is not null)
        {
            _trade2Search.Dispose();
            _trade2Search = null;
        }

        _wikiKnowledge = null;
    }

    internal void SetWikiKnowledge(WikiKnowledgeCardInfo? info)
    {
        WikiKnowledgeCardInfo? sanitized = SnapshotBuilder.TrySanitizeWikiKnowledge(info, _wikiIconCacheRoot);
        if (sanitized is null)
        {
            if (_wikiKnowledge is null)
            {
                return;
            }

            _wikiKnowledge = null;
            OnPropertyChanged(nameof(WikiKnowledge));
            OnPropertyChanged(nameof(HasWikiKnowledge));
            return;
        }

        if (_wikiKnowledge is not null
            && string.Equals(_wikiKnowledge.Title, sanitized.Title, StringComparison.Ordinal)
            && string.Equals(_wikiKnowledge.KindLabel, sanitized.KindLabel, StringComparison.Ordinal)
            && string.Equals(_wikiKnowledge.Summary, sanitized.Summary, StringComparison.Ordinal)
            && string.Equals(_wikiKnowledge.SourceUriText, sanitized.SourceUri, StringComparison.Ordinal)
            && string.Equals(_wikiKnowledge.CachedIconPath, sanitized.CachedIconPath, StringComparison.Ordinal)
            && _wikiKnowledge.FromCache == sanitized.FromCache
            && _wikiKnowledge.KeyFacts.SequenceEqual(sanitized.KeyFacts, StringComparer.Ordinal))
        {
            return;
        }

        _wikiKnowledge = new WikiKnowledgeCardViewModel(
            sanitized,
            _onOpenWikiUri,
            _onWikiError,
            _wikiIconCacheRoot);
        OnPropertyChanged(nameof(WikiKnowledge));
        OnPropertyChanged(nameof(HasWikiKnowledge));
    }

    private void RebuildChips(
        IReadOnlyList<MemoryChangeInfo>? changes,
        IReadOnlySet<(bool IsSoul, int Rev)> pendingUndos)
    {
        MemoryChanges.Clear();
        if (changes is not null)
        {
            foreach (MemoryChangeInfo change in changes)
            {
                bool isPending = pendingUndos.Contains((change.Kind == ChangeKind.Soul, change.Rev));
                MemoryChanges.Add(CreateChip(change, isPending));
            }
        }

        UpdateVisibleChips();
    }

    private MemoryChipViewModel CreateChip(MemoryChangeInfo change, bool isPending)
    {
        MemoryChipViewModel chip = _onUndoByKind is not null
            ? new MemoryChipViewModel(change, _onUndoByKind)
            : new MemoryChipViewModel(change, _onUndo);
        if (isPending)
        {
            chip.UndoPending = true;
        }

        return chip;
    }

    private void UpdateVisibleChips()
    {
        VisibleMemoryChanges.Clear();
        int take = ChipsOverflow ? 3 : MemoryChanges.Count;
        for (int index = 0; index < take; index++)
        {
            VisibleMemoryChanges.Add(MemoryChanges[index]);
        }
    }

    private void NotifyChipLayout()
    {
        OnPropertyChanged(nameof(HasMemoryChanges));
        OnPropertyChanged(nameof(HasMoreChips));
        OnPropertyChanged(nameof(ChipsOverflow));
        OnPropertyChanged(nameof(HiddenChipCount));
        OnPropertyChanged(nameof(MoreChipsLabel));
        OnPropertyChanged(nameof(MoreChipsTooltip));
        if (ToggleChipsCommand is RelayCommand relay)
        {
            relay.NotifyCanExecuteChanged();
        }
    }

    private void NotifyAll()
    {
        string[] names =
        [
            nameof(Mode),
            nameof(ModeInfo),
            nameof(Question),
            nameof(QuestionDisplay),
            nameof(Answer),
            nameof(Status),
            nameof(ErrorMessage),
            nameof(ErrorMessageDisplay),
            nameof(ShowSwitchProvider),
            nameof(Model),
            nameof(SttMs),
            nameof(TtftMs),
            nameof(TtsMs),
            nameof(TotalMs),
            nameof(MicLevel),
            nameof(RecordingElapsed),
            nameof(MicLevelPercentText),
            nameof(RecordingElapsedText),
            nameof(IsPending),
            nameof(IsListening),
            nameof(IsThinking),
            nameof(IsSpeaking),
            nameof(IsDone),
            nameof(IsCancelled),
            nameof(CancelledBadgeVisible),
            nameof(IsError),
            nameof(IsStreaming),
            nameof(IsReplaying),
            nameof(StopSpeakingVisible),
            nameof(CancelInlineVisible),
            nameof(CancelInlineLabel),
            nameof(CancelInlineTooltip),
            nameof(CancelInlineAutomationName),
            nameof(CanCopy),
            nameof(CanCopyQuestion),
            nameof(CanReplay),
            nameof(HasRetryableContent),
            nameof(CanRetry),
            nameof(MetaTextVisible),
            nameof(HasAssistantActions),
            nameof(HasErrorMessage),
            nameof(IsFailed),
            nameof(HasError),
            nameof(HasAttachments),
            nameof(HasToolSteps),
            nameof(HasMemoryChanges),
            nameof(Trade2Search),
            nameof(HasTrade2Search),
            nameof(WikiKnowledge),
            nameof(HasWikiKnowledge),
            nameof(IsChipsExpanded),
            nameof(HasMoreChips),
            nameof(ChipsOverflow),
            nameof(HiddenChipCount),
            nameof(MoreChipsLabel),
            nameof(MoreChipsTooltip),
            nameof(TotalSecondsText),
            nameof(TimingsText),
            nameof(HasDetailedTimings),
            nameof(MetaText),
            nameof(MetaTooltip),
            nameof(MetaVisible),
            nameof(ModeActionText),
            nameof(ModeMetaText),
            nameof(ShowQuestionBlock),
            nameof(ShowAssistantBlock),
            nameof(QuestionTextVisible),
            nameof(ListeningVisible),
            nameof(ModeMetaVisible),
            nameof(StateBadgeVisible),
            nameof(ThinkingBadgeVisible),
            nameof(SpeakingBadgeVisible),
            nameof(AnswerVisible),
            nameof(ShowAnswerSource),
            nameof(ShowStreamingCaret),
            nameof(ShowPlaceholder),
            nameof(PlaceholderText),
            nameof(HasAnswerAndStreaming),
        ];

        foreach (string name in names)
        {
            OnPropertyChanged(name);
        }

        NotifyChipLayout();
        if (CopyAnswerCommand is RelayCommand copy)
        {
            copy.NotifyCanExecuteChanged();
        }

        if (CopyQuestionCommand is RelayCommand copyQuestion)
        {
            copyQuestion.NotifyCanExecuteChanged();
        }

        if (ReplayCommand is RelayCommand replay)
        {
            replay.NotifyCanExecuteChanged();
        }

        if (RetryCommand is RelayCommand retry)
        {
            retry.NotifyCanExecuteChanged();
        }
    }
}

public sealed class WikiKnowledgeCardViewModel : ObservableObject
{
    public const int MaxDisplayedFacts = 3;

    private readonly Action<Uri>? _onOpenUri;
    private readonly Action<string>? _onError;
    private readonly ImageSource? _iconImage;

    public WikiKnowledgeCardViewModel(
        WikiKnowledgeCardInfo info,
        Action<Uri>? onOpenUri = null,
        Action<string>? onError = null,
        string? iconCacheRoot = null)
    {
        ArgumentNullException.ThrowIfNull(info);
        _onOpenUri = onOpenUri;
        _onError = onError;
        Title = info.Title ?? string.Empty;
        KindLabel = string.IsNullOrWhiteSpace(info.KindLabel) ? "Wiki" : info.KindLabel;
        Summary = info.Summary ?? string.Empty;
        KeyFacts = info.KeyFacts is { Count: > 0 } ? [.. info.KeyFacts] : [];
        DisplayFacts = KeyFacts.Count <= MaxDisplayedFacts
            ? KeyFacts
            : KeyFacts.Take(MaxDisplayedFacts).ToArray();
        SourceUriText = info.SourceUri ?? string.Empty;
        CachedIconPath = info.CachedIconPath ?? string.Empty;
        FromCache = info.FromCache;
        _iconImage = WikiIconLoader.LoadSafeIcon(CachedIconPath, iconCacheRoot);
        OpenCommand = new RelayCommand(ExecuteOpen, () => HasSourceUri);
    }

    public string Title { get; }

    public string KindLabel { get; }

    public string Summary { get; }

    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);

    public IReadOnlyList<string> KeyFacts { get; }

    public IReadOnlyList<string> DisplayFacts { get; }

    public bool HasKeyFacts => DisplayFacts.Count > 0;

    public string SourceUriText { get; }

    public bool HasSourceUri => TryGetValidatedUri(out _);

    public string CachedIconPath { get; }

    public bool FromCache { get; }

    public ImageSource? IconImage => _iconImage;

    public bool HasIconImage => _iconImage is not null;

    public bool HasFallbackIcon => _iconImage is null;

    public string FallbackIconKey => KindLabel switch
    {
        "Item" => "IconShield",
        "Skill Gem" => "IconGem",
        "Boss" => "IconSwords",
        _ => "IconBook",
    };

    public string OpenButtonTooltip => $"Open {Title} on poe2wiki.net";

    public ICommand OpenCommand { get; }

    public void ExecuteOpen()
    {
        if (!TryGetValidatedUri(out Uri? uri))
        {
            _onError?.Invoke("Blocked invalid poe2wiki.net link.");
            return;
        }

        _onOpenUri?.Invoke(uri);
    }

    private bool TryGetValidatedUri([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(SourceUriText))
        {
            return false;
        }

        if (!Uri.TryCreate(SourceUriText, UriKind.Absolute, out Uri? parsed))
        {
            return false;
        }

        if (!Poe2WikiNetworkGuard.IsAllowedWikiPageUri(parsed))
        {
            return false;
        }

        uri = parsed;
        return true;
    }
}

public sealed class Trade2SearchCardViewModel : ObservableObject, IDisposable
{
    public static readonly TimeSpan DefaultCopiedResetDelay = TimeSpan.FromSeconds(2);

    private readonly Action<Uri>? _onOpenUri;
    private readonly Action<string>? _onCopyLink;
    private readonly Action<string>? _onError;
    private readonly IUiDispatcher? _dispatcher;
    private readonly TimeSpan _copiedResetDelay;
    private readonly object _copyLock = new();
    private CancellationTokenSource? _copyResetCts;
    private int _copyVersion;
    private bool _isCopied;
    private int _disposed;

    public Trade2SearchCardViewModel(
        Trade2SearchOffer offer,
        Action<Uri>? onOpenUri = null,
        Action<string>? onCopyLink = null,
        Action<string>? onError = null,
        IUiDispatcher? dispatcher = null,
        TimeSpan? copiedResetDelay = null)
    {
        ArgumentNullException.ThrowIfNull(offer);
        _onOpenUri = onOpenUri;
        _onCopyLink = onCopyLink;
        _onError = onError;
        _dispatcher = dispatcher;
        _copiedResetDelay = copiedResetDelay is TimeSpan delay && delay > TimeSpan.Zero
            ? delay
            : DefaultCopiedResetDelay;
        UriText = offer.Uri ?? string.Empty;
        League = string.IsNullOrWhiteSpace(offer.League)
            ? Poe2TradeLeagues.DefaultSeasonalLeague
            : offer.League;
        Summary = offer.Summary ?? string.Empty;
        SummaryPills = offer.SummaryPills is { Count: > 0 } ? [.. offer.SummaryPills] : [];
        Warnings = offer.Warnings is { Count: > 0 } ? [.. offer.Warnings] : [];
        OpenCommand = new RelayCommand(ExecuteOpen, () => !string.IsNullOrWhiteSpace(UriText));
        CopyCommand = new RelayCommand(ExecuteCopy, () => !string.IsNullOrWhiteSpace(UriText));
    }

    public string UriText { get; }

    public string League { get; }

    public string Summary { get; }

    public IReadOnlyList<string> SummaryPills { get; }

    public bool HasSummaryPills => SummaryPills.Count > 0;

    public IReadOnlyList<string> Warnings { get; }

    public string WarningsText => string.Join(" ", Warnings);

    public bool HasWarnings => Warnings.Count > 0;

    public string OpenButtonTooltip => $"Open PoE2 Trade2 search in browser ({League})";

    public bool IsCopied
    {
        get => _isCopied;
        private set
        {
            if (!SetProperty(ref _isCopied, value))
            {
                return;
            }

            OnPropertyChanged(nameof(CopyButtonLabel));
            OnPropertyChanged(nameof(CopyButtonIcon));
        }
    }

    public string CopyButtonLabel => _isCopied ? "Copied" : "Copy link";

    public string CopyButtonIcon => _isCopied ? "IconCheck" : "IconCopy";

    public ICommand OpenCommand { get; }

    public ICommand CopyCommand { get; }

    public void ExecuteOpen()
    {
        if (!TryGetValidatedUri(out Uri? uri))
        {
            _onError?.Invoke("Blocked invalid Trade2 search link.");
            return;
        }

        _onOpenUri?.Invoke(uri);
    }

    public void ExecuteCopy()
    {
        if (!TryGetValidatedUri(out Uri? uri))
        {
            _onError?.Invoke("Blocked invalid Trade2 search link.");
            return;
        }

        if (_onCopyLink is null)
        {
            return;
        }

        try
        {
            _onCopyLink(uri.OriginalString);
        }
        catch (COMException)
        {
            _onError?.Invoke("Could not copy Trade2 link to clipboard.");
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _onError?.Invoke("Could not copy Trade2 link to clipboard.");
            return;
        }

        MarkCopiedTemporarily();
    }

    public void ResetCopyState()
    {
        CancelCopyReset();
        if (_isCopied)
        {
            IsCopied = false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CancelCopyReset();
    }

    private bool TryGetValidatedUri([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(UriText))
        {
            return false;
        }

        if (!Uri.TryCreate(UriText, UriKind.Absolute, out Uri? parsed))
        {
            return false;
        }

        if (!Poe2TradeLinkBuilder.IsAllowedTrade2Uri(parsed))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private void MarkCopiedTemporarily()
    {
        int version;
        CancellationTokenSource next;
        CancellationTokenSource? previous;
        lock (_copyLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            version = ++_copyVersion;
            previous = _copyResetCts;
            next = new CancellationTokenSource();
            _copyResetCts = next;
        }

        SafeCancel(previous);

        IsCopied = true;
        _ = RunCopyResetAsync(next, version);
    }

    private async Task RunCopyResetAsync(CancellationTokenSource cts, int version)
    {
        try
        {
            await Task.Delay(_copiedResetDelay, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        finally
        {
            lock (_copyLock)
            {
                if (ReferenceEquals(_copyResetCts, cts))
                {
                    _copyResetCts = null;
                }
            }

            cts.Dispose();
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        bool isCurrent;
        lock (_copyLock)
        {
            isCurrent = Volatile.Read(ref _disposed) == 0 && version == _copyVersion;
        }

        if (!isCurrent)
        {
            return;
        }

        if (_dispatcher is not null)
        {
            _dispatcher.BeginInvoke(() =>
            {
                bool shouldReset;
                lock (_copyLock)
                {
                    shouldReset = Volatile.Read(ref _disposed) == 0 && version == _copyVersion;
                }

                if (shouldReset)
                {
                    IsCopied = false;
                }
            });
        }
        else
        {
            bool shouldReset;
            lock (_copyLock)
            {
                shouldReset = Volatile.Read(ref _disposed) == 0 && version == _copyVersion;
            }

            if (shouldReset)
            {
                IsCopied = false;
            }
        }
    }

    private void CancelCopyReset()
    {
        CancellationTokenSource? cts;
        lock (_copyLock)
        {
            _copyVersion++;
            cts = _copyResetCts;
            _copyResetCts = null;
        }

        SafeCancel(cts);
    }

    private static void SafeCancel(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}

public sealed class CompactionDividerItem
{
    public CompactionDividerItem(CompactionMarker marker, ICommand? viewHandoffCommand)
    {
        ArgumentNullException.ThrowIfNull(marker);
        Marker = marker;
        ViewHandoffCommand = marker.IsContextReload ? null : viewHandoffCommand;
    }

    public CompactionMarker Marker { get; }

    public bool IsContextReload => Marker.IsContextReload;

    public bool ShowViewHandoff => !IsContextReload;

    public string IconKey => IsContextReload ? "IconRefresh" : "IconCompact";

    public string Message => IsContextReload
        ? (string.IsNullOrWhiteSpace(Marker.Label)
            ? CompactionMarker.DefaultContextReloadLabel
            : Marker.Label)
        : "Chat compacted. Handoff saved.";

    public string? AfterTurnId => Marker.AfterTurnId;

    public string Reason => Marker.Reason;

    public ICommand? ViewHandoffCommand { get; }
}

public sealed class SessionRestoreDividerItem
{
    public SessionRestoreDividerItem(UiSessionRestoredInfo restored)
    {
        ArgumentNullException.ThrowIfNull(restored);
        SessionId = restored.SessionId ?? string.Empty;
        Title = "Earlier in this chat";
        RelativeTime = RelativeTimeFormatter.FormatRelative(restored.UpdatedAt, useYesterday: true);
    }

    public string SessionId { get; }

    public string Title { get; }

    public string RelativeTime { get; }
}

public sealed class CompactionNoticeItem
{
    public bool IsFailed { get; init; }

    public bool IsCancelled { get; init; }

    public string Message { get; init; } = string.Empty;

    public ICommand? RetryCommand { get; init; }

    public ICommand? ResetCommand { get; init; }
}

public sealed class ErrorCardViewModel
{
    private static readonly string[] ProviderLimitPhrases =
    [
        "quota reached",
        "quota exceeded",
        "quota exhausted",
        "quota limit",
        "out of quota",
        "insufficient quota",
        "exceeded your current quota",
        "daily limit",
        "free limit",
        "usage limit",
        "rate limit",
        "rate limited",
        "too many requests",
        "resource exhausted",
        "http 429",
        "status 429",
        "code 429",
        "error 429",
    ];

    internal static bool IsProviderLimit(string? message, string? errorCode = null)
    {
        if (IsProviderLimitCode(errorCode))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        string normalized = NormalizeProviderLimitText(message);
        foreach (string phrase in ProviderLimitPhrases)
        {
            if (normalized.Contains(phrase, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProviderLimitCode(string? errorCode)
    {
        if (string.IsNullOrWhiteSpace(errorCode))
        {
            return false;
        }

        string normalized = NormalizeProviderLimitText(errorCode);
        return normalized is "quota exhausted" or "rate limited" or "too many requests"
            or "resource exhausted" or "insufficient quota" or "http 429" or "status 429";
    }

    private static string NormalizeProviderLimitText(string text)
    {
        var builder = new StringBuilder(text.Length);
        bool pendingSpace = false;
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                if (pendingSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                pendingSpace = false;
                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                pendingSpace = true;
            }
        }

        return builder.ToString();
    }

    public string Code { get; init; } = string.Empty;

    public string Title { get; init; } = "Something went wrong";

    public string Message { get; init; } = string.Empty;

    public string Hint { get; init; } = string.Empty;

    public string ActionLabel => IsProviderLimit(Message, Code) ? "Switch provider" : "Reset session";

    public bool HasHint => !string.IsNullOrWhiteSpace(Hint);

    public ICommand? ResetCommand { get; init; }
}

public sealed class WarmupRowViewModel : ObservableObject
{
    private string _id = string.Empty;
    private string _label = string.Empty;
    private string _detail = string.Empty;
    private bool _isDone;
    private bool _isRunning;
    private bool _isWaiting;
    private bool _isFailed;
    private double? _progressPercent;

    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value);
    }

    public string Label
    {
        get => _label;
        set => SetProperty(ref _label, value);
    }

    public string Detail
    {
        get => _detail;
        set => SetProperty(ref _detail, value);
    }

    public bool IsDone
    {
        get => _isDone;
        set => SetStatusProperty(ref _isDone, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        set => SetStatusProperty(ref _isRunning, value);
    }

    public bool IsWaiting
    {
        get => _isWaiting;
        set => SetStatusProperty(ref _isWaiting, value);
    }

    public bool IsFailed
    {
        get => _isFailed;
        set => SetStatusProperty(ref _isFailed, value);
    }

    public double? ProgressPercent
    {
        get => _progressPercent;
        set => SetStatusProperty(ref _progressPercent, value);
    }

    public string StatusText => IsDone
        ? "Ready"
        : IsFailed
            ? "Error"
            : IsRunning
                ? ProgressPercent is double percent && double.IsFinite(percent)
                    ? Math.Round(percent).ToString("0", CultureInfo.InvariantCulture) + "%"
                    : "Loading"
                : "Waiting";

    internal void Apply(WarmupStepInfo step)
    {
        ArgumentNullException.ThrowIfNull(step);
        Id = step.Id ?? string.Empty;
        Label = step.Label ?? string.Empty;
        Detail = step.Detail ?? string.Empty;
        IsDone = step.State == WarmupStepState.Done;
        IsRunning = step.State == WarmupStepState.Running;
        IsWaiting = step.State == WarmupStepState.Waiting;
        IsFailed = step.State == WarmupStepState.Failed;
        ProgressPercent = step.ProgressPercent;
    }

    internal void Update(
        string id,
        string label,
        string detail,
        bool isDone,
        bool isRunning,
        bool isWaiting,
        bool isFailed,
        double? progressPercent)
    {
        Id = id;
        Label = label;
        Detail = detail;
        IsDone = isDone;
        IsRunning = isRunning;
        IsWaiting = isWaiting;
        IsFailed = isFailed;
        ProgressPercent = progressPercent;
    }

    private bool SetStatusProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (!SetProperty(ref field, value, propertyName))
        {
            return false;
        }

        OnPropertyChanged(nameof(StatusText));
        return true;
    }
}
