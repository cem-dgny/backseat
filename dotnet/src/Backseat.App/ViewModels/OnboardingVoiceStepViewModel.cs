using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Windows.Audio;

namespace Backseat.App.ViewModels;

/// <summary>Settings payload applied when leaving Step 3 (Voice) of the onboarding wizard.</summary>
public sealed record OnboardingVoiceApplyRequest(
    string? InputDevice,
    string TtsEngineId,
    string SupertonicLanguage,
    bool TtsMuted);

/// <summary>
/// One selectable TTS engine row shown in Step 3 of the onboarding wizard.
/// Exposes the same download lifecycle cues as the Settings voice engine table
/// without requiring any Settings state.
/// </summary>
public sealed class OnboardingTtsEngineOptionViewModel : ObservableObject
{
    private readonly bool _hasModelManager;
    private readonly bool _hasPreviewService;
    private readonly Action<OnboardingTtsEngineOptionViewModel>? _onSelect;
    private readonly Func<OnboardingTtsEngineOptionViewModel, Task>? _onDownload;
    private readonly Action<OnboardingTtsEngineOptionViewModel>? _onCancelDownload;
    private readonly Func<OnboardingTtsEngineOptionViewModel, Task>? _onPreview;

    private TtsEngineDownloadStatus _status;
    private bool _isSelected;
    private bool _isInstalled;
    private bool _isDownloading;
    private double _downloadProgress;
    private string _downloadStatusText;
    private bool _isPreviewing;
    private string _errorText = string.Empty;

    public OnboardingTtsEngineOptionViewModel(
        TtsEngineDescriptor descriptor,
        bool isSelected = false,
        bool hasModelManager = false,
        bool hasPreviewService = false,
        Action<OnboardingTtsEngineOptionViewModel>? onSelect = null,
        Func<OnboardingTtsEngineOptionViewModel, Task>? onDownload = null,
        Action<OnboardingTtsEngineOptionViewModel>? onCancelDownload = null,
        Func<OnboardingTtsEngineOptionViewModel, Task>? onPreview = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        Descriptor = descriptor;
        _isSelected = isSelected;
        _hasModelManager = hasModelManager;
        _hasPreviewService = hasPreviewService;
        _onSelect = onSelect;
        _onDownload = onDownload;
        _onCancelDownload = onCancelDownload;
        _onPreview = onPreview;

        _isInstalled = !descriptor.RequiresDownload;
        _status = _isInstalled
            ? new TtsEngineDownloadStatus(TtsEngineDownloadState.Ready, true, 0, 0, 1.0, [])
            : new TtsEngineDownloadStatus(TtsEngineDownloadState.NotDownloaded, false, 0, 0, 0.0, []);
        _downloadProgress = _isInstalled ? 1.0 : 0.0;
        _downloadStatusText = _isInstalled
            ? "Ready (built in)"
            : $"Not downloaded ({descriptor.DownloadSizeText})";

        SelectCommand = new RelayCommand(
            () => _onSelect?.Invoke(this),
            () => !IsSelected);
        DownloadCommand = new AsyncRelayCommand(
            () => _onDownload is null ? Task.CompletedTask : _onDownload(this),
            () => CanDownload,
            OnCommandError);
        CancelDownloadCommand = new RelayCommand(
            () => _onCancelDownload?.Invoke(this),
            () => IsDownloading);
        PreviewCommand = new RelayCommand(
            () => { _ = PreviewAsync(); },
            () => CanPreview);
    }

    public TtsEngineDescriptor Descriptor { get; }

    public string Id => Descriptor.Key;

    public string DisplayName => Descriptor.DisplayName;

    public string Subtitle => Descriptor.SystemUsage.Summary;

    public bool IsDownloadable => Descriptor.RequiresDownload;

    public TtsEngineDownloadStatus Status => _status;

    public bool IsSelected => _isSelected;

    public bool IsInstalled => _isInstalled;

    public bool IsDownloading => _isDownloading;

    public double DownloadProgress => _downloadProgress;

    public string DownloadStatusText => _downloadStatusText;

    public bool CanDownload => IsDownloadable && _hasModelManager && !IsInstalled && !IsDownloading;

    public bool CanPreview => _hasPreviewService && IsInstalled && !IsDownloading;

    public bool IsPreviewing => _isPreviewing;

    public string ErrorText => _errorText;

    public RelayCommand SelectCommand { get; }

    public AsyncRelayCommand DownloadCommand { get; }

    public RelayCommand CancelDownloadCommand { get; }

    public RelayCommand PreviewCommand { get; }

