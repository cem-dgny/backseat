using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;

namespace Backseat.App.ViewModels;

/// <summary>
/// Reusable row ViewModel backing one entry in the Voice engine picker table.
/// Driven directly by <see cref="TtsEngineDescriptor"/> so built-in and
/// downloadable engines (Kokoro-82M, Kyutai Pocket TTS, Supertonic 3, and
/// future engines) render through one uniform ItemsControl template.
/// </summary>
public sealed class TtsEngineRowViewModel : ObservableObject
{
    private readonly long _defaultCoreBytes;
    private readonly Func<bool> _canSelectEngine;
    private readonly Func<bool> _hasModelManager;
    private readonly RelayCommand _useCommand;
    private readonly AsyncRelayCommand _downloadCommand;
    private readonly RelayCommand _cancelDownloadCommand;
    private readonly RelayCommand _sidecarMissingCommand;
    private readonly RelayCommand _toggleSetupStepsCommand;

    private bool _isSelected;
    private bool _isCompactLayout;
    private bool _isSidecarInstalled = true;
    private bool _isSetupStepsExpanded;
    private bool _useGpu;
    private TtsEngineDownloadStatus _status;

    public TtsEngineRowViewModel(
        TtsEngineDescriptor descriptor,
        bool showTopDivider,
        long defaultCoreBytes,
        Action<string> onSelect,
        Func<string, Task> onDownload,
        Action<string> onCancelDownload,
        Action<Exception> onDownloadError,
        Func<bool> canSelectEngine,
        Func<bool> hasModelManager,
        Action<string>? onSidecarMissing = null,
        Func<bool>? isSidecarInstalled = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(onSelect);
        ArgumentNullException.ThrowIfNull(onDownload);
        ArgumentNullException.ThrowIfNull(onCancelDownload);
        ArgumentNullException.ThrowIfNull(onDownloadError);
        ArgumentNullException.ThrowIfNull(canSelectEngine);
        ArgumentNullException.ThrowIfNull(hasModelManager);

        Descriptor = descriptor;
        ShowTopDivider = showTopDivider;
        _defaultCoreBytes = Math.Max(0, defaultCoreBytes);
        _canSelectEngine = canSelectEngine;
        _hasModelManager = hasModelManager;
        _isSidecarInstalled = isSidecarInstalled is null || isSidecarInstalled();

        _status = descriptor.RequiresDownload
            ? new TtsEngineDownloadStatus(
                TtsEngineDownloadState.NotDownloaded,
                false,
                0,
                _defaultCoreBytes,
                0.0,
                [])
            : new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                []);

        _useCommand = new RelayCommand(
            () => onSelect(EngineKey),
            () => !IsSelected && _canSelectEngine());
        _downloadCommand = new AsyncRelayCommand(
            () => onDownload(EngineKey),
            () => CanDownload,
            onDownloadError);
        _cancelDownloadCommand = new RelayCommand(
            () => onCancelDownload(EngineKey),
            () => CanCancelDownload);
        _sidecarMissingCommand = new RelayCommand(
            () => onSidecarMissing?.Invoke(EngineKey),
            () => onSidecarMissing is not null && IsSidecarMissing);
        _toggleSetupStepsCommand = new RelayCommand(
            ToggleSetupSteps,
            () => IsSidecarMissing);

