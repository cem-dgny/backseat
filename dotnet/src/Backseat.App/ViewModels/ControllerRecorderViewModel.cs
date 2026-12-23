using System.Collections.ObjectModel;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;

namespace Backseat.App.ViewModels;

/// <summary>
/// Per-row controller hotkey binding state rendered by ControllerBindRowControl.
/// </summary>
public sealed class ControllerBindFieldViewModel : ObservableObject
{
    private readonly RelayCommand _clearCommand;
    private string _canonicalBinding = string.Empty;
    private string _displayBinding = NotSetText;
    private string _pillText = NotSetText;
    private string _glyphStyle = "auto";
    private string _detectedFamily = string.Empty;
    private bool _isRecording;
    private string _warningText = string.Empty;
    private string _errorText = string.Empty;
    private string _hintText = string.Empty;

    public const string NotSetText = "Not set";

    public ControllerBindFieldViewModel(
        string actionKey,
        string title,
        string description,
        bool isVoiceAction = false,
        string canonicalBinding = "",
        Action<ControllerBindFieldViewModel>? onRecord = null,
        Action<ControllerBindFieldViewModel>? onClear = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(description);

        ActionKey = actionKey;
        Title = title;
        Description = description;
        IsVoiceAction = isVoiceAction;
        _canonicalBinding = (canonicalBinding ?? string.Empty).Trim();
        _displayBinding = FormatDisplayBinding(_canonicalBinding, _glyphStyle, _detectedFamily);
        _pillText = _displayBinding;

        RecordCommand = new RelayCommand(() => onRecord?.Invoke(this));
        _clearCommand = new RelayCommand(() => onClear?.Invoke(this), () => CanClear);
        ClearCommand = _clearCommand;
    }

    public string ActionKey { get; }

    public string Title { get; }

    public string Description { get; }

    public bool IsVoiceAction { get; }

    public string CanonicalBinding
    {
        get => _canonicalBinding;
        set
        {
            string next = (value ?? string.Empty).Trim();
            if (SetProperty(ref _canonicalBinding, next))
            {
                DisplayBinding = FormatDisplayBinding(next, _glyphStyle, _detectedFamily);
                if (!_isRecording)
                {
                    PillText = _displayBinding;
                }

                RaiseBindingStateChanged();
            }
        }
    }

    public string DisplayBinding
    {
        get => _displayBinding;
        private set
        {
            string next = string.IsNullOrWhiteSpace(value) ? NotSetText : value;
            if (SetProperty(ref _displayBinding, next))
            {
                OnPropertyChanged(nameof(AutomationName));
            }
        }
    }

    public string PillText
    {
        get => _pillText;
        internal set
        {
            string next = string.IsNullOrWhiteSpace(value) ? NotSetText : value;
            if (SetProperty(ref _pillText, next))
            {
                OnPropertyChanged(nameof(AutomationName));
            }
        }
    }

    public bool IsRecording
    {
        get => _isRecording;
        internal set
        {
            if (SetProperty(ref _isRecording, value))
            {
                if (!value)
                {
                    PillText = _displayBinding;
                }

                RaiseBindingStateChanged();
            }
        }
    }

    public bool HasBinding => _canonicalBinding.Length > 0;

    public bool CanClear => HasBinding && !IsRecording;

    public string WarningText
    {
        get => _warningText;
        internal set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _warningText, next))
            {
                OnPropertyChanged(nameof(HasWarning));
            }
        }
    }

    public bool HasWarning => !string.IsNullOrWhiteSpace(_warningText);

    public string ErrorText
    {
        get => _errorText;
        internal set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _errorText, next))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(_errorText);

    public string HintText
    {
        get => _hintText;
        internal set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _hintText, next))
            {
                OnPropertyChanged(nameof(HasHint));
            }
        }
    }

    public bool HasHint => !string.IsNullOrWhiteSpace(_hintText);

    public string AutomationName => $"{Title} controller hotkey: {PillText}";

    public string ClearAutomationName => $"Clear {Title} controller hotkey";

    public ICommand RecordCommand { get; }

    public ICommand ClearCommand { get; }

    internal void ApplyPresentation(string glyphStyle, string detectedFamily, string? warningText)
    {
        _glyphStyle = NormalizeGlyphStyle(glyphStyle);
        _detectedFamily = (detectedFamily ?? string.Empty).Trim().ToLowerInvariant();
        DisplayBinding = FormatDisplayBinding(_canonicalBinding, _glyphStyle, _detectedFamily);
        if (!_isRecording)
        {
            PillText = _displayBinding;
        }

        WarningText = warningText ?? string.Empty;
    }

    internal static string FormatDisplayBinding(string canonicalBinding, string glyphStyle, string? detectedFamily)
    {
        if (string.IsNullOrWhiteSpace(canonicalBinding))
        {
            return NotSetText;
        }

        if (ControllerChordParser.TryParse(canonicalBinding, out ControllerButtons buttons, out _)
            && buttons != ControllerButtons.None)
        {
            return ControllerChordParser.FormatDisplay(buttons, glyphStyle, detectedFamily);
        }

        return canonicalBinding;
    }

    private static string NormalizeGlyphStyle(string? value)
    {
        string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return normalized is "xbox" or "playstation" or "nintendo" ? normalized : "auto";
    }

    private void RaiseBindingStateChanged()
    {
        OnPropertyChanged(nameof(HasBinding));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(AutomationName));
        _clearCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>