    public Task PreviewAsync() => _onPreview is null ? Task.CompletedTask : _onPreview(this);

    public void UpdateSelection(bool isSelected)
    {
        if (_isSelected == isSelected)
        {
            return;
        }

        _isSelected = isSelected;
        OnPropertyChanged(nameof(IsSelected));
        SelectCommand.NotifyCanExecuteChanged();
    }

    public void ApplyStatus(TtsEngineDownloadStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        _status = status;

        _isInstalled = !IsDownloadable || status.State == TtsEngineDownloadState.Ready;
        _isDownloading = IsDownloadable && status.State == TtsEngineDownloadState.Downloading;

        if (!IsDownloadable || status.State == TtsEngineDownloadState.Ready)
        {
            _downloadProgress = 1.0;
        }
        else if (status.State == TtsEngineDownloadState.NotDownloaded)
        {
            _downloadProgress = 0.0;
        }
        else
        {
            _downloadProgress = double.IsFinite(status.ProgressFraction)
                ? Math.Clamp(status.ProgressFraction, 0.0, 1.0)
                : 0.0;
        }

        _errorText = status.State == TtsEngineDownloadState.Error
            ? (string.IsNullOrWhiteSpace(status.ErrorMessage)
                ? "Download failed. Check your connection and retry."
                : status.ErrorMessage.Trim())
            : string.Empty;
        _downloadStatusText = BuildStatusText(status);

        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(IsDownloading));
        OnPropertyChanged(nameof(DownloadProgress));
        OnPropertyChanged(nameof(DownloadStatusText));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(ErrorText));
        DownloadCommand.NotifyCanExecuteChanged();
        CancelDownloadCommand.NotifyCanExecuteChanged();
        PreviewCommand.NotifyCanExecuteChanged();
    }

    public void SetPreviewing(bool isPreviewing)
    {
        if (_isPreviewing == isPreviewing)
        {
            return;
        }

        _isPreviewing = isPreviewing;
        OnPropertyChanged(nameof(IsPreviewing));
        PreviewCommand.NotifyCanExecuteChanged();
    }

    public void SetError(string? message)
    {
        string trimmed = (message ?? string.Empty).Trim();
        if (string.Equals(_errorText, trimmed, StringComparison.Ordinal))
        {
            return;
        }

        _errorText = trimmed;
        OnPropertyChanged(nameof(ErrorText));
    }

    private string BuildStatusText(TtsEngineDownloadStatus status)
    {
        if (!IsDownloadable)
        {
            return "Ready (built in)";
        }

        switch (status.State)
        {
            case TtsEngineDownloadState.Downloading:
            {
                int percent = (int)Math.Round(_downloadProgress * 100.0, MidpointRounding.AwayFromZero);
                return $"Downloading {percent.ToString(CultureInfo.InvariantCulture)}%";
            }
            case TtsEngineDownloadState.Ready:
                return "Ready";
            case TtsEngineDownloadState.Error:
                return _errorText;
            default:
                return $"Not downloaded ({Descriptor.DownloadSizeText})";
        }
    }

    private void OnCommandError(Exception ex)
    {
        _ = ex;
        SetError("Something went wrong. Please try again.");
    }
}

/// <summary>
/// ViewModel for Step 3 (Voice) of the tester onboarding wizard. Owns the input
/// device picker, live microphone test with VAD speech detection, the three
/// <see cref="TtsEngineCatalog"/> engine rows (download, cancel, preview), the
/// Supertonic language picker, and the text-only mute toggle.
/// </summary>
public sealed class OnboardingVoiceStepViewModel : ObservableObject, IDisposable
{
    public const string WindowsDefaultDeviceLabel = "Windows default";
    public const string NoMicTestAvailableText = "Microphone test isn't available.";
    public const long DefaultPocketTtsCoreBytes = 125_459_750L;
    public const long DefaultSupertonicCoreBytes = 398_376_209L;

    private const double VoiceDetectedThreshold = 0.5f;
    private const double DefaultPreviewSpeed = 1.08;
    private const string DownloadFailedMessage = "Download failed. Check your connection and retry.";
    private const string PreviewFailedMessage = "Could not play voice preview.";

    private readonly IAudioDeviceService? _audioDevices;
    private readonly IAudioTestService? _audioTest;
    private readonly IVoicePreviewService? _voicePreview;
    private readonly Func<OnboardingVoiceApplyRequest, CancellationToken, Task>? _applySettingsAsync;
    private readonly IUiDispatcher _dispatcher;
    private readonly Dictionary<string, ITtsModelManager> _modelManagers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _defaultCoreBytes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OnboardingTtsEngineOptionViewModel> _rowsById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _downloadSessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CancellationTokenSource> _downloadCts = new(StringComparer.Ordinal);
    private readonly RelayCommand _toggleMicTestCommand;