        (SizePrimaryText, SizeSecondaryText) = SplitDownloadSize(descriptor.DownloadSizeText);
    }

    public TtsEngineDescriptor Descriptor { get; }

    public string EngineKey => Descriptor.Key;

    public string DisplayName => Descriptor.DisplayName;

    public string ShortTagline => Descriptor.ShortTagline;

    public string CompactMetaText => TtsEngineCatalog.IsZonos(EngineKey)
        ? TtsEngineCatalog.ZonosSystemUsageSummary(_useGpu)
        : Descriptor.SystemUsage.Summary;

    public bool ShowTopDivider { get; }

    public bool IsDownloadable => Descriptor.RequiresDownload;

    public bool IsSidecarInstalled => _isSidecarInstalled;

    public bool IsSidecarMissing =>
        TtsEngineCatalog.IsZonos(EngineKey) && IsReady && !_isSidecarInstalled;

    public bool UseGpu => _useGpu;

    public string UsagePrimaryText
    {
        get
        {
            if (TtsEngineCatalog.IsZonos(EngineKey))
            {
                return _useGpu
                    ? "Studio \u00b7 CUDA (~1.2 GB VRAM)"
                    : "Studio \u00b7 CPU (0 VRAM) \u00b7 Opt-in CUDA";
            }

            return Descriptor.SystemUsage.CpuOnly
                ? $"{Descriptor.SystemUsage.Compute} \u00b7 {Descriptor.SystemUsage.Vram}"
                : Descriptor.SystemUsage.Compute;
        }
    }

    public string UsageSecondaryText
    {
        get
        {
            if (TtsEngineCatalog.IsZonos(EngineKey))
            {
                return _useGpu
                    ? "CPU fallback if unavailable"
                    : "Auto-unloads when idle";
            }

            return Descriptor.SystemUsage.CpuOnly
                ? Descriptor.SystemUsage.Ram
                : Descriptor.SystemUsage.Vram;
        }
    }

    public string SizePrimaryText { get; }

    public string SizeSecondaryText { get; }

    public bool HasSizeSecondaryText => SizeSecondaryText.Length > 0;

    public bool IsCompactLayout
    {
        get => _isCompactLayout;
        private set
        {
            if (SetProperty(ref _isCompactLayout, value))
            {
                OnPropertyChanged(nameof(UsageColumnWidth));
                OnPropertyChanged(nameof(SizeColumnWidth));
                OnPropertyChanged(nameof(ActionColumnWidth));
            }
        }
    }

    public GridLength UsageColumnWidth => _isCompactLayout ? new GridLength(0) : new GridLength(188);

    public GridLength SizeColumnWidth => _isCompactLayout ? new GridLength(0) : new GridLength(96);

    public GridLength ActionColumnWidth => _isCompactLayout ? GridLength.Auto : new GridLength(128);

    public bool IsSelected => _isSelected;

    public TtsEngineDownloadStatus Status => _status;

    public TtsEngineDownloadState DownloadState => IsDownloadable
        ? _status.State
        : TtsEngineDownloadState.Ready;

    public bool IsNotDownloaded => IsDownloadable && _status.State == TtsEngineDownloadState.NotDownloaded;

    public bool IsDownloading => IsDownloadable && _status.State == TtsEngineDownloadState.Downloading;

    public bool IsReady => !IsDownloadable || _status.State == TtsEngineDownloadState.Ready;

    public bool IsError => IsDownloadable && _status.State == TtsEngineDownloadState.Error;

    public double DownloadProgressFraction =>
        double.IsFinite(_status.ProgressFraction)
            ? Math.Clamp(_status.ProgressFraction, 0.0, 1.0)
            : 0.0;

    public int DownloadPercent =>
        (int)Math.Round(DownloadProgressFraction * 100.0, MidpointRounding.AwayFromZero);

    public string DownloadButtonLabel => IsError
        ? "Retry"
        : $"Download ({SizePrimaryText})";

    public string StatusText
    {
        get
        {
            if (!IsDownloadable)
            {
                return string.Empty;
            }

            switch (_status.State)
            {
                case TtsEngineDownloadState.Downloading:
                {
                    long totalBytes = _status.TotalCoreBytes > 0
                        ? _status.TotalCoreBytes
                        : Math.Max(1, _defaultCoreBytes);
                    long downloadedBytes = Math.Clamp(_status.DownloadedBytes, 0, totalBytes);
                    int downloadedMb = (int)Math.Round(downloadedBytes / 1_000_000.0, MidpointRounding.AwayFromZero);
                    int totalMb = Math.Max(1, (int)Math.Round(totalBytes / 1_000_000.0, MidpointRounding.AwayFromZero));
                    return $"Downloading {DownloadPercent.ToString(CultureInfo.InvariantCulture)}% ({downloadedMb.ToString(CultureInfo.InvariantCulture)} / {totalMb.ToString(CultureInfo.InvariantCulture)} MB)";
                }
                case TtsEngineDownloadState.Ready:
                    if (TtsEngineCatalog.IsZonos(EngineKey))
                    {
                        if (!_isSidecarInstalled)
                        {
                            return "Extra setup required";
                        }

                        return _useGpu
                            ? "Ready \u00b7 CUDA (~1.2 GB VRAM, CPU fallback)"
                            : "Ready \u00b7 CPU, 0 MB VRAM, 44.1 kHz";
                    }

                    return TtsEngineCatalog.IsSupertonic(EngineKey)
                        ? "Ready \u00B7 CPU, 0 MB VRAM, 44.1 kHz"
                        : "Ready \u00B7 CPU, 0 MB VRAM";
                case TtsEngineDownloadState.Error:
                    return string.IsNullOrWhiteSpace(_status.ErrorMessage)
                        ? "Download failed. Check your connection and retry."
                        : _status.ErrorMessage;
                default:
                    return TtsEngineCatalog.IsZonos(EngineKey)
                        ? $"Not downloaded \u00b7 {SizePrimaryText} disk ({(_useGpu ? "CUDA opt-in" : "CPU default")})"
                        : $"Not downloaded \u00B7 {SizePrimaryText} disk (CPU only)";
            }
        }
    }

    public bool ShowInUseBadge => IsSelected && (!IsDownloadable || (IsReady && !IsSidecarMissing));

    public bool ShowUseButton => !IsSelected && (!IsDownloadable || (IsReady && !IsSidecarMissing));

    public bool ShowSidecarMissingButton => IsSidecarMissing;

    public bool IsSetupStepsExpanded => _isSetupStepsExpanded;

    public bool ShowSetupStepsPanel => IsSidecarMissing && _isSetupStepsExpanded;

    public string SetupStepsToggleLabel => _isSetupStepsExpanded ? "Hide setup steps" : "Setup steps";

    public string SetupCommandText => TtsEngineCatalog.IsZonos(EngineKey)
        ? TtsEngineCatalog.ZonosBuildCommand
        : string.Empty;

    public bool ShowDownloadButton => IsDownloadable && IsNotDownloaded;

    public bool ShowCancelButton => IsDownloadable && IsDownloading;

    public bool ShowRetryButton => IsDownloadable && IsError;

    public bool ShowNotDownloadedCaption => IsDownloadable && IsSelected && IsNotDownloaded;

    public bool ShowDownloadingPanel => IsDownloadable && IsDownloading;

    public bool ShowReadyCaption => IsDownloadable && IsSelected && IsReady && !IsSidecarMissing;

    public bool ShowSidecarMissingCaption => IsSidecarMissing;

    public bool ShowErrorCaption => IsDownloadable && IsError;

    public bool CanDownload =>
        IsDownloadable
        && _hasModelManager()
        && !IsDownloading
        && !IsReady;

    public bool CanCancelDownload => IsDownloadable && IsDownloading;

    public string InUseAutomationName => $"{DisplayName} in use";

    public string UseAutomationName => $"Use {DisplayName}";

    public string UseToolTip => $"Switch live to {DisplayName}";

    public string DownloadAutomationName => $"Download {DisplayName}";

    public string DownloadToolTip => TtsEngineCatalog.IsZonos(EngineKey)
        ? $"Download {DisplayName} GGUF bundle ({SizePrimaryText})"
        : $"Download {DisplayName} ONNX bundle ({SizePrimaryText})";

    public string SidecarMissingAutomationName => $"{DisplayName} extra setup required";

    public string SetupStepsToggleAutomationName => $"{DisplayName} setup steps";

    public string SetupStepsAutomationName => $"{DisplayName} setup instructions";

    public string SetupStepsToggleToolTip => _isSetupStepsExpanded
        ? "Hide the one-time setup steps for Studio Natural"
        : "Show the one-time setup steps for Studio Natural";

    public string CancelAutomationName => $"Cancel {DisplayName} download";

    public string CancelToolTip => $"Cancel the {DisplayName} model download";

    public string RetryAutomationName => $"Retry {DisplayName} download";

    public string RetryToolTip => $"Retry downloading the {DisplayName} model bundle";

    public string StatusAutomationName => $"{DisplayName} model status";

    public string ProgressAutomationName => $"{DisplayName} download progress";

    public string ReadyAutomationName => $"{DisplayName} model ready";

    public string ErrorAutomationName => $"{DisplayName} download error";

    public ICommand UseCommand => _useCommand;

    public AsyncRelayCommand DownloadCommand => _downloadCommand;

    public ICommand CancelDownloadCommand => _cancelDownloadCommand;

    public ICommand SidecarMissingCommand => _sidecarMissingCommand;

    public ICommand ToggleSetupStepsCommand => _toggleSetupStepsCommand;

    public void SetCompactLayout(bool isCompact)
    {
        IsCompactLayout = isCompact;
    }

    public void SetSidecarInstalled(bool isInstalled)
    {
        if (_isSidecarInstalled == isInstalled)
        {
            return;
        }

        _isSidecarInstalled = isInstalled;
        RaiseStateProperties();
    }

    private void ToggleSetupSteps()
    {
        if (!IsSidecarMissing)
        {
            return;
        }

        _isSetupStepsExpanded = !_isSetupStepsExpanded;
        OnPropertyChanged(nameof(IsSetupStepsExpanded));
        OnPropertyChanged(nameof(ShowSetupStepsPanel));
        OnPropertyChanged(nameof(SetupStepsToggleLabel));
        OnPropertyChanged(nameof(SetupStepsToggleToolTip));
    }

    public void SetUseGpu(bool useGpu)
    {
        if (_useGpu == useGpu)
        {
            return;
        }

        _useGpu = useGpu;
        OnPropertyChanged(nameof(UseGpu));
        OnPropertyChanged(nameof(UsagePrimaryText));
        OnPropertyChanged(nameof(UsageSecondaryText));
        OnPropertyChanged(nameof(CompactMetaText));
        OnPropertyChanged(nameof(StatusText));
    }

    public void UpdateSelection(bool isSelected)
    {
        _isSelected = isSelected;
        RaiseStateProperties();
    }

    public void UpdateStatus(TtsEngineDownloadStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!IsDownloadable)
        {
            return;
        }

        _status = status;
        RaiseStateProperties();
    }

    public void NotifyCanExecuteChanged()
    {
        _useCommand.NotifyCanExecuteChanged();
        _downloadCommand.NotifyCanExecuteChanged();
        _cancelDownloadCommand.NotifyCanExecuteChanged();
        _sidecarMissingCommand.NotifyCanExecuteChanged();
        _toggleSetupStepsCommand.NotifyCanExecuteChanged();
    }

    private void RaiseStateProperties()
    {
        if (!IsSidecarMissing)
        {
            _isSetupStepsExpanded = false;
        }

        OnPropertyChanged(nameof(IsSelected));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(DownloadState));
        OnPropertyChanged(nameof(IsNotDownloaded));
        OnPropertyChanged(nameof(IsDownloading));
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(IsError));
        OnPropertyChanged(nameof(IsSidecarInstalled));
        OnPropertyChanged(nameof(IsSidecarMissing));
        OnPropertyChanged(nameof(DownloadProgressFraction));
        OnPropertyChanged(nameof(DownloadPercent));
        OnPropertyChanged(nameof(DownloadButtonLabel));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ShowInUseBadge));
        OnPropertyChanged(nameof(ShowUseButton));
        OnPropertyChanged(nameof(ShowSidecarMissingButton));
        OnPropertyChanged(nameof(IsSetupStepsExpanded));
        OnPropertyChanged(nameof(ShowSetupStepsPanel));
        OnPropertyChanged(nameof(SetupStepsToggleLabel));
        OnPropertyChanged(nameof(SetupStepsToggleToolTip));
        OnPropertyChanged(nameof(SetupCommandText));
        OnPropertyChanged(nameof(ShowDownloadButton));
        OnPropertyChanged(nameof(ShowCancelButton));
        OnPropertyChanged(nameof(ShowRetryButton));
        OnPropertyChanged(nameof(ShowNotDownloadedCaption));
        OnPropertyChanged(nameof(ShowDownloadingPanel));
        OnPropertyChanged(nameof(ShowReadyCaption));
        OnPropertyChanged(nameof(ShowSidecarMissingCaption));
        OnPropertyChanged(nameof(ShowErrorCaption));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanCancelDownload));
        NotifyCanExecuteChanged();
    }

    private static (string Primary, string Secondary) SplitDownloadSize(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return (string.Empty, string.Empty);
        }

        int parenIndex = raw.IndexOf(" (", StringComparison.Ordinal);
        if (parenIndex <= 0 || !raw.EndsWith(')'))
        {
            return (raw, string.Empty);
        }

        return (raw[..parenIndex], raw[(parenIndex + 2)..^1]);
    }
}