/// Coordinates union-on-release controller chord recording across controller
/// hotkey rows, with 2-button cap, 40 ms hold debounce, inactivity auto-cancel,
/// and live dispatch suppression.
/// </summary>
public sealed class ControllerRecorderViewModel : ObservableObject, IDisposable
{
    public const string RecordingPromptText = "Press button or 2-button chord...";
    public const string NoControllerPromptText = "No controller connected - connect pad or press Esc";
    public const string MaxButtonsHintText = "Max 2 buttons per chord";
    public const double MinHoldSeconds = 0.040;
    public const int MaxChordButtons = 2;

    private readonly object _sync = new();
    private readonly IControllerHotkeyService? _controllerService;
    private readonly Action<string, string>? _onBindingCommitted;
    private readonly Func<string, string, string?>? _validateDuplicate;
    private readonly IClock _clock;
    private readonly double _inactivityTimeoutSeconds;
    private readonly IUiDispatcher _dispatcher;
    private readonly List<ControllerBindFieldViewModel> _fields = [];
    private readonly ReadOnlyCollection<ControllerBindFieldViewModel> _readOnlyFields;

    private string _glyphStyle = "auto";
    private string _detectedFamily = string.Empty;
    private string _activationMode = "chord";
    private string _voiceTriggerMode = "tap";
    private string _deviceMode = "auto";
    private int _deviceSlot;

    private ControllerBindFieldViewModel? _active;
    private string? _captureDeviceId;
    private ControllerButtons _heldButtons;
    private ControllerButtons _peakChord;
    private double? _firstDownMono;
    private bool _suppressedDispatch;
    private bool _subscribedRawInput;
    private bool _hasConnectedPad;
    private bool _disposed;
    private long _captureGeneration;
    private Timer? _inactivityTimer;

    public ControllerRecorderViewModel(
        IControllerHotkeyService? controllerService = null,
        Action<string, string>? onBindingCommitted = null,
        Func<string, string, string?>? validateDuplicate = null,
        IClock? clock = null,
        double inactivityTimeoutSeconds = 10.0,
        IUiDispatcher? dispatcher = null)
    {
        if (double.IsNaN(inactivityTimeoutSeconds) || double.IsInfinity(inactivityTimeoutSeconds) || inactivityTimeoutSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(inactivityTimeoutSeconds),
                inactivityTimeoutSeconds,
                "Inactivity timeout must be a positive finite number.");
        }

        _controllerService = controllerService;
        _onBindingCommitted = onBindingCommitted;
        _validateDuplicate = validateDuplicate;
        _clock = clock ?? new SystemClock();
        _inactivityTimeoutSeconds = inactivityTimeoutSeconds;
        _dispatcher = dispatcher ?? new ImmediateUiDispatcher();
        _readOnlyFields = _fields.AsReadOnly();

