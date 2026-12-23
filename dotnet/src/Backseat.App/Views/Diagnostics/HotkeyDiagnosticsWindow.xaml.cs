using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Backseat.Core.Contracts;
using Backseat.Windows.Input;
using Backseat.Windows.Interop;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.App.Views.Diagnostics;

public partial class HotkeyDiagnosticsWindow : Window, INotifyPropertyChanged
{
    private readonly HotkeyDiagnostics _diagnostics;
    private readonly TimeSpan _duration;
    private readonly ILogger _logger;
    private readonly IControllerHotkeyService? _controllerHotkeys;
    private readonly HashSet<int> _hits = [];
    private readonly Dictionary<string, ControllerButtons> _lastControllerButtons = new(StringComparer.Ordinal);
    private DispatcherTimer? _timer;
    private Stopwatch? _stopwatch;
    private bool _subscribedController;
    private bool _closed;
    private UiState _controllerDotState = UiState.Starting;
    private string _controllerStatusLine = string.Empty;
    private string _controllerButtonsLine = "Buttons: none";

    public HotkeyDiagnosticsWindow()
        : this(new HotkeyDiagnostics(), TimeSpan.FromSeconds(10), null, null)
    {
    }

    public HotkeyDiagnosticsWindow(
        HotkeyDiagnostics diagnostics,
        TimeSpan duration,
        ILogger? logger = null)
        : this(diagnostics, duration, logger, null)
    {
    }

    public HotkeyDiagnosticsWindow(
        HotkeyDiagnostics diagnostics,
        TimeSpan duration,
        ILogger? logger,
        IControllerHotkeyService? controllerHotkeys)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        _diagnostics = diagnostics;
        _duration = duration <= TimeSpan.Zero ? TimeSpan.FromSeconds(10) : duration;
        _logger = logger ?? NullLogger.Instance;
        _controllerHotkeys = controllerHotkeys;
        HeaderText = HotkeyDiagnostics.FormatHeader(_duration);
        SummaryText = string.Empty;
        Lines = [];
        if (_controllerHotkeys is not null)
        {
            ApplyControllerStatus(_controllerHotkeys.CurrentStatus);
        }