    private AppConfig? _config;
    private bool _disposed;
    private string _selectedInputDevice = WindowsDefaultDeviceLabel;

    private int _micSession;
    private bool _isMicTesting;
    private double _micLevel;
    private bool _voiceDetected;
    private string _micStatusText = string.Empty;
    private string _micErrorText = string.Empty;

    private string _selectedEngineId = TtsEngineCatalog.Kokoro;
    private string _selectedSupertonicLanguage = TtsEngineCatalog.DefaultSupertonicLanguage;
    private bool _isTextOnlyMuted;

    private int _previewSession;
    private CancellationTokenSource? _previewCts;

    public OnboardingVoiceStepViewModel(
        IAudioDeviceService? audioDevices = null,
        IAudioTestService? audioTest = null,
        IVoicePreviewService? voicePreview = null,
        IPocketTtsModelManager? pocketModels = null,
        ISupertonicModelManager? supertonicModels = null,
        Func<OnboardingVoiceApplyRequest, CancellationToken, Task>? applySettingsAsync = null,
        IUiDispatcher? dispatcher = null)
    {
        _audioDevices = audioDevices;
        _audioTest = audioTest;
        _voicePreview = voicePreview;
        _applySettingsAsync = applySettingsAsync;
        _dispatcher = dispatcher ?? new ImmediateUiDispatcher();

        InputDevices = new ObservableCollection<string> { WindowsDefaultDeviceLabel };
        TtsEngines = new ObservableCollection<OnboardingTtsEngineOptionViewModel>();
        SupertonicLanguages = TtsEngineCatalog.SupertonicSupportedLanguages;

        ITtsModelManager? pocketAdapter = pocketModels is not null
            ? new PocketTtsModelManagerAdapter(pocketModels)
            : null;

        foreach (TtsEngineDescriptor descriptor in TtsEngineCatalog.Engines)
        {
            // Keep first-run onboarding lightweight: ZONOS3-Mini (~1.06 GB + native sidecar build)
            // is offered in Settings -> Voice & Audio rather than the initial setup wizard.
            if (TtsEngineCatalog.IsZonos(descriptor.Key))
            {
                continue;
            }
            ITtsModelManager? manager = descriptor.Key switch
            {
                TtsEngineCatalog.PocketTts => pocketAdapter,
                TtsEngineCatalog.Supertonic => supertonicModels,
                _ => null,
            };
            long defaultBytes = descriptor.Key switch
            {
                TtsEngineCatalog.PocketTts => DefaultPocketTtsCoreBytes,
                TtsEngineCatalog.Supertonic => DefaultSupertonicCoreBytes,
                _ => 0,
            };

            _defaultCoreBytes[descriptor.Key] = defaultBytes;
            if (manager is not null)
            {
                _modelManagers[descriptor.Key] = manager;
            }

            var row = new OnboardingTtsEngineOptionViewModel(
                descriptor,
                isSelected: string.Equals(descriptor.Key, _selectedEngineId, StringComparison.Ordinal),
                hasModelManager: manager is not null,
                hasPreviewService: _voicePreview is not null,
                onSelect: SelectEngine,
                onDownload: DownloadEngineAsync,
                onCancelDownload: CancelEngineDownload,
                onPreview: ToggleEnginePreviewAsync);
            TtsEngines.Add(row);
            _rowsById[descriptor.Key] = row;

            if (manager is not null)
            {
                row.ApplyStatus(ReadStatusOrDefault(descriptor.Key));
            }
        }

        _toggleMicTestCommand = new RelayCommand(ToggleMicTest);
    }

    public ObservableCollection<string> InputDevices { get; }

    public ObservableCollection<OnboardingTtsEngineOptionViewModel> TtsEngines { get; }

    public IReadOnlyList<string> SupertonicLanguages { get; }

    public RelayCommand ToggleMicTestCommand => _toggleMicTestCommand;

    public string SelectedInputDevice
    {
        get => _selectedInputDevice;
        set
        {
            string next = string.IsNullOrWhiteSpace(value) ? WindowsDefaultDeviceLabel : value.Trim();
            SetProperty(ref _selectedInputDevice, next);
        }
    }