        if (_controllerService is not null)
        {
            ControllerStatusSnapshot status = _controllerService.CurrentStatus;
            _hasConnectedPad = status.HasConnectedController;
            if (!string.IsNullOrWhiteSpace(status.ActiveFamily))
            {
                _detectedFamily = status.ActiveFamily.Trim().ToLowerInvariant();
            }

            _controllerService.StatusChanged += OnStatusChanged;
        }
    }

    public IReadOnlyList<ControllerBindFieldViewModel> Fields => _readOnlyFields;

    public string GlyphStyle
    {
        get => _glyphStyle;
        set
        {
            string next = NormalizeGlyphStyle(value);
            if (SetProperty(ref _glyphStyle, next))
            {
                RefreshDisplayAndWarnings();
                UpdateActiveRecordingPill();
            }
        }
    }

    public string DetectedFamily
    {
        get => _detectedFamily;
        set
        {
            string next = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (SetProperty(ref _detectedFamily, next))
            {
                RefreshDisplayAndWarnings();
                UpdateActiveRecordingPill();
            }
        }
    }

    public string ActivationMode
    {
        get => _activationMode;
        set
        {
            string next = NormalizeActivationMode(value);
            if (SetProperty(ref _activationMode, next))
            {
                RefreshDisplayAndWarnings();
            }
        }
    }

    public string VoiceTriggerMode
    {
        get => _voiceTriggerMode;
        set
        {
            string next = NormalizeVoiceTriggerMode(value);
            if (SetProperty(ref _voiceTriggerMode, next))
            {
                RefreshDisplayAndWarnings();
            }
        }
    }

    public string DeviceMode
    {
        get => _deviceMode;
        set
        {
            string next = string.Equals((value ?? string.Empty).Trim(), "slot", StringComparison.OrdinalIgnoreCase)
                ? "slot"
                : "auto";
            SetProperty(ref _deviceMode, next);
        }
    }

    public int DeviceSlot
    {
        get => _deviceSlot;
        set => SetProperty(ref _deviceSlot, Math.Clamp(value, 0, 3));
    }

    public bool IsRecording
    {
        get
        {
            lock (_sync)
            {
                return _active is not null;
            }
        }
    }

    public string? RecordingActionKey
    {
        get
        {
            lock (_sync)
            {
                return _active?.ActionKey;
            }
        }
    }

    public ControllerBindFieldViewModel? ActiveField
    {
        get
        {
            lock (_sync)
            {
                return _active;
            }
        }
    }

    public void RegisterField(ControllerBindFieldViewModel field)
    {
        ArgumentNullException.ThrowIfNull(field);
        lock (_sync)
        {
            if (!_fields.Contains(field))
            {
                _fields.Add(field);
            }
        }

        ApplyPresentation(field);
    }

    public void RegisterFields(IEnumerable<ControllerBindFieldViewModel> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        foreach (ControllerBindFieldViewModel field in fields)
        {
            RegisterField(field);
        }
    }

    public ControllerBindFieldViewModel CreateField(
        string actionKey,
        string title,
        string description,
        bool isVoiceAction = false,
        string canonicalBinding = "")
    {
        var field = new ControllerBindFieldViewModel(
            actionKey,
            title,
            description,
            isVoiceAction,
            canonicalBinding,
            onRecord: BeginRecording,
            onClear: ClearBinding);
        RegisterField(field);
        return field;
    }

    public void BeginRecording(ControllerBindFieldViewModel field)
    {
        ArgumentNullException.ThrowIfNull(field);

        ControllerBindFieldViewModel? previous = null;
        bool wasRecording = false;
        long generation;
        string initialPrompt;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            if (!_fields.Contains(field))
            {
                _fields.Add(field);
            }

            if (_active is not null)
            {
                previous = _active;
                wasRecording = true;
            }

            _active = field;
            _captureDeviceId = null;
            _heldButtons = ControllerButtons.None;
            _peakChord = ControllerButtons.None;
            _firstDownMono = null;
            _captureGeneration++;
            generation = _captureGeneration;

            if (_controllerService is not null)
            {
                _hasConnectedPad = _controllerService.CurrentStatus.HasConnectedController;
                if (!_suppressedDispatch)
                {
                    _controllerService.SuppressDispatch = true;
                    _suppressedDispatch = true;
                }

                if (!_subscribedRawInput)
                {
                    _controllerService.RawInputSampled += OnRawInputSampled;
                    _subscribedRawInput = true;
                }
            }

            initialPrompt = BuildIdleCapturePrompt();
            ResetInactivityTimerLocked(generation);
        }

        if (previous is not null && !ReferenceEquals(previous, field))
        {
            previous.HintText = string.Empty;
            previous.IsRecording = false;
        }

        field.ErrorText = string.Empty;
        field.HintText = string.Empty;
        field.IsRecording = true;
        field.PillText = initialPrompt;

        if (!wasRecording || !ReferenceEquals(previous, field))
        {
            RaiseRecordingChanged();
        }
    }

    /// <summary>
    /// Processes a single raw gamepad snapshot during an active recording session.
    /// Exposed publicly for deterministic unit testing with a synthetic clock.
    /// </summary>
    public void ProcessSample(GamepadSlotSnapshot snapshot, double monotonicSeconds)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        ControllerBindFieldViewModel? active;
        string? livePill = null;
        string? hintToSet = null;
        bool updateHint = false;
        bool finishCommit = false;
        string? committedCanonical = null;
        string? duplicateError = null;
        bool shouldRestoreSuppress = false;
        bool shouldUnsubscribe = false;

        lock (_sync)
        {
            active = _active;
            if (active is null || _disposed)
            {
                return;
            }

            if (string.Equals(_deviceMode, "slot", StringComparison.OrdinalIgnoreCase)
                && snapshot.SlotIndex != _deviceSlot)
            {
                return;
            }

            if (!snapshot.Connected)
            {
                if (_captureDeviceId is not null
                    && string.Equals(_captureDeviceId, snapshot.DeviceId, StringComparison.Ordinal))
                {
                    _captureDeviceId = null;
                    _heldButtons = ControllerButtons.None;
                    _peakChord = ControllerButtons.None;
                    _firstDownMono = null;
                    _hasConnectedPad = false;
                    hintToSet = string.Empty;
                    updateHint = true;
                    livePill = BuildIdleCapturePrompt();
                }

                return;
            }

            _hasConnectedPad = true;

            if (_captureDeviceId is null)
            {
                if (snapshot.Buttons == ControllerButtons.None)
                {
                    livePill = BuildIdleCapturePrompt();
                }
                else
                {
                    _captureDeviceId = snapshot.DeviceId;
                }
            }
            else if (!string.Equals(_captureDeviceId, snapshot.DeviceId, StringComparison.Ordinal))
            {
                return;
            }

            if (_captureDeviceId is not null)
            {
                ControllerButtons buttons = snapshot.Buttons;
                bool buttonsChanged = buttons != _heldButtons;

                if (buttons == ControllerButtons.None)
                {
                    if (_peakChord != ControllerButtons.None)
                    {
                        double elapsed = _firstDownMono.HasValue
                            ? monotonicSeconds - _firstDownMono.Value
                            : 0.0;
                        if (elapsed >= MinHoldSeconds)
                        {
                            committedCanonical = ControllerChordParser.FormatCanonical(_peakChord);
                            duplicateError = _validateDuplicate?.Invoke(active.ActionKey, committedCanonical);
                            finishCommit = true;
                            (shouldRestoreSuppress, shouldUnsubscribe) = EndCaptureLocked();
                        }
                        else
                        {
                            // Ignore sub-frame bounce and continue recording cleanly.
                            _captureDeviceId = null;
                            _heldButtons = ControllerButtons.None;
                            _peakChord = ControllerButtons.None;
                            _firstDownMono = null;
                            hintToSet = string.Empty;
                            updateHint = true;
                            livePill = BuildIdleCapturePrompt();
                        }
                    }
                    else
                    {
                        _heldButtons = ControllerButtons.None;
                        livePill = BuildIdleCapturePrompt();
                    }
                }
                else
                {
                    if (!_firstDownMono.HasValue)
                    {
                        _firstDownMono = monotonicSeconds;
                    }

                    bool addedHint = AccumulatePeakChordLocked(buttons);
                    _heldButtons = buttons;
                    if (addedHint)
                    {
                        hintToSet = MaxButtonsHintText;
                        updateHint = true;
                    }

                    if (buttonsChanged)
                    {
                        ResetInactivityTimerLocked(_captureGeneration);
                    }

                    livePill = BuildHeldPillText(_peakChord);
                }
            }
        }

        if (shouldUnsubscribe || shouldRestoreSuppress)
        {
            DetachServiceHooks(shouldUnsubscribe, shouldRestoreSuppress);
        }

        if (finishCommit && active is not null && committedCanonical is not null)
        {
            active.HintText = string.Empty;
            if (!string.IsNullOrWhiteSpace(duplicateError))
            {
                active.ErrorText = duplicateError;
                active.IsRecording = false;
                RaiseRecordingChanged();
                return;
            }

            active.ErrorText = string.Empty;
            active.CanonicalBinding = committedCanonical;
            active.IsRecording = false;
            ApplyPresentation(active);
            RaiseRecordingChanged();
            _onBindingCommitted?.Invoke(active.ActionKey, committedCanonical);
            return;
        }

        if (active is not null)
        {
            if (updateHint && hintToSet is not null)
            {
                active.HintText = hintToSet;
            }

            if (livePill is not null)
            {
                active.PillText = livePill;
            }
        }
    }

    public bool HandleEscape()
    {
        if (!IsRecording)
        {
            return false;
        }

        CancelRecording();
        return true;
    }

    public void CancelRecording()
    {
        ControllerBindFieldViewModel? active;
        bool shouldRestoreSuppress;
        bool shouldUnsubscribe;

        lock (_sync)
        {
            active = _active;
            if (active is null)
            {
                return;
            }

            (shouldRestoreSuppress, shouldUnsubscribe) = EndCaptureLocked();
        }

        DetachServiceHooks(shouldUnsubscribe, shouldRestoreSuppress);

        active.HintText = string.Empty;
        active.IsRecording = false;
        RaiseRecordingChanged();
    }

    public void ClearBinding(ControllerBindFieldViewModel field)
    {
        ArgumentNullException.ThrowIfNull(field);

        bool wasActive = false;
        bool shouldRestoreSuppress = false;
        bool shouldUnsubscribe = false;

        lock (_sync)
        {
            if (!_fields.Contains(field))
            {
                _fields.Add(field);
            }

            if (ReferenceEquals(_active, field))
            {
                wasActive = true;
                (shouldRestoreSuppress, shouldUnsubscribe) = EndCaptureLocked();
            }
        }

        if (shouldUnsubscribe || shouldRestoreSuppress)
        {
            DetachServiceHooks(shouldUnsubscribe, shouldRestoreSuppress);
        }

        field.HintText = string.Empty;
        field.ErrorText = string.Empty;
        field.WarningText = string.Empty;
        field.CanonicalBinding = string.Empty;
        if (wasActive)
        {
            field.IsRecording = false;
        }

        ApplyPresentation(field);

        if (wasActive)
        {
            RaiseRecordingChanged();
        }

        _onBindingCommitted?.Invoke(field.ActionKey, string.Empty);
    }

    public void RefreshDisplayAndWarnings()
    {
        List<ControllerBindFieldViewModel> snapshot;
        lock (_sync)
        {
            snapshot = [.. _fields];
        }

        foreach (ControllerBindFieldViewModel field in snapshot)
        {
            ApplyPresentation(field);
        }
    }

    public void Dispose()
    {
        ControllerBindFieldViewModel? active;
        bool shouldRestoreSuppress;
        bool shouldUnsubscribe;
        bool unsubscribeStatus = false;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            active = _active;
            (shouldRestoreSuppress, shouldUnsubscribe) = EndCaptureLocked();
            if (_controllerService is not null)
            {
                unsubscribeStatus = true;
            }
        }

        if (unsubscribeStatus && _controllerService is not null)
        {
            _controllerService.StatusChanged -= OnStatusChanged;
        }

        DetachServiceHooks(shouldUnsubscribe, shouldRestoreSuppress);

        if (active is not null)
        {
            active.HintText = string.Empty;
            active.IsRecording = false;
            RaiseRecordingChanged();
        }
    }

    private void ApplyPresentation(ControllerBindFieldViewModel field)
    {
        string glyphStyle;
        string detectedFamily;
        string activationMode;
        string voiceTriggerMode;
        lock (_sync)
        {
            glyphStyle = _glyphStyle;
            detectedFamily = _detectedFamily;
            activationMode = _activationMode;
            voiceTriggerMode = _voiceTriggerMode;
        }

        string? warning = ControllerHotkeyValidation.GetBindingWarning(
            field.CanonicalBinding,
            activationMode,
            voiceTriggerMode,
            field.IsVoiceAction,
            glyphStyle,
            string.IsNullOrWhiteSpace(detectedFamily) ? null : detectedFamily);

        field.ApplyPresentation(glyphStyle, detectedFamily, warning);
    }

    private bool AccumulatePeakChordLocked(ControllerButtons pressed)
    {
        bool exceededMax = false;
        uint remaining = (uint)(pressed & ~_peakChord);
        while (remaining != 0)
        {
            uint lowestBit = remaining & (uint)-(int)remaining;
            remaining &= remaining - 1;
            if (ControllerChordParser.CountButtons(_peakChord) < MaxChordButtons)
            {
                _peakChord |= (ControllerButtons)lowestBit;
            }
            else
            {
                exceededMax = true;
            }
        }

        return exceededMax;
    }

    private string BuildIdleCapturePrompt()
    {
        if (_controllerService is not null && !_hasConnectedPad)
        {
            return NoControllerPromptText;
        }

        return RecordingPromptText;
    }

    private string BuildHeldPillText(ControllerButtons peakChord)
    {
        if (peakChord == ControllerButtons.None)
        {
            return BuildIdleCapturePrompt();
        }

        string? family = string.IsNullOrWhiteSpace(_detectedFamily) ? null : _detectedFamily;
        string formatted = ControllerChordParser.FormatDisplay(peakChord, _glyphStyle, family);
        return ControllerChordParser.CountButtons(peakChord) == 1
            ? $"{formatted} + ..."
            : formatted;
    }

    private void UpdateActiveRecordingPill()
    {
        ControllerBindFieldViewModel? active;
        string? pill;
        lock (_sync)
        {
            active = _active;
            if (active is null)
            {
                return;
            }

            pill = _peakChord == ControllerButtons.None
                ? BuildIdleCapturePrompt()
                : BuildHeldPillText(_peakChord);
        }

        active.PillText = pill;
    }

    private (bool RestoreSuppress, bool UnsubscribeRawInput) EndCaptureLocked()
    {
        _active = null;
        _captureDeviceId = null;
        _heldButtons = ControllerButtons.None;
        _peakChord = ControllerButtons.None;
        _firstDownMono = null;
        _captureGeneration++;

        Timer? timer = _inactivityTimer;
        _inactivityTimer = null;
        timer?.Dispose();

        bool restoreSuppress = _suppressedDispatch;
        _suppressedDispatch = false;

        bool unsubscribe = _subscribedRawInput;
        _subscribedRawInput = false;

        return (restoreSuppress, unsubscribe);
    }

    private void ResetInactivityTimerLocked(long generation)
    {
        _inactivityTimer?.Dispose();
        TimeSpan due = TimeSpan.FromSeconds(_inactivityTimeoutSeconds);
        _inactivityTimer = new Timer(OnInactivityTimeout, generation, due, Timeout.InfiniteTimeSpan);
    }

    private void OnInactivityTimeout(object? state)
    {
        if (state is not long expectedGeneration)
        {
            return;
        }

        bool shouldCancel;
        lock (_sync)
        {
            shouldCancel = !_disposed && _active is not null && _captureGeneration == expectedGeneration;
        }

        if (!shouldCancel)
        {
            return;
        }

        _dispatcher.BeginInvoke(() =>
        {
            bool stillMatches;
            lock (_sync)
            {
                stillMatches = !_disposed && _active is not null && _captureGeneration == expectedGeneration;
            }

            if (stillMatches)
            {
                CancelRecording();
            }
        });
    }

    private void OnRawInputSampled(GamepadSlotSnapshot snapshot)
    {
        double now = _clock.MonotonicSeconds;
        _dispatcher.BeginInvoke(() => ProcessSample(snapshot, now));
    }

    private void OnStatusChanged(ControllerStatusSnapshot status)
    {
        _dispatcher.BeginInvoke(() =>
        {
            bool familyChanged = false;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _hasConnectedPad = status.HasConnectedController;
                string nextFamily = (status.ActiveFamily ?? string.Empty).Trim().ToLowerInvariant();
                if (nextFamily.Length > 0 && !string.Equals(_detectedFamily, nextFamily, StringComparison.Ordinal))
                {
                    _detectedFamily = nextFamily;
                    familyChanged = true;
                }
            }

            if (familyChanged)
            {
                OnPropertyChanged(nameof(DetectedFamily));
                RefreshDisplayAndWarnings();
            }

            UpdateActiveRecordingPill();
        });
    }

    private void DetachServiceHooks(bool unsubscribeRawInput, bool restoreSuppress)
    {
        if (_controllerService is null)
        {
            return;
        }

        if (unsubscribeRawInput)
        {
            _controllerService.RawInputSampled -= OnRawInputSampled;
        }

        if (restoreSuppress)
        {
            _controllerService.SuppressDispatch = false;
        }
    }

    private void RaiseRecordingChanged()
    {
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(RecordingActionKey));
        OnPropertyChanged(nameof(ActiveField));
    }

    private static string NormalizeGlyphStyle(string? value)
    {
        string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return normalized is "xbox" or "playstation" or "nintendo" ? normalized : "auto";
    }

    private static string NormalizeActivationMode(string? value)
    {
        string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return normalized == "long_press" ? "long_press" : "chord";
    }

    private static string NormalizeVoiceTriggerMode(string? value)
    {
        string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return normalized == "hold" ? "hold" : "tap";
    }
}
