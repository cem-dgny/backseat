using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.State;
using Backseat.Windows.Capture;
using Backseat.Windows.Interop;
using Microsoft.Win32;
using DrawingIcon = System.Drawing.Icon;

namespace Backseat.App.Views;

public partial class MainWindow : Window
{
    private ShellViewModel? _shell;
    private LiveView? _liveView;
    private CharacterView? _characterView;
    private SettingsView? _settingsView;
    private HwndSource? _hwndSource;
    private TrayIconService? _tray;
    private DrawingIcon? _trayIcon;
    private ContextMenu? _trayMenu;
    private MenuItem? _trayConversationItem;
    private MenuItem? _trayHotMicItem;
    private WindowState _lastNonMinimizedState = WindowState.Normal;
    private bool _suppressStateTracking;
    private readonly UiWindowStateStore? _windowStateStore;
    private readonly Func<IReadOnlyList<MonitorWorkArea>>? _workAreasProvider;
    private DispatcherTimer? _windowStateSaveTimer;
    private UiWindowState? _loadedWindowState;
    private WindowRect _lastNormalBounds = new(
        0,
        0,
        WindowPlacementClamper.DefaultWidth,
        WindowPlacementClamper.DefaultHeight);
    private bool _applyMaximizedOnLoad;
    private bool _suppressWindowStateSave;
    private bool _flushedWindowStateOnClose;
    private WindowRect? _pendingPhysicalBounds;
    internal const int WindowStateSaveDelayMs = 500;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int VkF10 = 0x79;
    private const uint WmNull = 0x0000;
    private const string TrayIconUri = "pack://application:,,,/Backseat.App;component/Assets/Backseat.ico";
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeWindowPlacement
    {
        public int Length;
        public int Flags;
        public int ShowCmd;
        public NativePoint MinPosition;
        public NativePoint MaxPosition;
        public NativeRect NormalPosition;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref NativeWindowPlacement lpwndpl);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
        Closing += OnWindowClosing;
        Closed += OnClosed;
        SizeChanged += OnSizeChanged;
        LocationChanged += OnLocationChanged;
        StateChanged += OnStateChanged;
        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
        DataContextChanged += OnDataContextChanged;
        ImageLightbox.CloseRequested += OnLightboxCloseRequested;
        ImageLightbox.SaveRequested += OnLightboxSaveRequested;
    }

    public MainWindow(
        ShellViewModel shell,
        UiWindowStateStore? windowStateStore = null,
        Func<IReadOnlyList<MonitorWorkArea>>? workAreasProvider = null)
        : this()
    {
        ArgumentNullException.ThrowIfNull(shell);
        _windowStateStore = windowStateStore;
        _workAreasProvider = workAreasProvider;
        if (_windowStateStore is not null)
        {
            _loadedWindowState = _windowStateStore.Load().State;
        }

        DataContext = shell;
        ApplyLoadedWindowState();
    }

    public event Action? ExitRequested;

    public ShellViewModel? Shell => DataContext as ShellViewModel;

    internal ContextMenu? CurrentTrayMenu => _trayMenu;

    public bool IsHiddenToTray => !IsVisible;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _ = DpiHelper.TryEnablePerMonitorV2();
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            _ = DarkTitleBar.Apply(hwnd);
            if (_hwndSource is null)
            {
                _hwndSource = HwndSource.FromHwnd(hwnd);
                _hwndSource?.AddHook(WndProc);
            }

            WindowRect? pendingPhysical = _pendingPhysicalBounds;
            if (pendingPhysical is not null)
            {
                _pendingPhysicalBounds = null;
                ApplyPhysicalBounds(hwnd, pendingPhysical);
            }
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (!_flushedWindowStateOnClose)
        {
            _shell?.Live.FlushCompanionWidth();
            FlushWindowState();
            _flushedWindowStateOnClose = true;
        }

        DetachShell();
        ImageLightbox.Close();
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        DisposeTray();
    }

    private void DetachShell()
    {
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellPropertyChanged;
            _shell.Live.PropertyChanged -= OnLivePropertyChanged;
            _shell.Live.OpenImageRequested -= OnLiveOpenImageRequested;
        }

        if (_windowStateSaveTimer is not null)
        {
            _windowStateSaveTimer.Stop();
            _windowStateSaveTimer.Tick -= OnWindowStateSaveTimerTick;
            _windowStateSaveTimer = null;
        }

        _shell = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_tray is not null && _tray.HandleMessage(msg, wParam, lParam))
        {
            handled = true;
            return IntPtr.Zero;
        }

        if ((msg == WmSysKeyDown || msg == WmSysKeyUp)
            && wParam.ToInt64() == VkF10
            && !IsKeybindRecording())
        {
            handled = true;
        }

        return IntPtr.Zero;
    }

    private bool IsKeybindRecording()
    {
        return DataContext is ShellViewModel shell && shell.Settings.Recorder.IsRecording;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_applyMaximizedOnLoad)
        {
            _applyMaximizedOnLoad = false;
            bool previousSuppress = _suppressWindowStateSave;
            _suppressWindowStateSave = true;
            try
            {
                WindowState = WindowState.Maximized;
                _lastNonMinimizedState = WindowState.Maximized;
            }
            finally
            {
                _suppressWindowStateSave = previousSuppress;
            }
        }

        if (DataContext is ShellViewModel shell)
        {
            shell.UpdateWidth(ActualWidth);
        }

        UpdateActiveView();
        UpdateTrayState();
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            if (!_suppressStateTracking
                && DataContext is ShellViewModel shell
                && shell.MinimizeToTray)
            {
                HideToTray();
            }

            return;
        }

        if (!_suppressStateTracking)
        {
            _lastNonMinimizedState = WindowState == WindowState.Maximized
                ? WindowState.Maximized
                : WindowState.Normal;
            if (_windowStateStore is not null)
            {
                ScheduleWindowStateSave();
            }
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is ShellViewModel shell)
        {
            shell.UpdateWidth(e.NewSize.Width);
        }

        TrackWindowBoundsChange();
    }

    private void OnLocationChanged(object? sender, EventArgs e)
    {
        TrackWindowBoundsChange();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        FlushPendingSettingsOnClose();
        _shell?.Live.FlushCompanionWidth();
        FlushWindowState();
        _flushedWindowStateOnClose = true;
    }

    internal static readonly TimeSpan SettingsFlushOnCloseTimeout = TimeSpan.FromSeconds(2);

    internal void FlushPendingSettingsOnClose()
    {
        SettingsViewModel? settings = _shell?.Settings;
        if (settings is null)
        {
            return;
        }

        try
        {
            if (settings.HasValidationErrors)
            {
                Trace.TraceWarning("Skipping Settings flush on close because the draft has validation errors.");
                return;
            }

            Task flush = settings.FlushPendingSaveAsync();
            if (flush.IsCompleted)
            {
                return;
            }

            DateTime deadline = DateTime.UtcNow + SettingsFlushOnCloseTimeout;
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Send, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(15),
            };
            timer.Tick += (_, _) =>
            {
                if (flush.IsCompleted || DateTime.UtcNow >= deadline)
                {
                    timer.Stop();
                    frame.Continue = false;
                }
            };
            timer.Start();
            try
            {
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                timer.Stop();
            }

            if (!flush.IsCompleted)
            {
                Trace.TraceWarning("Timed out flushing pending Settings changes while closing.");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Settings flush on close failed: {ex}");
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.F10 && !IsKeybindRecording())
        {
            e.Handled = true;
            return;
        }

        if (key != Key.Escape)
        {
            return;
        }

        if (ImageLightbox.IsOpen)
        {
            ImageLightbox.CloseFromKeyboard();
            e.Handled = true;
            return;
        }

        if (IsInsideOpenComboBox(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (DataContext is ShellViewModel shell && shell.HandleEscape())
        {
            e.Handled = true;
        }
    }

    private static bool IsInsideOpenComboBox(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (current is ComboBox { IsDropDownOpen: true })
            {
                return true;
            }

            if (current is Popup { IsOpen: true, PlacementTarget: DependencyObject placementTarget })
            {
                current = placementTarget;
                continue;
            }

            DependencyObject? next = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                : null;
            current = next ?? LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachShell();

        _shell = e.NewValue as ShellViewModel;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellPropertyChanged;
            _shell.Live.PropertyChanged += OnLivePropertyChanged;
            _shell.Live.OpenImageRequested += OnLiveOpenImageRequested;
            _shell.UpdateWidth(ActualWidth > 0 ? ActualWidth : Width);
        }

        WireStatusDockHotMic(_shell);
        UpdateActiveView();
        UpdateTrayState();
    }

    private void WireStatusDockHotMic(ShellViewModel? shell)
    {
        SidebarStatusDock.ToggleHotMicCommand = shell?.ToggleHotMicCommand;
        BottomStatusDock.ToggleHotMicCommand = shell?.ToggleHotMicCommand;
    }

    private void OnLivePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_windowStateStore is not null
            && (string.IsNullOrEmpty(e.PropertyName)
                || string.Equals(e.PropertyName, nameof(LiveViewModel.CompanionWidth), StringComparison.Ordinal)))
        {
            ScheduleWindowStateSave();
        }
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || string.Equals(e.PropertyName, nameof(ShellViewModel.ActiveView), StringComparison.Ordinal))
        {
            UpdateActiveView();
        }

        if (string.IsNullOrEmpty(e.PropertyName)
            || string.Equals(e.PropertyName, nameof(ShellViewModel.Snapshot), StringComparison.Ordinal)
            || string.Equals(e.PropertyName, nameof(ShellViewModel.ActiveProfileDisplayName), StringComparison.Ordinal)
            || string.Equals(e.PropertyName, nameof(ShellViewModel.TrayToolTip), StringComparison.Ordinal)
            || string.Equals(e.PropertyName, nameof(ShellViewModel.TrayEnabled), StringComparison.Ordinal))
        {
            UpdateTrayState();
            if (sender is ShellViewModel shell)
            {
                UpdateTrayConversationItem(shell);
                UpdateTrayHotMicItem(shell);
            }
        }

        if (_windowStateStore is not null
            && (string.IsNullOrEmpty(e.PropertyName)
                || string.Equals(e.PropertyName, nameof(ShellViewModel.CompanionOpen), StringComparison.Ordinal)
                || string.Equals(e.PropertyName, nameof(ShellViewModel.ActiveProfileKey), StringComparison.Ordinal)))
        {
            ScheduleWindowStateSave();
        }
    }

    public void DisposeTray()
    {
        TrayIconService? tray = _tray;
        _tray = null;
        if (tray is not null)
        {
            tray.LeftClick -= RestoreFromTray;
            tray.RightClick -= ShowTrayMenu;
            tray.Dispose();
        }

        DrawingIcon? icon = _trayIcon;
        _trayIcon = null;
        icon?.Dispose();

        DisposeTrayMenu();
    }

    private void UpdateTrayState()
    {
        if (DataContext is not ShellViewModel shell || !shell.TrayEnabled)
        {
            DisposeTray();
            return;
        }

        if (_tray is null)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            DrawingIcon? icon = LoadTrayIcon();
            if (icon is null)
            {
                return;
            }

            _trayIcon = icon;
            _tray = new TrayIconService(hwnd, icon);
            _tray.LeftClick += RestoreFromTray;
            _tray.RightClick += ShowTrayMenu;
            _tray.Show();
        }

        _tray.UpdateTooltip(shell.TrayToolTip);
    }

    private static DrawingIcon? LoadTrayIcon()
    {
        try
        {
            var resource = Application.GetResourceStream(new Uri(TrayIconUri, UriKind.Absolute));
            if (resource?.Stream is null)
            {
                return null;
            }

            using var stream = resource.Stream;
            return TrayIconService.LoadIcon(stream);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void HideToTray()
    {
        if (WindowState == WindowState.Minimized)
        {
            bool previousSuppress = _suppressStateTracking;
            _suppressStateTracking = true;
            try
            {
                WindowState = WindowState.Normal;
            }
            finally
            {
                _suppressStateTracking = previousSuppress;
            }
        }

        Hide();
    }

    internal void RestoreFromTray()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RestoreFromTray);
            return;
        }

        if (!IsVisible)
        {
            Show();
        }

        WindowState target = _lastNonMinimizedState == WindowState.Maximized
            ? WindowState.Maximized
            : WindowState.Normal;
        if (WindowState != target)
        {
            WindowState = target;
        }

        Activate();
        Focus();
        Topmost = true;
        Topmost = false;
    }

    internal void ShowTrayMenu()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(ShowTrayMenu);
            return;
        }

        if (DataContext is not ShellViewModel shell)
        {
            return;
        }

        DisposeTrayMenu();
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        var menu = new ContextMenu
        {
            Style = (Style)FindResource("DarkContextMenuStyle"),
            Placement = PlacementMode.MousePoint,
        };
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_trayMenu, menu))
            {
                _trayMenu = null;
                _trayConversationItem = null;
                _trayHotMicItem = null;
            }

            if (hwnd != IntPtr.Zero)
            {
                PostMessageW(hwnd, WmNull, IntPtr.Zero, IntPtr.Zero);
            }
        };
        PopulateTrayMenu(menu, shell);
        _trayMenu = menu;
        if (hwnd != IntPtr.Zero)
        {
            SetForegroundWindow(hwnd);
        }

        menu.IsOpen = true;
    }

    internal void DisposeTrayMenu()
    {
        ContextMenu? menu = _trayMenu;
        _trayMenu = null;
        _trayConversationItem = null;
        _trayHotMicItem = null;
        if (menu is not null)
        {
            menu.IsOpen = false;
            menu.Items.Clear();
        }
    }

    internal void PopulateTrayMenu(ContextMenu menu, ShellViewModel shell)
    {
        menu.Items.Clear();
        _trayConversationItem = null;
        _trayHotMicItem = null;

        var visibilityItem = new MenuItem
        {
            Header = IsVisible ? "Hide to Tray" : "Show Backseat",
        };
        visibilityItem.Click += (_, _) =>
        {
            if (IsVisible)
            {
                HideToTray();
            }
            else
            {
                RestoreFromTray();
            }
        };
        menu.Items.Add(visibilityItem);

        var profileItem = new MenuItem { Header = "Profile" };
        foreach (ProfileMenuItemViewModel profile in shell.ProfileMenuItems)
        {
            profileItem.Items.Add(new MenuItem
            {
                Header = profile.DisplayName,
                IsCheckable = true,
                IsChecked = profile.IsActive,
                Command = profile.SelectCommand,
            });
        }

        menu.Items.Add(profileItem);

        var conversationItem = new MenuItem
        {
            Command = shell.Live.ToggleConversationCommand,
        };
        _trayConversationItem = conversationItem;
        UpdateTrayConversationItem(shell);
        menu.Items.Add(conversationItem);

        var hotMicItem = new MenuItem
        {
            Command = shell.ToggleHotMicCommand,
        };
        _trayHotMicItem = hotMicItem;
        UpdateTrayHotMicItem(shell);
        menu.Items.Add(hotMicItem);

        menu.Items.Add(new MenuItem
        {
            Header = shell.Live.IsMicMuted ? "Resume Open Mic" : "Pause Open Mic",
            Command = shell.Live.ToggleMicMuteCommand,
            Visibility = shell.Live.IsOpenMicMode ? Visibility.Visible : Visibility.Collapsed,
            IsEnabled = shell.Live.IsOpenMicMode && shell.Snapshot.State != UiState.Starting,
        });

        menu.Items.Add(new MenuItem
        {
            Header = "Stop Speaking",
            Command = shell.Live.StopSpeakingCommand,
            IsEnabled = shell.CanStopSpeaking,
        });

        menu.Items.Add(new MenuItem
        {
            Header = shell.IsTtsMuted ? "Unmute voice" : "Mute voice",
            Command = shell.Live.ToggleMuteCommand,
        });

        menu.Items.Add(new Separator());

        var exitItem = new MenuItem { Header = "Exit" };
        exitItem.Click += (_, _) =>
        {
            Action? handler = ExitRequested;
            if (handler is not null)
            {
                handler();
            }
            else
            {
                Close();
            }
        };
        menu.Items.Add(exitItem);
    }

    private void UpdateTrayConversationItem(ShellViewModel shell)
    {
        MenuItem? item = _trayConversationItem;
        if (item is null)
        {
            return;
        }

        item.Header = shell.Snapshot.ConversationActive ? "End Conversation" : "Talk to Backseat";
        item.IsEnabled = shell.Snapshot.State != UiState.Starting;
    }

    private void UpdateTrayHotMicItem(ShellViewModel shell)
    {
        MenuItem? item = _trayHotMicItem;
        if (item is null)
        {
            return;
        }

        item.Header = shell.IsHotMicOn ? "Hot Mic: On" : "Hot Mic: Off";
        item.Command = shell.ToggleHotMicCommand;
    }

    private void UpdateActiveView()
    {
        if (ViewHost is null)
        {
            return;
        }

        if (_shell is null)
        {
            ViewHost.Content = null;
            return;
        }

        FrameworkElement view;
        switch (_shell.ActiveView)
        {
            case AppView.Character:
                _characterView ??= new CharacterView();
                _characterView.DataContext = _shell.Character;
                AutomationProperties.SetAutomationId(_characterView, "CharacterView");
                AutomationProperties.SetName(_characterView, "My Build view");
                view = _characterView;
                break;
            case AppView.Settings:
                _settingsView ??= new SettingsView();
                _settingsView.DataContext = _shell.Settings;
                AutomationProperties.SetAutomationId(_settingsView, "SettingsView");
                AutomationProperties.SetName(_settingsView, "Settings view");
                view = _settingsView;
                break;
            default:
                _liveView ??= new LiveView();
                _liveView.DataContext = _shell.Live;
                AutomationProperties.SetAutomationId(_liveView, "LiveView");
                AutomationProperties.SetName(_liveView, "Live view");
                view = _liveView;
                break;
        }

        if (!ReferenceEquals(ViewHost.Content, view))
        {
            ViewHost.Content = view;
        }
    }

    private void OnProfilePopupClosed(object? sender, EventArgs e)
    {
        if (DataContext is ShellViewModel shell && shell.IsProfileMenuOpen)
        {
            shell.CloseProfileMenuCommand.Execute(null);
        }
    }

    private void OnProfilePopupQuickAddKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ShellViewModel shell)
        {
            return;
        }

        if (e.Key == Key.Enter && shell.QuickAddGame.SubmitCommand.CanExecute(null))
        {
            shell.QuickAddGame.SubmitCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            shell.IsProfileMenuOpen = false;
            e.Handled = true;
        }
    }

    internal void FlushWindowState()
    {
        if (_windowStateStore is null)
        {
            return;
        }

        _windowStateSaveTimer?.Stop();
        _windowStateStore.Save(BuildWindowState());
    }

    private void ApplyLoadedWindowState()
    {
        UiWindowState? loaded = _loadedWindowState;
        _loadedWindowState = null;
        if (loaded is null)
        {
            return;
        }

        bool previousSuppress = _suppressWindowStateSave;
        _suppressWindowStateSave = true;
        try
        {
            if (loaded.Left is int left
                && loaded.Top is int top
                && loaded.Width is int width
                && loaded.Height is int height
                && width > 0
                && height > 0)
            {
                if (loaded.PhysicalBounds)
                {
                    IReadOnlyList<MonitorWorkArea> physicalAreas = ResolvePhysicalWorkAreas();
                    WindowRect clamped = ClampPhysicalBounds(
                        new WindowRect(left, top, width, height),
                        physicalAreas);
                    _pendingPhysicalBounds = clamped;
                    (double scaleX, double scaleY) = ResolveDpiScaleForRect(clamped, physicalAreas);
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = clamped.Left / scaleX;
                    Top = clamped.Top / scaleY;
                    Width = clamped.Width / scaleX;
                    Height = clamped.Height / scaleY;
                    _lastNormalBounds = new WindowRect(
                        (int)Math.Round(clamped.Left / scaleX),
                        (int)Math.Round(clamped.Top / scaleY),
                        (int)Math.Round(clamped.Width / scaleX),
                        (int)Math.Round(clamped.Height / scaleY));
                }
                else
                {
                    _pendingPhysicalBounds = null;
                    IReadOnlyList<WorkArea> workAreas = ResolveWorkAreas();
                    WindowRect clamped = WindowPlacementClamper.Clamp(
                        new WindowRect(left, top, width, height),
                        workAreas,
                        (int)Math.Ceiling(MinWidth),
                        (int)Math.Ceiling(MinHeight));
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = clamped.Left;
                    Top = clamped.Top;
                    Width = clamped.Width;
                    Height = clamped.Height;
                    _lastNormalBounds = clamped;
                }
            }
            else
            {
                _pendingPhysicalBounds = null;
                double currentWidth = double.IsFinite(Width) && Width > 0
                    ? Width
                    : WindowPlacementClamper.DefaultWidth;
                double currentHeight = double.IsFinite(Height) && Height > 0
                    ? Height
                    : WindowPlacementClamper.DefaultHeight;
                _lastNormalBounds = new WindowRect(
                    0,
                    0,
                    (int)Math.Round(currentWidth),
                    (int)Math.Round(currentHeight));
            }

            if (loaded.CompanionVisible is bool companionVisible && _shell is not null)
            {
                _shell.CompanionOpen = companionVisible;
            }

            if (loaded.CompanionWidth is int companionWidth && _shell is not null)
            {
                _shell.Live.SetCompanionWidth(companionWidth);
            }

            _applyMaximizedOnLoad = string.Equals(
                loaded.WindowState,
                "maximized",
                StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            _suppressWindowStateSave = previousSuppress;
        }
    }

    private IReadOnlyList<MonitorWorkArea> ResolvePhysicalWorkAreas()
    {
        try
        {
            return _workAreasProvider is not null
                ? _workAreasProvider() ?? []
                : new MonitorLocator().ListWorkAreas();
        }
        catch (Exception)
        {
            return [];
        }
    }

    private IReadOnlyList<WorkArea> ResolveWorkAreas()
    {
        IReadOnlyList<MonitorWorkArea> physical = ResolvePhysicalWorkAreas();
        var areas = new List<WorkArea>(physical.Count + 1);
        foreach (MonitorWorkArea area in physical)
        {
            if (area is null)
            {
                continue;
            }

            double scaleX = SafeScale(area.DpiScaleX);
            double scaleY = SafeScale(area.DpiScaleY);
            areas.Add(new WorkArea(
                (int)Math.Round(area.Left / scaleX),
                (int)Math.Round(area.Top / scaleY),
                (int)Math.Round(area.Right / scaleX),
                (int)Math.Round(area.Bottom / scaleY),
                area.IsPrimary));
        }

        if (areas.Count == 0)
        {
            Rect workArea = SystemParameters.WorkArea;
            areas.Add(new WorkArea(
                (int)Math.Round(workArea.Left),
                (int)Math.Round(workArea.Top),
                (int)Math.Round(workArea.Right),
                (int)Math.Round(workArea.Bottom),
                true));
        }

        return areas;
    }

    private WindowRect ClampPhysicalBounds(
        WindowRect saved,
        IReadOnlyList<MonitorWorkArea> physicalAreas)
    {
        var areas = new List<WorkArea>(physicalAreas.Count);
        foreach (MonitorWorkArea area in physicalAreas)
        {
            if (area is null || area.Width <= 0 || area.Height <= 0)
            {
                continue;
            }

            areas.Add(new WorkArea(
                area.Left,
                area.Top,
                area.Right,
                area.Bottom,
                area.IsPrimary));
        }

        if (areas.Count == 0)
        {
            return saved;
        }

        WindowRect preliminary = WindowPlacementClamper.Clamp(saved, areas, 0, 0);
        (double scaleX, double scaleY) = ResolveDpiScaleForRect(preliminary, physicalAreas);
        int minWidth = (int)Math.Ceiling(MinWidth * scaleX);
        int minHeight = (int)Math.Ceiling(MinHeight * scaleY);
        return WindowPlacementClamper.Clamp(saved, areas, minWidth, minHeight);
    }

    private static (double ScaleX, double ScaleY) ResolveDpiScaleForRect(
        WindowRect physical,
        IReadOnlyList<MonitorWorkArea> physicalAreas)
    {
        long left = physical.Left;
        long top = physical.Top;
        long right = left + physical.Width;
        long bottom = top + physical.Height;
        MonitorWorkArea? best = null;
        long bestIntersection = -1;
        foreach (MonitorWorkArea area in physicalAreas)
        {
            if (area is null || area.Width <= 0 || area.Height <= 0)
            {
                continue;
            }

            long interWidth = Math.Max(0L, Math.Min(right, area.Right) - Math.Max(left, area.Left));
            long interHeight = Math.Max(0L, Math.Min(bottom, area.Bottom) - Math.Max(top, area.Top));
            long intersection = interWidth * interHeight;
            if (intersection > bestIntersection)
            {
                bestIntersection = intersection;
                best = area;
            }
        }

        if (best is null)
        {
            return (1.0, 1.0);
        }

        return (SafeScale(best.DpiScaleX), SafeScale(best.DpiScaleY));
    }

    private static double SafeScale(double scale)
    {
        return double.IsFinite(scale) && scale > 0 ? scale : 1.0;
    }

    private void ApplyPhysicalBounds(IntPtr hwnd, WindowRect bounds)
    {
        bool previousSuppress = _suppressWindowStateSave;
        _suppressWindowStateSave = true;
        try
        {
            SetWindowPos(
                hwnd,
                IntPtr.Zero,
                bounds.Left,
                bounds.Top,
                bounds.Width,
                bounds.Height,
                SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder);
        }
        finally
        {
            _suppressWindowStateSave = previousSuppress;
        }
    }

    private void TrackWindowBoundsChange()
    {
        if (_windowStateStore is null || _suppressWindowStateSave)
        {
            return;
        }

        if (WindowState == WindowState.Normal)
        {
            UpdateLastNormalBounds();
        }

        if (WindowState != WindowState.Minimized)
        {
            ScheduleWindowStateSave();
        }
    }

    private void UpdateLastNormalBounds()
    {
        double width = ActualWidth > 0 ? ActualWidth : Width;
        double height = ActualHeight > 0 ? ActualHeight : Height;
        if (!double.IsFinite(Left)
            || !double.IsFinite(Top)
            || !double.IsFinite(width)
            || !double.IsFinite(height)
            || width <= 0
            || height <= 0)
        {
            return;
        }

        _lastNormalBounds = new WindowRect(
            (int)Math.Round(Left),
            (int)Math.Round(Top),
            (int)Math.Round(width),
            (int)Math.Round(height));
    }

    private void ScheduleWindowStateSave()
    {
        if (_windowStateStore is null || _suppressWindowStateSave)
        {
            return;
        }

        if (_windowStateSaveTimer is null)
        {
            _windowStateSaveTimer = new DispatcherTimer(
                DispatcherPriority.Background,
                Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(WindowStateSaveDelayMs),
            };
            _windowStateSaveTimer.Tick += OnWindowStateSaveTimerTick;
        }

        _windowStateSaveTimer.Stop();
        _windowStateSaveTimer.Start();
    }

    private void OnWindowStateSaveTimerTick(object? sender, EventArgs e)
    {
        _windowStateSaveTimer?.Stop();
        FlushWindowState();
    }

    private UiWindowState BuildWindowState()
    {
        UiWindowState stored = _windowStateStore?.Load().State ?? new UiWindowState();
        WindowRect bounds;
        bool physicalBounds = false;
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && TryGetPhysicalNormalBounds(hwnd, out WindowRect physical))
        {
            bounds = ClampPhysicalBounds(physical, ResolvePhysicalWorkAreas());
            physicalBounds = true;
        }
        else
        {
            bounds = ResolveSavedBounds();
        }

        bool maximized = WindowState == WindowState.Maximized
            || _lastNonMinimizedState == WindowState.Maximized;
        ShellViewModel? shell = _shell ?? DataContext as ShellViewModel;
        int? companionWidth = shell is not null
            ? UiWindowState.ClampCompanionWidth((int)Math.Round(shell.Live.CompanionWidth))
            : null;
        return stored with
        {
            Version = UiWindowStateStore.CurrentVersion,
            Left = bounds.Left,
            Top = bounds.Top,
            Width = bounds.Width,
            Height = bounds.Height,
            PhysicalBounds = physicalBounds,
            WindowState = maximized ? "maximized" : "normal",
            CompanionVisible = shell?.CompanionOpen,
            CompanionWidth = companionWidth,
            ActiveProfile = shell?.ActiveProfileKey,
            DismissedPlayerProfilePrompts = stored.DismissedPlayerProfilePrompts,
        };
    }

    private bool TryGetPhysicalNormalBounds(IntPtr hwnd, out WindowRect bounds)
    {
        bounds = new WindowRect(0, 0, 0, 0);
        if (WindowState == WindowState.Normal
            && GetWindowRect(hwnd, out NativeRect rect)
            && rect.Right > rect.Left
            && rect.Bottom > rect.Top)
        {
            bounds = new WindowRect(
                rect.Left,
                rect.Top,
                rect.Right - rect.Left,
                rect.Bottom - rect.Top);
            return true;
        }

        var placement = new NativeWindowPlacement
        {
            Length = Marshal.SizeOf<NativeWindowPlacement>(),
        };
        if (!GetWindowPlacement(hwnd, ref placement)
            || placement.NormalPosition.Right <= placement.NormalPosition.Left
            || placement.NormalPosition.Bottom <= placement.NormalPosition.Top)
        {
            return false;
        }

        NativeRect normal = placement.NormalPosition;
        bounds = new WindowRect(
            normal.Left,
            normal.Top,
            normal.Right - normal.Left,
            normal.Bottom - normal.Top);
        return true;
    }

    private WindowRect ResolveSavedBounds()
    {
        WindowRect fallback = HasUsableBounds(_lastNormalBounds)
            ? _lastNormalBounds
            : new WindowRect(
                0,
                0,
                WindowPlacementClamper.DefaultWidth,
                WindowPlacementClamper.DefaultHeight);

        if (WindowState == WindowState.Normal)
        {
            double width = ActualWidth > 0 ? ActualWidth : Width;
            double height = ActualHeight > 0 ? ActualHeight : Height;
            if (double.IsFinite(Left)
                && double.IsFinite(Top)
                && double.IsFinite(width)
                && double.IsFinite(height)
                && width > 0
                && height > 0)
            {
                return new WindowRect(
                    (int)Math.Round(Left),
                    (int)Math.Round(Top),
                    (int)Math.Round(width),
                    (int)Math.Round(height));
            }

            return fallback;
        }

        Rect restore = RestoreBounds;
        if (!restore.IsEmpty
            && double.IsFinite(restore.Left)
            && double.IsFinite(restore.Top)
            && double.IsFinite(restore.Width)
            && double.IsFinite(restore.Height)
            && restore.Width > 0
            && restore.Height > 0)
        {
            return new WindowRect(
                (int)Math.Round(restore.Left),
                (int)Math.Round(restore.Top),
                (int)Math.Round(restore.Width),
                (int)Math.Round(restore.Height));
        }

        return fallback;
    }

    private static bool HasUsableBounds(WindowRect bounds)
    {
        return bounds.Width > 0 && bounds.Height > 0;
    }

    private void OnLiveOpenImageRequested(ImageLightboxRequest request)
    {
        if (request is null || request.Preview is null)
        {
            return;
        }

        ImageLightbox.Open(request.Preview, request.Caption);
    }

    private void OnLightboxCloseRequested()
    {
        ImageLightbox.Close();
    }

    private void OnLightboxSaveRequested(ImageLightboxSaveRequest request)
    {
        if (request is null || request.Preview is null)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Save image",
            Filter = "PNG image (*.png)|*.png",
            DefaultExt = ".png",
            AddExtension = true,
            FileName = BuildDefaultImageFileName(request),
        };
        bool? result = dialog.ShowDialog(this);
        if (result != true)
        {
            return;
        }

        if (!ImageLightbox.SaveCurrentToPng(dialog.FileName))
        {
            ShellViewModel? shell = _shell ?? DataContext as ShellViewModel;
            shell?.Toasts.ShowError("Could not save image");
        }
    }

    private static string BuildDefaultImageFileName(ImageLightboxSaveRequest request)
    {
        var builder = new StringBuilder();
        foreach (char ch in request.Caption ?? string.Empty)
        {
            if (char.IsLetterOrDigit(ch) || ch is ' ' or '-' or '_')
            {
                builder.Append(ch);
            }
            else if (builder.Length > 0 && builder[^1] != ' ')
            {
                builder.Append(' ');
            }
        }

        string stem = builder.ToString().Trim();
        if (stem.Length > 60)
        {
            stem = stem[..60].Trim();
        }

        if (stem.Length == 0)
        {
            stem = "backseat-image";
        }

        return stem + ".png";
    }
}