    public string SelectedEngineId
    {
        get => _selectedEngineId;
        set
        {
            string next = TtsEngineCatalog.NormalizeKey(value);
            if (!TtsEngineCatalog.IsKnown(next))
            {
                next = TtsEngineCatalog.DefaultEngine;
            }

            if (!SetProperty(ref _selectedEngineId, next))
            {
                return;
            }

            SyncEngineSelection();
            OnPropertyChanged(nameof(IsSupertonicSelected));
            OnPropertyChanged(nameof(SummaryLabel));
        }
    }

    public bool IsSupertonicSelected => TtsEngineCatalog.IsSupertonic(_selectedEngineId);

    public string SelectedSupertonicLanguage
    {
        get => _selectedSupertonicLanguage;
        set => SetProperty(
            ref _selectedSupertonicLanguage,
            TtsEngineCatalog.NormalizeSupertonicLanguage(value));
    }

    public bool IsTextOnlyMuted
    {
        get => _isTextOnlyMuted;
        set
        {
            if (SetProperty(ref _isTextOnlyMuted, value))
            {
                OnPropertyChanged(nameof(SummaryLabel));
            }
        }
    }

    public bool IsMicTesting
    {
        get => _isMicTesting;
        private set => SetProperty(ref _isMicTesting, value);
    }

    public double MicLevel
    {
        get => _micLevel;
        private set => SetProperty(ref _micLevel, value);
    }

    public bool VoiceDetected
    {
        get => _voiceDetected;
        private set => SetProperty(ref _voiceDetected, value);
    }

    public string MicStatusText
    {
        get => _micStatusText;
        private set => SetProperty(ref _micStatusText, value);
    }

    public string MicErrorText
    {
        get => _micErrorText;
        private set => SetProperty(ref _micErrorText, value ?? string.Empty);
    }

    public string SummaryLabel => IsTextOnlyMuted
        ? "Text-only (muted)"
        : TtsEngineCatalog.DisplayName(SelectedEngineId);