        DataContext = this;
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            _ = DarkTitleBar.Apply(hwnd);
        }
    }

    public ObservableCollection<string> Lines { get; }

    public string HeaderText { get; }

    public string SummaryText { get; private set; }

    public bool HasControllerDiagnostics => _controllerHotkeys is not null;

    public UiState ControllerDotState
    {
        get => _controllerDotState;
        private set
        {
            if (_controllerDotState == value)
            {
                return;
            }

            _controllerDotState = value;
            OnPropertyChanged(nameof(ControllerDotState));
        }
    }

    public string ControllerStatusLine
    {
        get => _controllerStatusLine;
        private set
        {
            if (string.Equals(_controllerStatusLine, value, StringComparison.Ordinal))
            {
                return;
            }

            _controllerStatusLine = value;
            OnPropertyChanged(nameof(ControllerStatusLine));
        }
    }

    public string ControllerButtonsLine
    {
        get => _controllerButtonsLine;
        private set
        {
            if (string.Equals(_controllerButtonsLine, value, StringComparison.Ordinal))
            {
                return;
            }

            _controllerButtonsLine = value;
            OnPropertyChanged(nameof(ControllerButtonsLine));
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _diagnostics.Reset();
        _stopwatch = Stopwatch.StartNew();
        string header = HotkeyDiagnostics.FormatHeader(_duration);
        _logger.LogInformation("{Line}", header);
        Lines.Add(header);
        _diagnostics.Poll();

        if (_controllerHotkeys is not null)
        {
            ControllerStatusSnapshot status = _controllerHotkeys.CurrentStatus;
            ApplyControllerStatus(status);
            foreach (string summaryLine in ControllerDiagnostics.FormatSummary(status)
                         .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
            {
                _logger.LogInformation("{Line}", summaryLine);
                Lines.Add(summaryLine);
            }

            if (!_subscribedController)
            {
                _controllerHotkeys.StatusChanged += OnControllerStatusChanged;
                _controllerHotkeys.RawInputSampled += OnControllerRawInputSampled;
                _subscribedController = true;
            }
        }

        _timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(50),
        };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        UnsubscribeController();
        StopTimer();
    }

    private void UnsubscribeController()
    {
        if (!_subscribedController || _controllerHotkeys is null)
        {
            return;
        }

        _subscribedController = false;
        _controllerHotkeys.StatusChanged -= OnControllerStatusChanged;
        _controllerHotkeys.RawInputSampled -= OnControllerRawInputSampled;
    }

    private void OnControllerStatusChanged(ControllerStatusSnapshot status)
    {
        if (_closed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_closed)
            {
                return;
            }

            ApplyControllerStatus(status);
        });
    }

    private void OnControllerRawInputSampled(GamepadSlotSnapshot snapshot)
    {
        if (_closed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_closed)
            {
                return;
            }

            ApplyControllerSample(snapshot);
        });
    }

    private void ApplyControllerStatus(ControllerStatusSnapshot status)
    {
        ControllerDotState = status.HasConnectedController ? UiState.Ready : UiState.Starting;
        ControllerStatusLine = status.HasConnectedController
            ? (string.IsNullOrWhiteSpace(status.ActiveDeviceLabel)
                ? "Controller connected"
                : status.ActiveDeviceLabel)
            : "No controller detected";

        string activePressed = "none";
        if (status.HasConnectedController && !string.IsNullOrWhiteSpace(status.ActiveDeviceId))
        {
            foreach (GamepadSlotSnapshot slot in status.Devices)
            {
                if (slot is not null
                    && slot.Connected
                    && string.Equals(slot.DeviceId, status.ActiveDeviceId, StringComparison.Ordinal))
                {
                    activePressed = ControllerDiagnostics.FormatButtons(slot.Buttons, "auto", slot.DetectedFamily);
                    break;
                }
            }
        }

        ControllerButtonsLine = $"Buttons: {activePressed}";
    }

    private void ApplyControllerSample(GamepadSlotSnapshot snapshot)
    {
        string formatted = ControllerDiagnostics.FormatButtons(snapshot.Buttons, "auto", snapshot.DetectedFamily);
        if (snapshot.Connected)
        {
            ControllerDotState = UiState.Ready;
            ControllerStatusLine = string.IsNullOrWhiteSpace(snapshot.DisplayName)
                ? "Controller connected"
                : snapshot.DisplayName;
            ControllerButtonsLine = $"Buttons: {formatted}";
        }
        else
        {
            ControllerButtonsLine = "Buttons: none";
        }

        bool hadPrevious = _lastControllerButtons.TryGetValue(snapshot.DeviceId, out ControllerButtons previous);
        if (hadPrevious && previous == snapshot.Buttons)
        {
            return;
        }

        _lastControllerButtons[snapshot.DeviceId] = snapshot.Buttons;
        if (snapshot.Connected && snapshot.Buttons != ControllerButtons.None)
        {
            string line = ControllerDiagnostics.FormatSlot(snapshot);
            _logger.LogInformation("{Line}", line);
            Lines.Add(line);
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        foreach (HotkeyDiagnosticEvent evt in _diagnostics.Poll())
        {
            _logger.LogInformation("{Line}", evt.Line);
            Lines.Add(evt.Line);
            if (evt.RawValue != 0)
            {
                _hits.Add(evt.Key.VirtualKey);
            }
        }

        if (_stopwatch is not null && _stopwatch.Elapsed >= _duration)
        {
            SummaryText = HotkeyDiagnostics.FormatSummary(_hits.Count);
            OnPropertyChanged(nameof(SummaryText));
            _logger.LogInformation("{Line}", SummaryText);
            Lines.Add(SummaryText);
            StopTimer();
            Close();
        }
    }

    private void StopTimer()
    {
        if (_timer is null)
        {
            return;
        }

        _timer.Stop();
        _timer.Tick -= OnTick;
        _timer = null;
        _stopwatch?.Stop();
    }

    private void OnPropertyChanged(string propertyName)
    {
        var handler = PropertyChanged;
        handler?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
