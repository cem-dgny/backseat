using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;

namespace Backseat.App.Views;

public partial class LiveView : UserControl
{
    private const double NearBottomThreshold = 48;

    private DispatcherTimer? _ttlTimer;
    private LiveViewModel? _boundViewModel;
    private LiveViewModel? _lastAttachedViewModel;
    private bool _isNearBottom = true;
    private int _restoreScrollRevisionSeen;
    private int _earlierLoadScrollRevisionSeen;
    private bool _scrollToBottomPending;
    private bool _preserveScrollPending;
    private bool _applyingScrollAdjustment;
    private double _anchorExtentHeight;
    private double _anchorVerticalOffset;
    private Button? _pressedPttButton;
    private PttMode _pressedPttMode;
    private Task? _pendingDropTask;
    private bool _isDraggingSplitter;
    private double _dragStartPointerX;
    private double _dragStartCompanionWidth;

    public LiveView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnSizeChanged;
        PreviewKeyDown += OnLiveViewPreviewKeyDown;
        VisionButton.PreviewMouseLeftButtonDown += OnVisionMouseDown;
        VisionButton.PreviewMouseLeftButtonUp += OnVisionMouseUp;
        VisionButton.LostMouseCapture += OnPttLostMouseCapture;
        VisionButton.PreviewKeyDown += OnVisionKeyDown;
        VisionButton.PreviewKeyUp += OnVisionKeyUp;
        VisionButton.LostKeyboardFocus += OnPttLostKeyboardFocus;
        ClipboardButton.PreviewMouseLeftButtonDown += OnClipboardMouseDown;
        ClipboardButton.PreviewMouseLeftButtonUp += OnClipboardMouseUp;
        ClipboardButton.LostMouseCapture += OnPttLostMouseCapture;
        ClipboardButton.PreviewKeyDown += OnClipboardKeyDown;
        ClipboardButton.PreviewKeyUp += OnClipboardKeyUp;
        ClipboardButton.LostKeyboardFocus += OnPttLostKeyboardFocus;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        StartTtlTimer();
        (bool isNewViewModel, bool restoreAdvancedWhileDetached) = AttachViewModel();
        UpdateAdaptive();
        if (_boundViewModel is { Turns.Count: > 0 }
            && !_preserveScrollPending
            && (isNewViewModel || restoreAdvancedWhileDetached || _isNearBottom))
        {
            RequestScrollToBottom();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopTtlTimer();
        DetachViewModel();
        ReleasePtt();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && _isNearBottom && !_preserveScrollPending && _boundViewModel is { Turns.Count: > 0 })
        {
            RequestScrollToBottom();
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        (bool isNewViewModel, bool restoreAdvancedWhileDetached) = AttachViewModel();
        UpdateAdaptive();
        if (IsLoaded)
        {
            StartTtlTimer();
        }

        if (_boundViewModel is { Turns.Count: > 0 }
            && (isNewViewModel || restoreAdvancedWhileDetached))
        {
            _isNearBottom = true;
            _scrollToBottomPending = true;
            if (IsLoaded)
            {
                QueueScrollToBottom();
            }
        }
        else if (IsLoaded && _isNearBottom && !_preserveScrollPending && _boundViewModel is { Turns.Count: > 0 })
        {
            QueueScrollToBottom();
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateAdaptive();
    }

    private (bool IsNewViewModel, bool RestoreAdvancedWhileDetached) AttachViewModel()
    {
        var next = DataContext as LiveViewModel;
        if (ReferenceEquals(next, _boundViewModel))
        {
            return (false, false);
        }

        if (_boundViewModel is not null)
        {
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        bool isNewViewModel = !ReferenceEquals(next, _lastAttachedViewModel);
        bool restoreAdvancedWhileDetached = false;

        _boundViewModel = next;
        _lastAttachedViewModel = next;
        _scrollToBottomPending = false;
        _preserveScrollPending = false;
        if (_boundViewModel is not null)
        {
            if (isNewViewModel)
            {
                _restoreScrollRevisionSeen = _boundViewModel.RestoreScrollRevision;
            }
            else if (_boundViewModel.RestoreScrollRevision != _restoreScrollRevisionSeen)
            {
                _restoreScrollRevisionSeen = _boundViewModel.RestoreScrollRevision;
                restoreAdvancedWhileDetached = true;
            }

            _earlierLoadScrollRevisionSeen = _boundViewModel.EarlierLoadScrollRevision;
            _boundViewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        return (isNewViewModel, restoreAdvancedWhileDetached);
    }

    private void DetachViewModel()
    {
        _scrollToBottomPending = false;
        _preserveScrollPending = false;
        if (_boundViewModel is not null)
        {
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _boundViewModel = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LiveViewModel.RestoreScrollRevision))
        {
            int revision = _boundViewModel?.RestoreScrollRevision ?? 0;
            if (revision != _restoreScrollRevisionSeen)
            {
                _restoreScrollRevisionSeen = revision;
                RequestScrollToBottom();
            }

            return;
        }

        if (e.PropertyName == nameof(LiveViewModel.EarlierLoadScrollRevision))
        {
            int revision = _boundViewModel?.EarlierLoadScrollRevision ?? 0;
            if (revision != _earlierLoadScrollRevisionSeen)
            {
                _earlierLoadScrollRevisionSeen = revision;
                _anchorExtentHeight = StreamScroll.ExtentHeight;
                _anchorVerticalOffset = StreamScroll.VerticalOffset;
                _preserveScrollPending = true;
                _scrollToBottomPending = false;
                _isNearBottom = false;
            }

            return;
        }

        if (e.PropertyName != nameof(LiveViewModel.StreamRevision))
        {
            return;
        }

        if (_preserveScrollPending)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ApplyPendingEarlierScrollAnchor(finalize: true));
            return;
        }

        if (_scrollToBottomPending || _isNearBottom)
        {
            QueueScrollToBottom();
        }
    }

