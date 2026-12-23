using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Windows.Input;

namespace Backseat.App.ViewModels;

/// <summary>
/// Per-row hotkey binding state rendered by KeybindRowControl.
/// </summary>
public sealed class KeybindFieldViewModel : ObservableObject
{
    private readonly RelayCommand _clearCommand;
    private string _binding = string.Empty;
    private bool _isRecording;
    private string? _error;
    private bool _isServerError;

    public KeybindFieldViewModel(
        string field,
        string label,
        string description,
        Action<KeybindFieldViewModel>? onStart = null,
        Action<KeybindFieldViewModel>? onClear = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(description);

        Field = field;
        Label = label;
        Description = description;
        StartCommand = new RelayCommand(() => onStart?.Invoke(this));
        _clearCommand = new RelayCommand(() => onClear?.Invoke(this), () => CanClear);
        ClearCommand = _clearCommand;
    }

    public string Field { get; }

    public string Label { get; }

    public string Description { get; }

    public string Binding
    {
        get => _binding;
        set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _binding, next))
            {
                RaiseDisplayChanged();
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
                RaiseDisplayChanged();
            }
        }
    }

    public string? Error
    {
        get => _error;
        internal set
        {
            string? next = string.IsNullOrWhiteSpace(value) ? null : value;
            if (SetProperty(ref _error, next))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(_error);

    public bool IsServerError
    {
        get => _isServerError;
        private set => SetProperty(ref _isServerError, value);
    }

    public bool HasBinding => _binding.Length > 0;

    public bool CanClear => HasBinding && !IsRecording;

    public string DisplayText => IsRecording
        ? "Press key or mouse button..."
        : HasBinding ? _binding : "Not set";

    public string AutomationName => $"{Label} hotkey: {(IsRecording ? "Press key or mouse button..." : HasBinding ? _binding : "Not set")}";

    public string ClearAutomationName => $"Clear {Label} hotkey";

    public ICommand StartCommand { get; }

    public ICommand ClearCommand { get; }

    internal void SetError(string? error)
    {
        IsServerError = false;
        Error = error;
    }

    internal void SetServerError(string? error)
    {
        IsServerError = !string.IsNullOrWhiteSpace(error);
        Error = error;
    }

    private void RaiseDisplayChanged()
    {
        OnPropertyChanged(nameof(DisplayText));
        OnPropertyChanged(nameof(HasBinding));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(AutomationName));
        _clearCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>
/// Coordinates interactive key and mouse capture across the ten hotkey rows.
/// Validation and draft mutation are delegated to the owning SettingsViewModel.
/// </summary>
public sealed class KeybindRecorderViewModel : ObservableObject
{
    private readonly IReadOnlyList<KeybindFieldViewModel> _fields;
    private readonly Func<string, string, string?> _tryCommit;
    private readonly Action? _stateChanged;
    private KeybindFieldViewModel? _active;

    public KeybindRecorderViewModel(
        IReadOnlyList<KeybindFieldViewModel> fields,
        Func<string, string, string?> tryCommit,
        Action? stateChanged = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(tryCommit);

        _fields = fields;
        _tryCommit = tryCommit;
        _stateChanged = stateChanged;
    }

    public bool IsRecording => _active is not null;

    public string? RecordingField => _active?.Field;

    public bool BeginCapture(string field)
    {
        KeybindFieldViewModel? row = FindField(field);
        if (row is null)
        {
            return false;
        }

        return BeginCapture(row);
    }

    public bool BeginCapture(KeybindFieldViewModel field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (!ReferenceEquals(_active, field))
        {
            if (_active is not null)
            {
                StopActive();
            }

            _active = field;
            field.SetError(null);
            field.IsRecording = true;
            RaiseRecordingChanged();
            _stateChanged?.Invoke();
        }

        return true;
    }

    /// <summary>
    /// Handles a key press while capturing. Escape cancels, auto-repeat and
    /// modifier-only keys are ignored, and unknown keys keep capturing.
    /// </summary>
    public bool HandleKeyDown(string? keyName, bool ctrl, bool shift, bool alt, bool isRepeat = false)
    {
        if (_active is null)
        {
            return false;
        }

        if (isRepeat)
        {
            return true;
        }

        string name = (keyName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return true;
        }

        if (IsEscape(name))
        {
            Cancel();
            return true;
        }

        if (KeyTokenMapper.IsModifierKey(name))
        {
            return true;
        }

        string? token = KeyTokenMapper.MapKey(name);
        if (token is null)
        {
            return true;
        }

        string candidate = KeyTokenMapper.FormatBinding(token, ctrl, shift, alt)!;
        Commit(candidate);
        return true;
    }

    /// <summary>
    /// Handles a mouse button press while capturing. Left clicks on the keybind
    /// control are ignored, left clicks elsewhere cancel, and middle or side
    /// buttons map to MBUTTON, MOUSE4, and MOUSE5.
    /// </summary>
    public bool HandleMouseDown(int button, bool ctrl, bool shift, bool alt, bool onKeybindControl = false)
    {
        if (_active is null)
        {
            return false;
        }

        if (button == 0)
        {
            if (!onKeybindControl)
            {
                Cancel();
            }

            return true;
        }

        string? token = KeyTokenMapper.MapMouseButton(button);
        if (token is null)
        {
            return true;
        }

        string candidate = KeyTokenMapper.FormatBinding(token, ctrl, shift, alt)!;
        Commit(candidate);
        return true;
    }

    /// <summary>
    /// Cancels an active capture without changing the binding. Returns true when
    /// a capture was active so Escape consumers know not to close overlays.
    /// </summary>
    public bool HandleEscape()
    {
        if (_active is null)
        {
            return false;
        }

        Cancel();
        return true;
    }

    public void Cancel()
    {
        if (_active is null)
        {
            return;
        }

        StopActive();
        RaiseRecordingChanged();
        _stateChanged?.Invoke();
    }

    public KeybindFieldViewModel? FindField(string field)
    {
        foreach (KeybindFieldViewModel candidate in _fields)
        {
            if (string.Equals(candidate.Field, field, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return null;
    }

    private void Commit(string candidate)
    {
        KeybindFieldViewModel active = _active!;
        string? error = _tryCommit(active.Field, candidate);

        active.IsRecording = false;
        _active = null;
        if (error is null)
        {
            active.SetError(null);
            active.Binding = candidate;
        }
        else
        {
            active.SetError(error);
        }

        RaiseRecordingChanged();
        _stateChanged?.Invoke();
    }

    private void StopActive()
    {
        if (_active is not null)
        {
            _active.IsRecording = false;
            _active = null;
        }
    }

    private void RaiseRecordingChanged()
    {
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(RecordingField));
    }

    private static bool IsEscape(string keyName)
    {
        return string.Equals(keyName, "Escape", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyName, "Esc", StringComparison.OrdinalIgnoreCase);
    }
}
