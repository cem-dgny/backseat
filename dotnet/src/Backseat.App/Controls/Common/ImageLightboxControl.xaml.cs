using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;

namespace Backseat.App.Controls.Common;

public partial class ImageLightboxControl : UserControl
{
    private const double MinZoom = 0.5;
    private const double MaxZoom = 4.0;
    private const double ZoomStep = 1.15;
    private const double MaxCardWidth = 960;
    private const double MaxCardHeight = 720;

    private BitmapSource? _source;
    private double _zoom = 1.0;
    private IInputElement? _previousFocus;

    public ImageLightboxControl()
    {
        InitializeComponent();
        SizeChanged += OnControlSizeChanged;
    }

    public event Action? CloseRequested;

    public event Action<ImageLightboxSaveRequest>? SaveRequested;

    public bool IsOpen { get; private set; }

    public ImagePreview? Preview { get; private set; }

    public string Caption { get; private set; } = string.Empty;

    public double Zoom => _zoom;

    public void Open(ImagePreview preview, string caption)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (!IsOpen)
        {
            _previousFocus = Keyboard.FocusedElement;
        }

        Preview = preview;
        Caption = caption ?? string.Empty;
        CaptionText.Text = Caption;
        CaptionText.ToolTip = Caption.Length > 0 ? Caption : null;

        _zoom = 1.0;
        ApplyZoom();
        LoadPreviewImage();