    private void RequestScrollToBottom()
    {
        _preserveScrollPending = false;
        _isNearBottom = true;
        _scrollToBottomPending = true;
        QueueScrollToBottom();
    }

    private void QueueScrollToBottom()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_preserveScrollPending)
            {
                return;
            }

            if (!_scrollToBottomPending && !_isNearBottom)
            {
                return;
            }

            _scrollToBottomPending = false;
            ScrollStreamToBottomInternal();
        });
    }

    private void ApplyPendingEarlierScrollAnchor(bool finalize)
    {
        if (!_preserveScrollPending)
        {
            return;
        }

        if (finalize)
        {
            StreamScroll.UpdateLayout();
        }

        double delta = StreamScroll.ExtentHeight - _anchorExtentHeight;
        if (delta > 0.01)
        {
            double targetOffset = Math.Clamp(
                _anchorVerticalOffset + delta,
                0,
                StreamScroll.ScrollableHeight);
            _applyingScrollAdjustment = true;
            try
            {
                StreamScroll.ScrollToVerticalOffset(targetOffset);
            }
            finally
            {
                _applyingScrollAdjustment = false;
            }
        }

        if (finalize)
        {
            _preserveScrollPending = false;
            _isNearBottom = StreamScroll.ScrollableHeight - StreamScroll.VerticalOffset <= NearBottomThreshold;
        }
    }

    private void ScrollStreamToBottomInternal()
    {
        _applyingScrollAdjustment = true;
        try
        {
            StreamScroll.UpdateLayout();
            StreamScroll.ScrollToEnd();
            StreamScroll.UpdateLayout();
        }
        finally
        {
            _applyingScrollAdjustment = false;
        }

        _isNearBottom = StreamScroll.ScrollableHeight - StreamScroll.VerticalOffset <= NearBottomThreshold;
    }

    private void OnStreamScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_applyingScrollAdjustment)
        {
            return;
        }

        if (_preserveScrollPending)
        {
            if (Math.Abs(e.ExtentHeightChange) > 0.01)
            {
                ApplyPendingEarlierScrollAnchor(finalize: false);
            }

            return;
        }

        if (Math.Abs(e.ExtentHeightChange) < 0.01)
        {
            if (Math.Abs(e.ViewportHeightChange) > 0.01 && (_scrollToBottomPending || _isNearBottom))
            {
                _applyingScrollAdjustment = true;
                try
                {
                    StreamScroll.ScrollToEnd();
                }
                finally
                {
                    _applyingScrollAdjustment = false;
                }

                _isNearBottom = true;
                return;
            }

            bool nearBottom = StreamScroll.ScrollableHeight - StreamScroll.VerticalOffset <= NearBottomThreshold;
            _isNearBottom = nearBottom;
            if (!nearBottom)
            {
                _scrollToBottomPending = false;
            }

            return;
        }

        if (e.ExtentHeightChange > 0.01 && (_scrollToBottomPending || _isNearBottom))
        {
            _applyingScrollAdjustment = true;
            try
            {
                StreamScroll.ScrollToEnd();
            }
            finally
            {
                _applyingScrollAdjustment = false;
            }

            _isNearBottom = true;
        }
    }

    private void UpdateAdaptive()
    {
        if (DataContext is not LiveViewModel viewModel)
        {
            return;
        }

        Window? window = Window.GetWindow(this);
        double windowWidth = window is not null ? window.ActualWidth : 0;
        double effectiveWidth = windowWidth > 0 ? windowWidth : ActualWidth;
        if (effectiveWidth > 0)
        {
            viewModel.SetAdaptiveState(AdaptiveStateHelper.FromWidth(effectiveWidth), effectiveWidth);
        }

        if (ActualWidth > 0)
        {
            viewModel.SetWorkspaceWidth(ActualWidth);
        }
    }

    private void OnCompanionSplitterDragStarted(object sender, DragStartedEventArgs e)
    {
        if (DataContext is not LiveViewModel viewModel)
        {
            return;
        }

        _isDraggingSplitter = true;
        _dragStartPointerX = Mouse.GetPosition(WorkspaceGrid).X;
        _dragStartCompanionWidth = viewModel.CompanionWidth;
        CompanionSplitter.Tag = "Dragging";
    }

    private void OnCompanionSplitterDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (!_isDraggingSplitter || DataContext is not LiveViewModel viewModel)
        {
            return;
        }

        // Keep Grid columns controlled by CompanionHost.Width binding rather than fixed GridSplitter overrides.
        StreamColumn.Width = new GridLength(1, GridUnitType.Star);
        CompanionColumn.Width = GridLength.Auto;

        double delta = Mouse.GetPosition(WorkspaceGrid).X - _dragStartPointerX;
        viewModel.SetCompanionWidth(_dragStartCompanionWidth - delta);
    }

    private void OnCompanionSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isDraggingSplitter = false;
        CompanionSplitter.Tag = null;
        StreamColumn.Width = new GridLength(1, GridUnitType.Star);
        CompanionColumn.Width = GridLength.Auto;
    }

    private void OnCompanionSplitterDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not LiveViewModel viewModel)
        {
            return;
        }

        e.Handled = true;
        viewModel.ResetCompanionWidth();
    }

    private void OnCompanionSplitterKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleSplitterKeyDown(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
    }

    internal bool HandleSplitterKeyDown(Key key, ModifierKeys modifiers)
    {
        if (DataContext is not LiveViewModel viewModel)
        {
            return false;
        }

        double step = (modifiers & ModifierKeys.Shift) != 0 ? 4 : 16;
        switch (key)
        {
            case Key.Left:
                viewModel.AdjustCompanionWidth(step);
                return true;
            case Key.Right:
                viewModel.AdjustCompanionWidth(-step);
                return true;
            case Key.Home:
                viewModel.ResetCompanionWidth();
                return true;
            default:
                return false;
        }
    }

    private void OnCompanionScrimMouseDown(object sender, MouseButtonEventArgs e)
    {
        DismissCompanionDrawer();
        e.Handled = true;
    }

    internal void DismissCompanionDrawer()
    {
        if (DataContext is LiveViewModel viewModel && viewModel.IsCompanionDrawerVisible)
        {
            viewModel.IsCompanionOpen = false;
        }
    }

    private void OnLiveViewPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not LiveViewModel viewModel)
        {
            return;
        }

        if (IsInsideOpenComboBox(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (viewModel.HandleEscape())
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

    private void StartTtlTimer()
    {
        if (_ttlTimer is not null)
        {
            return;
        }

        _ttlTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _ttlTimer.Tick += OnTtlTick;
        _ttlTimer.Start();
    }

    private void StopTtlTimer()
    {
        if (_ttlTimer is null)
        {
            return;
        }

        _ttlTimer.Stop();
        _ttlTimer.Tick -= OnTtlTick;
        _ttlTimer = null;
    }

    private void OnTtlTick(object? sender, EventArgs e)
    {
        if (DataContext is LiveViewModel viewModel)
        {
            viewModel.Staging.Tick();
        }
    }

    private void OnVisionMouseDown(object sender, MouseButtonEventArgs e)
    {
        BeginPtt(VisionButton, PttMode.Vision, e);
    }

    private void OnClipboardMouseDown(object sender, MouseButtonEventArgs e)
    {
        BeginPtt(ClipboardButton, PttMode.Clipboard, e);
    }

    private void OnVisionMouseUp(object sender, MouseButtonEventArgs e)
    {
        EndPtt(VisionButton, e);
    }

    private void OnClipboardMouseUp(object sender, MouseButtonEventArgs e)
    {
        EndPtt(ClipboardButton, e);
    }

    private void OnVisionKeyDown(object sender, KeyEventArgs e)
    {
        if (IsHoldKey(e.Key) && !e.IsRepeat)
        {
            BeginKeyboardPtt(VisionButton, PttMode.Vision, e);
        }
    }

    private void OnClipboardKeyDown(object sender, KeyEventArgs e)
    {
        if (IsHoldKey(e.Key) && !e.IsRepeat)
        {
            BeginKeyboardPtt(ClipboardButton, PttMode.Clipboard, e);
        }
    }

    private void OnVisionKeyUp(object sender, KeyEventArgs e)
    {
        if (IsHoldKey(e.Key))
        {
            EndPtt(VisionButton, e);
        }
    }

    private void OnClipboardKeyUp(object sender, KeyEventArgs e)
    {
        if (IsHoldKey(e.Key))
        {
            EndPtt(ClipboardButton, e);
        }
    }

    private void OnPttLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(_pressedPttButton, sender))
        {
            ReleasePtt();
        }
    }

    private void OnPttLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (ReferenceEquals(_pressedPttButton, sender))
        {
            ReleasePtt();
        }
    }

    private bool IsTapMode => DataContext is LiveViewModel viewModel && viewModel.IsTapMode;

    private void BeginPtt(Button button, PttMode mode, MouseButtonEventArgs e)
    {
        if (!button.IsEnabled)
        {
            return;
        }

        if (!IsTapMode && _pressedPttButton is not null)
        {
            return;
        }

        e.Handled = true;
        PressPttButton(button, mode, captureMouse: !IsTapMode);
    }

    private void BeginKeyboardPtt(Button button, PttMode mode, KeyEventArgs e)
    {
        if (!button.IsEnabled)
        {
            return;
        }

        if (!IsTapMode && _pressedPttButton is not null)
        {
            return;
        }

        e.Handled = true;
        PressPttButton(button, mode, captureMouse: false);
    }

    internal void PressPttButton(Button button, PttMode mode, bool captureMouse = false)
    {
        if (!button.IsEnabled)
        {
            return;
        }

        if (IsTapMode)
        {
            TapPtt(button, mode);
            return;
        }

        if (_pressedPttButton is not null)
        {
            return;
        }

        _pressedPttButton = button;
        _pressedPttMode = mode;
        if (captureMouse)
        {
            try
            {
                button.CaptureMouse();
            }
            catch (InvalidOperationException)
            {
            }
        }

        if (DataContext is LiveViewModel viewModel)
        {
            _ = viewModel.PressPtt(mode);
        }
    }

    private void TapPtt(Button button, PttMode mode)
    {
        if (!button.IsEnabled)
        {
            return;
        }

        Button? stale = _pressedPttButton;
        _pressedPttButton = null;
        _pressedPttMode = mode;
        if (stale is not null && stale.IsMouseCaptured)
        {
            stale.ReleaseMouseCapture();
        }

        if (DataContext is LiveViewModel viewModel)
        {
            _ = viewModel.PressPtt(mode);
        }
    }

    internal void EndPttPointer(Button button)
    {
        if (IsTapMode || !ReferenceEquals(_pressedPttButton, button))
        {
            return;
        }

        ReleasePtt();
    }

    private void EndPtt(Button button, MouseButtonEventArgs e)
    {
        if (IsTapMode || !ReferenceEquals(_pressedPttButton, button))
        {
            return;
        }

        e.Handled = true;
        ReleasePtt();
    }

    private void EndPtt(Button button, KeyEventArgs e)
    {
        if (IsTapMode || !ReferenceEquals(_pressedPttButton, button))
        {
            return;
        }

        e.Handled = true;
        ReleasePtt();
    }

    private void ReleasePtt()
    {
        Button? button = _pressedPttButton;
        if (button is null)
        {
            return;
        }

        PttMode mode = _pressedPttMode;
        _pressedPttButton = null;
        if (button.IsMouseCaptured)
        {
            button.ReleaseMouseCapture();
        }

        if (DataContext is LiveViewModel viewModel)
        {
            _ = viewModel.ReleasePtt(mode);
        }
    }

    private static bool IsHoldKey(Key key) => key is Key.Space or Key.Enter;

    private void OnPreviewDragEnter(object sender, DragEventArgs e)
    {
        e.Effects = ProcessDragOver(e.Data);
        e.Handled = true;
    }

    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = ProcessDragOver(e.Data);
        e.Handled = true;
    }

    private void OnPreviewDragLeave(object sender, DragEventArgs e)
    {
        ProcessDragLeave(e.GetPosition(this));
        e.Handled = true;
    }

    private void OnPreviewDrop(object sender, DragEventArgs e)
    {
        e.Effects = ProcessDrop(e.Data);
        e.Handled = true;
    }

    internal DragDropEffects ProcessDragOver(IDataObject? data)
    {
        bool valid = HasSupportedDropCandidate(data);
        if (valid)
        {
            ShowDropOverlay();
        }
        else
        {
            HideDropOverlay();
        }

        return valid ? DragDropEffects.Copy : DragDropEffects.None;
    }

    internal void ProcessDragLeave(Point position)
    {
        if (position.X < 0
            || position.Y < 0
            || position.X > ActualWidth
            || position.Y > ActualHeight)
        {
            HideDropOverlay();
        }
    }

    internal Task? PendingDropTask => _pendingDropTask;

    internal DragDropEffects ProcessDrop(IDataObject? data)
    {
        HideDropOverlay();
        _pendingDropTask = null;
        if (!TryGetDroppedPaths(data, out string[] paths))
        {
            return DragDropEffects.None;
        }

        bool hasCandidate = paths.Any(LiveViewModel.IsSupportedDropImage);
        if (DataContext is LiveViewModel viewModel)
        {
            _pendingDropTask = viewModel.StageDroppedFilesAsync(paths);
        }

        return hasCandidate ? DragDropEffects.Copy : DragDropEffects.None;
    }

    internal void ShowDropOverlay()
    {
        DropOverlay.Visibility = Visibility.Visible;
    }

    internal void HideDropOverlay()
    {
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    private bool HasSupportedDropCandidate(IDataObject? data)
    {
        return TryGetDroppedPaths(data, out string[] paths)
            && paths.Any(LiveViewModel.IsSupportedDropImage);
    }

    private static bool TryGetDroppedPaths(IDataObject? data, out string[] paths)
    {
        paths = [];
        if (data is null || !data.GetDataPresent(DataFormats.FileDrop))
        {
            return false;
        }

        if (data.GetData(DataFormats.FileDrop) is not string[] dropped || dropped.Length == 0)
        {
            return false;
        }

        paths = dropped;
        return true;
    }

    public void ScrollStreamToBottom()
    {
        StreamScroll.ScrollToEnd();
    }

    private void OnQuickAddGameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        if (DataContext is LiveViewModel viewModel && viewModel.QuickAddGame.SubmitCommand.CanExecute(null))
        {
            viewModel.QuickAddGame.SubmitCommand.Execute(null);
            e.Handled = true;
        }
    }
}