    public async Task RefreshDevices(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string previous = SelectedInputDevice;
        var names = new List<string>();

        if (_audioDevices is not null)
        {
            try
            {
                DevicesResponse response = await _audioDevices.GetAsync().ConfigureAwait(true);
                if (response?.Inputs is not null)
                {
                    foreach (AudioDeviceInfo input in response.Inputs)
                    {
                        string name = (input?.Name ?? string.Empty).Trim();
                        if (name.Length == 0
                            || string.Equals(name, WindowsDefaultDeviceLabel, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
                        {
                            names.Add(name);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Refreshing onboarding input devices failed: {ex.Message}");
            }
        }

        await RunOnUiAsync(() =>
        {
            string desired = string.IsNullOrWhiteSpace(previous)
                ? WindowsDefaultDeviceLabel
                : previous.Trim();
            InputDevices.Clear();
            InputDevices.Add(WindowsDefaultDeviceLabel);
            foreach (string name in names)
            {
                InputDevices.Add(name);
            }

            string? match = InputDevices.FirstOrDefault(
                item => string.Equals(item, desired, StringComparison.OrdinalIgnoreCase));
            string next = match ?? WindowsDefaultDeviceLabel;
            if (!string.Equals(_selectedInputDevice, next, StringComparison.Ordinal))
            {
                _selectedInputDevice = next;
                OnPropertyChanged(nameof(SelectedInputDevice));
            }
        }).ConfigureAwait(true);
    }

    public void RefreshEngineStatuses()
    {
        if (_disposed)
        {
            return;
        }

        foreach (OnboardingTtsEngineOptionViewModel row in TtsEngines)
        {
            if (!_modelManagers.ContainsKey(row.Id) || row.IsDownloading)
            {
                continue;
            }

            row.ApplyStatus(ReadStatusOrDefault(row.Id));
        }
    }

    public void ToggleMicTest()
    {
        if (_disposed)
        {
            return;
        }

        if (IsMicTesting)
        {
            StopMicTestCore(force: true);
            return;
        }

        if (_audioTest is null)
        {
            MicErrorText = NoMicTestAvailableText;
            return;
        }

        StopVoicePreviewCore();

        _micSession++;
        int session = _micSession;
        MicErrorText = string.Empty;
        MicLevel = 0;
        VoiceDetected = false;
        IsMicTesting = true;
        MicStatusText = "Listening... speak normally.";

        string input = SelectedInputDevice == WindowsDefaultDeviceLabel
            ? string.Empty
            : (SelectedInputDevice ?? string.Empty).Trim();
        try
        {
            _audioTest.StartMicTest(
                input,
                level => RunOnUi(() => ApplyMicLevel(session, level)),
                error => RunOnUi(() => ApplyMicError(session, error)),
                probability => RunOnUi(() => ApplyMicSpeechProbability(session, probability)));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ApplyMicError(session, ex.Message);
        }
    }

    public void StopMicTest()
    {
        StopMicTestCore(force: true);
    }

    public void StopVoicePreview()
    {
        StopVoicePreviewCore();
    }

    public void StopActiveTests()
    {
        StopMicTestCore(force: true);
        StopVoicePreviewCore();
        CancelAllActiveDownloads();
    }

    public void LoadFromConfig(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;

        string inputDevice = (config.Audio?.InputDevice ?? string.Empty).Trim();
        SelectedInputDevice = inputDevice.Length > 0 ? inputDevice : WindowsDefaultDeviceLabel;

        SelectedEngineId = TtsEngineCatalog.NormalizeKey(config.Tts?.Engine);
        string language = TtsEngineCatalog.NormalizeSupertonicLanguage(config.Tts?.SupertonicLanguage);
        if (!string.Equals(_selectedSupertonicLanguage, language, StringComparison.Ordinal))
        {
            _selectedSupertonicLanguage = language;
            OnPropertyChanged(nameof(SelectedSupertonicLanguage));
        }

        IsTextOnlyMuted = config.Audio?.TtsMuted ?? false;
        RefreshEngineStatuses();
    }

    public async Task<bool> ApplyAsync(CancellationToken ct = default)
    {
        string? inputDevice = SelectedInputDevice == WindowsDefaultDeviceLabel
            || string.IsNullOrWhiteSpace(SelectedInputDevice)
            ? null
            : SelectedInputDevice.Trim();
        var request = new OnboardingVoiceApplyRequest(
            inputDevice,
            SelectedEngineId,
            SelectedSupertonicLanguage,
            IsTextOnlyMuted);

        if (_applySettingsAsync is null)
        {
            return true;
        }

        try
        {
            await _applySettingsAsync(request, ct).ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Applying onboarding voice settings failed: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        StopActiveTests();
        _disposed = true;
    }

    private void SelectEngine(OnboardingTtsEngineOptionViewModel row)
    {
        if (_disposed || row is null || !_rowsById.ContainsKey(row.Id))
        {
            return;
        }

        SelectedEngineId = row.Id;
    }

    private void SyncEngineSelection()
    {
        foreach (OnboardingTtsEngineOptionViewModel row in TtsEngines)
        {
            row.UpdateSelection(string.Equals(row.Id, _selectedEngineId, StringComparison.Ordinal));
        }
    }

    private void ApplyMicLevel(int session, float level)
    {
        if (_disposed || session != _micSession || !IsMicTesting)
        {
            return;
        }

        double clamped = float.IsFinite(level) ? Math.Clamp(level, 0f, 1f) : 0.0;
        MicLevel = clamped;
    }

    private void ApplyMicSpeechProbability(int session, float? probability)
    {
        if (_disposed || session != _micSession || !IsMicTesting)
        {
            return;
        }

        bool detected = probability is float value
            && float.IsFinite(value)
            && value >= VoiceDetectedThreshold;
        VoiceDetected = detected;
        MicStatusText = detected
            ? "Voice detected. Your mic is working."
            : "Listening... speak normally.";
    }

    private void ApplyMicError(int session, string error)
    {
        if (_disposed || session != _micSession || !IsMicTesting)
        {
            return;
        }

        IsMicTesting = false;
        MicLevel = 0;
        VoiceDetected = false;
        MicStatusText = string.Empty;
        MicErrorText = string.IsNullOrWhiteSpace(error) ? "Microphone test failed." : error.Trim();
    }

    private void StopMicTestCore(bool force)
    {
        bool wasActive = IsMicTesting;
        _micSession++;
        if ((wasActive || force) && _audioTest is not null)
        {
            try
            {
                _audioTest.StopMicTest();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Failed to stop onboarding mic test: {ex.Message}");
            }
        }

        IsMicTesting = false;
        MicLevel = 0;
        VoiceDetected = false;
        MicStatusText = string.Empty;
    }

    private async Task DownloadEngineAsync(OnboardingTtsEngineOptionViewModel row)
    {
        if (_disposed || row is null || !_rowsById.ContainsKey(row.Id))
        {
            return;
        }

        if (!_modelManagers.TryGetValue(row.Id, out ITtsModelManager? manager))
        {
            return;
        }

        if (row.IsDownloading || row.IsInstalled)
        {
            return;
        }

        if (_downloadCts.TryGetValue(row.Id, out CancellationTokenSource? previous))
        {
            _downloadCts.Remove(row.Id);
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            previous.Dispose();
        }

        int session = NextDownloadSession(row.Id);
        var cts = new CancellationTokenSource();
        _downloadCts[row.Id] = cts;

        long defaultBytes = _defaultCoreBytes.TryGetValue(row.Id, out long configuredBytes)
            ? configuredBytes
            : 0;
        TtsEngineDownloadStatus initial = ReadStatusOrDefault(row.Id);
        long totalBytes = initial.TotalCoreBytes > 0
            ? initial.TotalCoreBytes
            : Math.Max(0, defaultBytes);
        long downloadedBytes = Math.Clamp(initial.DownloadedBytes, 0, totalBytes);
        double fraction = double.IsFinite(initial.ProgressFraction)
            ? Math.Clamp(initial.ProgressFraction, 0.0, 1.0)
            : 0.0;
        row.ApplyStatus(new TtsEngineDownloadStatus(
            TtsEngineDownloadState.Downloading,
            false,
            downloadedBytes,
            totalBytes,
            fraction,
            initial.InstalledVoices));

        IProgress<double> progress = new CallbackProgress<double>(
            value => ReportDownloadProgress(row, session, totalBytes, value));

        try
        {
            TtsEngineDownloadStatus completed = await manager
                .EnsureCoreModelsAsync(progress, cts.Token)
                .ConfigureAwait(true);
            if (_disposed || session != CurrentDownloadSession(row.Id))
            {
                return;
            }

            row.ApplyStatus(completed ?? CreateDefaultStatus(totalBytes));
        }
        catch (OperationCanceledException)
        {
            if (_disposed || session != CurrentDownloadSession(row.Id))
            {
                return;
            }

            TtsEngineDownloadStatus refreshed = ReadStatusOrDefault(row.Id);
            if (refreshed.State == TtsEngineDownloadState.Downloading)
            {
                refreshed = refreshed with
                {
                    State = refreshed.CoreFilesPresent
                        ? TtsEngineDownloadState.Ready
                        : TtsEngineDownloadState.NotDownloaded,
                    ErrorMessage = string.Empty,
                };
            }

            row.ApplyStatus(refreshed with { ErrorMessage = string.Empty });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_disposed || session != CurrentDownloadSession(row.Id))
            {
                return;
            }

            Trace.TraceWarning($"Onboarding {row.DisplayName} download failed: {ex.Message}");
            TtsEngineDownloadStatus refreshed = ReadStatusOrDefault(row.Id);
            row.ApplyStatus(refreshed with
            {
                State = TtsEngineDownloadState.Error,
                CoreFilesPresent = false,
                ErrorMessage = DownloadFailedMessage,
            });
        }
        finally
        {
            if (_downloadCts.TryGetValue(row.Id, out CancellationTokenSource? current)
                && ReferenceEquals(current, cts))
            {
                _downloadCts.Remove(row.Id);
                cts.Dispose();
            }
        }
    }

    private void ReportDownloadProgress(
        OnboardingTtsEngineOptionViewModel row,
        int session,
        long totalBytes,
        double fraction)
    {
        void Apply()
        {
            if (_disposed || session != CurrentDownloadSession(row.Id) || !row.IsDownloading)
            {
                return;
            }

            double clamped = double.IsFinite(fraction) ? Math.Clamp(fraction, 0.0, 1.0) : 0.0;
            TtsEngineDownloadStatus current = row.Status;
            long total = current.TotalCoreBytes > 0 ? current.TotalCoreBytes : totalBytes;
            long downloadedBytes = total > 0
                ? (long)Math.Round(clamped * total, MidpointRounding.AwayFromZero)
                : 0;
            downloadedBytes = Math.Clamp(downloadedBytes, 0, Math.Max(0, total));
            row.ApplyStatus(current with
            {
                State = TtsEngineDownloadState.Downloading,
                DownloadedBytes = downloadedBytes,
                TotalCoreBytes = Math.Max(0, total),
                ProgressFraction = clamped,
                ErrorMessage = string.Empty,
            });
        }

        RunOnUi(Apply);
    }

    private void CancelEngineDownload(OnboardingTtsEngineOptionViewModel row)
    {
        CancelEngineDownloadCore(row, force: false);
    }

    private void CancelEngineDownloadCore(OnboardingTtsEngineOptionViewModel row, bool force)
    {
        if (row is null || !_rowsById.ContainsKey(row.Id))
        {
            return;
        }

        bool hadCts = _downloadCts.TryGetValue(row.Id, out CancellationTokenSource? cts);
        if (!force && !row.IsDownloading)
        {
            return;
        }

        bool wasActive = row.IsDownloading || hadCts;
        if (!force && !wasActive)
        {
            return;
        }

        if (hadCts)
        {
            _downloadCts.Remove(row.Id);
            if (cts is not null)
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                cts.Dispose();
            }
        }

        if (!wasActive)
        {
            return;
        }

        NextDownloadSession(row.Id);
        if (_modelManagers.TryGetValue(row.Id, out ITtsModelManager? manager))
        {
            try
            {
                manager.CancelActiveDownload();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Failed to cancel onboarding {row.DisplayName} download: {ex.Message}");
            }
        }

        TtsEngineDownloadStatus refreshed = ReadStatusOrDefault(row.Id);
        if (refreshed.State == TtsEngineDownloadState.Downloading)
        {
            refreshed = refreshed with
            {
                State = refreshed.CoreFilesPresent
                    ? TtsEngineDownloadState.Ready
                    : TtsEngineDownloadState.NotDownloaded,
                ErrorMessage = string.Empty,
            };
        }

        row.ApplyStatus(refreshed with { ErrorMessage = string.Empty });
    }

    private void CancelAllActiveDownloads()
    {
        foreach (OnboardingTtsEngineOptionViewModel row in TtsEngines)
        {
            bool hasPendingCts = _downloadCts.ContainsKey(row.Id);
            if (row.IsDownloading || hasPendingCts)
            {
                CancelEngineDownloadCore(row, force: true);
            }
        }
    }

    private async Task ToggleEnginePreviewAsync(OnboardingTtsEngineOptionViewModel row)
    {
        if (_disposed || row is null || !_rowsById.ContainsKey(row.Id))
        {
            return;
        }

        if (row.IsPreviewing)
        {
            StopVoicePreviewCore();
            return;
        }

        if (_voicePreview is null)
        {
            row.SetError("Voice preview isn't available.");
            return;
        }

        if (!row.IsInstalled)
        {
            row.SetError("Download this engine before previewing.");
            return;
        }

        if (row.IsDownloading)
        {
            row.SetError("Wait for the download to finish before previewing.");
            return;
        }

        StopMicTestCore(force: false);
        StopVoicePreviewCore();

        int session = ++_previewSession;
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        row.SetError(string.Empty);
        row.SetPreviewing(true);
        try
        {
            string voice = ResolvePreviewVoice(row.Id);
            if (_modelManagers.TryGetValue(row.Id, out ITtsModelManager? manager))
            {
                TtsEngineDownloadStatus status = ReadStatusOrDefault(row.Id);
                bool voiceInstalled = status.InstalledVoices.Any(
                    installed => string.Equals(installed, voice, StringComparison.OrdinalIgnoreCase));
                if (!voiceInstalled)
                {
                    await manager.EnsureVoiceAsync(voice, null, cts.Token).ConfigureAwait(true);
                    if (_disposed || session != _previewSession)
                    {
                        return;
                    }

                    row.ApplyStatus(ReadStatusOrDefault(row.Id));
                }
            }

            if (_disposed || session != _previewSession)
            {
                return;
            }

            double speed = ResolvePreviewSpeed();
            string? outputDevice = _config?.Audio?.OutputDevice;
            var request = new VoicePreviewRequest(
                VoicePreviewDefaults.SampleText,
                voice,
                speed,
                outputDevice,
                row.Id);
            VoicePreviewResult? result = await _voicePreview
                .PlayPreviewAsync(request, cts.Token)
                .ConfigureAwait(true);
            if (_disposed || session != _previewSession)
            {
                return;
            }

            row.SetPreviewing(false);
            if (result is null)
            {
                row.SetError(PreviewFailedMessage);
            }
            else if (result.Cancelled || result.Ok)
            {
                row.SetError(string.Empty);
            }
            else
            {
                row.SetError(string.IsNullOrWhiteSpace(result.Error)
                    ? PreviewFailedMessage
                    : result.Error.Trim());
            }
        }
        catch (OperationCanceledException)
        {
            if (!_disposed && session == _previewSession)
            {
                row.SetPreviewing(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_disposed && session == _previewSession)
            {
                Trace.TraceWarning($"Onboarding voice preview failed for {row.Id}: {ex.Message}");
                row.SetPreviewing(false);
                row.SetError(PreviewFailedMessage);
            }
        }
        finally
        {
            if (ReferenceEquals(_previewCts, cts))
            {
                _previewCts = null;
                cts.Dispose();
            }
        }
    }

    private void StopVoicePreviewCore()
    {
        _previewSession++;
        CancellationTokenSource? cts = _previewCts;
        _previewCts = null;
        bool hadActive = cts is not null;
        foreach (OnboardingTtsEngineOptionViewModel row in TtsEngines)
        {
            if (row.IsPreviewing)
            {
                hadActive = true;
                row.SetPreviewing(false);
            }
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            cts.Dispose();
        }

        if (hadActive && _voicePreview is not null)
        {
            try
            {
                _voicePreview.StopPreview();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Failed to stop onboarding voice preview: {ex.Message}");
            }
        }
    }

    private string ResolvePreviewVoice(string engineId)
    {
        TtsConfig? tts = _config?.Tts;
        return TtsEngineCatalog.NormalizeKey(engineId) switch
        {
            TtsEngineCatalog.Kokoro => string.IsNullOrWhiteSpace(tts?.Voice)
                ? TtsEngineCatalog.DefaultKokoroVoice
                : tts.Voice.Trim(),
            TtsEngineCatalog.PocketTts => TtsEngineCatalog.NormalizePocketVoice(tts?.PocketVoice),
            TtsEngineCatalog.Supertonic => TtsEngineCatalog.NormalizeSupertonicVoice(tts?.SupertonicVoice),
            _ => TtsEngineCatalog.DefaultKokoroVoice,
        };
    }

    private double ResolvePreviewSpeed()
    {
        double speed = _config?.Tts?.Speed ?? DefaultPreviewSpeed;
        if (!double.IsFinite(speed) || speed <= 0)
        {
            speed = DefaultPreviewSpeed;
        }

        return Math.Clamp(speed, VoicePreviewDefaults.MinSpeed, VoicePreviewDefaults.MaxSpeed);
    }

    private int NextDownloadSession(string engineKey)
    {
        int next = (_downloadSessions.TryGetValue(engineKey, out int current) ? current : 0) + 1;
        _downloadSessions[engineKey] = next;
        return next;
    }

    private int CurrentDownloadSession(string engineKey) =>
        _downloadSessions.TryGetValue(engineKey, out int current) ? current : 0;

    private TtsEngineDownloadStatus ReadStatusOrDefault(string engineKey)
    {
        long defaultBytes = _defaultCoreBytes.TryGetValue(engineKey, out long configuredBytes)
            ? configuredBytes
            : 0;
        if (_modelManagers.TryGetValue(engineKey, out ITtsModelManager? manager))
        {
            try
            {
                TtsEngineDownloadStatus? status = manager.GetStatus();
                if (status is not null)
                {
                    return status;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Could not read onboarding model status for {engineKey}: {ex.Message}");
            }
        }

        return CreateDefaultStatus(defaultBytes);
    }

    private void RunOnUi(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
            return;
        }

        _dispatcher.BeginInvoke(action);
    }

    private Task RunOnUiAsync(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return _dispatcher.InvokeAsync(action);
    }

    private static TtsEngineDownloadStatus CreateDefaultStatus(long defaultCoreBytes) =>
        new(
            TtsEngineDownloadState.NotDownloaded,
            false,
            0,
            Math.Max(0, defaultCoreBytes),
            0.0,
            []);

    private sealed class PocketTtsModelManagerAdapter(IPocketTtsModelManager inner) : ITtsModelManager
    {
        public string EngineKey => TtsEngineCatalog.PocketTts;

        public TtsEngineDownloadStatus GetStatus() => Convert(inner.GetStatus());

        public async Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            PocketTtsModelStatus status = await inner
                .EnsureCoreModelsAsync(progress, ct)
                .ConfigureAwait(false);
            return Convert(status);
        }

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default) =>
            inner.EnsureVoiceAsync(voiceId, progress, ct);

        public void CancelActiveDownload() => inner.CancelActiveDownload();

        private static TtsEngineDownloadStatus Convert(PocketTtsModelStatus? status)
        {
            if (status is null)
            {
                return CreateDefaultStatus(DefaultPocketTtsCoreBytes);
            }

            TtsEngineDownloadState state = status.State switch
            {
                PocketTtsDownloadState.Downloading => TtsEngineDownloadState.Downloading,
                PocketTtsDownloadState.Ready => TtsEngineDownloadState.Ready,
                PocketTtsDownloadState.Error => TtsEngineDownloadState.Error,
                _ => TtsEngineDownloadState.NotDownloaded,
            };
            return new TtsEngineDownloadStatus(
                state,
                status.CoreFilesPresent,
                status.DownloadedBytes,
                status.TotalCoreBytes,
                status.ProgressFraction,
                status.InstalledVoices,
                status.ErrorMessage);
        }
    }

    private sealed class CallbackProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