        IsOpen = true;
        Visibility = Visibility.Visible;
        IsHitTestVisible = true;
        OverlayRoot.Visibility = Visibility.Visible;
        OverlayRoot.IsHitTestVisible = true;
        UpdateCardSize();
        ImageScroll.ScrollToHome();
        ImageScroll.ScrollToLeftEnd();
        FocusCloseButton();
    }

    public void Close()
    {
        if (!IsOpen && Visibility == Visibility.Collapsed)
        {
            return;
        }

        IsOpen = false;
        Preview = null;
        Caption = string.Empty;
        CaptionText.Text = string.Empty;
        CaptionText.ToolTip = null;

        PreviewImage.Source = null;
        _source = null;
        PreviewImage.Visibility = Visibility.Collapsed;
        ErrorText.Visibility = Visibility.Collapsed;
        SaveButton.IsEnabled = false;
        _zoom = 1.0;
        ApplyZoom();

        OverlayRoot.Visibility = Visibility.Collapsed;
        OverlayRoot.IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        IsHitTestVisible = false;

        IInputElement? previous = _previousFocus;
        _previousFocus = null;
        if (previous is UIElement { IsVisible: true, IsEnabled: true, Focusable: true })
        {
            try
            {
                Keyboard.Focus(previous);
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    public void CloseFromKeyboard()
    {
        RequestClose();
    }

    internal bool TryLoadImage(out BitmapSource? source)
    {
        source = null;
        ImagePreview? preview = Preview;
        if (preview?.Data is null || preview.Data.Length == 0)
        {
            return false;
        }

        try
        {
            using var stream = new MemoryStream(preview.Data, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            source = bitmap;
            return true;
        }
        catch (Exception)
        {
            source = null;
            return false;
        }
    }

    public bool SaveCurrentToPng(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _source is null)
        {
            return false;
        }

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(_source));
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            encoder.Save(stream);
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Could not save image '{path}': {ex.Message}");
            return false;
        }
    }

    private void LoadPreviewImage()
    {
        if (TryLoadImage(out BitmapSource? source) && source is not null)
        {
            _source = source;
            PreviewImage.Source = source;
            PreviewImage.Visibility = Visibility.Visible;
            ErrorText.Visibility = Visibility.Collapsed;
            SaveButton.IsEnabled = true;
            return;
        }

        _source = null;
        PreviewImage.Source = null;
        PreviewImage.Visibility = Visibility.Collapsed;
        ErrorText.Visibility = Visibility.Visible;
        SaveButton.IsEnabled = false;
    }

    private void RequestClose()
    {
        if (!IsOpen)
        {
            return;
        }

        Close();
        CloseRequested?.Invoke();
    }

    private void ApplyZoom()
    {
        _zoom = Math.Clamp(_zoom, MinZoom, MaxZoom);
        ZoomTransform.ScaleX = _zoom;
        ZoomTransform.ScaleY = _zoom;
        ZoomText.Text = $"{Math.Round(_zoom * 100, MidpointRounding.AwayFromZero)}%";
    }

    private void OnControlSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateCardSize();
    }

    private void UpdateCardSize()
    {
        double margin = ResolveDouble("Sp6", 24) * 2;
        double width = Math.Min(MaxCardWidth, Math.Max(0, ActualWidth - margin));
        double height = Math.Min(MaxCardHeight, Math.Max(0, ActualHeight - margin));
        if (width <= 0 || height <= 0)
        {
            return;
        }

        Card.Width = width;
        Card.Height = height;
    }

    private double ResolveDouble(string key, double fallback)
    {
        if (TryFindResource(key) is double local)
        {
            return local;
        }

        if (Application.Current?.TryFindResource(key) is double application)
        {
            return application;
        }

        return fallback;
    }

    internal bool IsBackdropSource(object? source)
    {
        return ReferenceEquals(source, Backdrop)
            || ReferenceEquals(source, OverlayRoot)
            || ReferenceEquals(source, this);
    }

    internal void ActivateBackdrop()
    {
        RequestClose();
    }

    private void OnRootMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsBackdropSource(e.OriginalSource))
        {
            e.Handled = true;
            RequestClose();
        }
    }

    private void OnImageMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2)
        {
            return;
        }

        e.Handled = true;
        ToggleZoom();
    }

    private void OnImageMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!IsOpen || e.Delta == 0 || e.Handled)
        {
            return;
        }

        double factor = e.Delta > 0 ? ZoomStep : 1.0 / ZoomStep;
        ZoomBy(factor);
        e.Handled = true;
    }

    internal void ZoomBy(double factor)
    {
        _zoom *= factor;
        ApplyZoom();
    }

    internal void ToggleZoom()
    {
        _zoom = Math.Abs(_zoom - 1.0) < 0.001 ? 2.0 : 1.0;
        ApplyZoom();
    }

    private void FocusCloseButton()
    {
        try
        {
            UpdateLayout();
            CloseButton.Focus();
            Keyboard.Focus(CloseButton);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_source is not null && Preview is ImagePreview preview)
        {
            SaveRequested?.Invoke(new ImageLightboxSaveRequest(preview, Caption));
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        RequestClose();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsOpen)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            RequestClose();
            return;
        }

        if (e.Key == Key.Tab)
        {
            e.Handled = true;
            IInputElement? focused = Keyboard.FocusedElement;
            UIElement target;
            if (!SaveButton.IsEnabled)
            {
                target = CloseButton;
            }
            else if (ReferenceEquals(focused, SaveButton))
            {
                target = CloseButton;
            }
            else if (ReferenceEquals(focused, CloseButton))
            {
                target = SaveButton;
            }
            else
            {
                bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                target = shift ? SaveButton : CloseButton;
            }

            try
            {
                target.Focus();
                Keyboard.Focus(target);
            }
            catch (InvalidOperationException)
            {
            }

            return;
        }

        if (e.Key is Key.Add or Key.OemPlus)
        {
            ZoomBy(ZoomStep);
            e.Handled = true;
        }
        else if (e.Key is Key.Subtract or Key.OemMinus)
        {
            ZoomBy(1.0 / ZoomStep);
            e.Handled = true;
        }
        else if (e.Key is Key.D0 or Key.NumPad0)
        {
            _zoom = 1.0;
            ApplyZoom();
            e.Handled = true;
        }
    }
}
