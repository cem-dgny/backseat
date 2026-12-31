using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows.Media;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Themes;
using Backseat.App.Views.Diagnostics;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Diagnostics;
using Backseat.Core.Hotkeys;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Packs;
using Backseat.Core.Packs.Runtime;
using Backseat.Core.Poe2.Trade;
using Backseat.Core.Security;
using Backseat.Core.Updates;
using Backseat.Windows.Audio;
using Backseat.Windows.Input;

namespace Backseat.App.ViewModels;

public enum SettingsSection
{
    Overview,
    AiAndModel,
    Soul,
    VoiceAndAudio,
    Hotkeys,
    GamesAndProfiles,
    SystemAndHealth,
}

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

public sealed class DeviceOption
{
    public DeviceOption(string value, string label)
    {
        Value = value;
        Label = label;
    }

    public string Value { get; }

    public string Label { get; }

    public override string ToString() => Label;
}

public sealed record SettingOption(string Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record ScreenResolutionOption(int MaxWidth, string Label, string Guidance)
{
    public override string ToString() => Label;
}

public sealed class ThemeOptionViewModel : ObservableObject
{
    private bool _isSelected;

    public ThemeOptionViewModel(
        ThemeDescriptor descriptor,
        bool isSelected,
        Action<string> onSelect)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(onSelect);
        Key = descriptor.Key;
        Label = descriptor.Label;
        Subtitle = descriptor.Subtitle;
        CanvasHex = descriptor.CanvasHex;
        SurfaceHex = descriptor.SurfaceHex;
        AccentHex = descriptor.AccentHex;
        CanvasBrush = CreateFrozenBrush(descriptor.CanvasHex);
        SurfaceBrush = CreateFrozenBrush(descriptor.SurfaceHex);
        AccentBrush = CreateFrozenBrush(descriptor.AccentHex);
        _isSelected = isSelected;
        SelectCommand = new RelayCommand(() => onSelect(Key));
    }

    public string Key { get; }

    public string Label { get; }

    public string Subtitle { get; }

    public string CanvasHex { get; }

    public string SurfaceHex { get; }

    public string AccentHex { get; }

    public SolidColorBrush CanvasBrush { get; }

    public SolidColorBrush SurfaceBrush { get; }

    public SolidColorBrush AccentBrush { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public ICommand SelectCommand { get; }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex)!;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// Backing ViewModel for the Settings view. Loads configuration and audio
/// devices lazily, tracks a cloned draft, builds minimal typed ConfigPatch
/// diffs, and keeps live Client.txt and engine status regions in sync without
/// touching user-edited draft text.
/// </summary>
public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    internal const string DefaultDeviceSentinel = "__default__";

    private static readonly SettingOption[] RecordingModeOptionList =
    [
        new("hold", "Hold to talk"),
        new("tap_silence", "Tap to talk"),
        new("open_mic", "Hands-free (open mic)"),
    ];

    private const double TtsSpeedSliderDefaultMinimum = 0.8;
    private const double TtsSpeedSliderDefaultMaximum = 1.5;

    private static readonly SettingOption[] SilenceDetectorOptionList =
    [
        new("vad", "Silero VAD (ignores keyboard noise)"),
        new("rms", "RMS volume threshold"),
    ];

    private static readonly SettingOption[] ComputeDeviceOptionList =
    [
        new("cuda", "NVIDIA CUDA (GPU)"),
        new("cpu", "CPU"),
    ];

    private static readonly SettingOption[] ControllerDeviceOptionList =
    [
        new("auto", "Auto (active controller)"),
        new("slot:0", "Controller 1"),
        new("slot:1", "Controller 2"),
        new("slot:2", "Controller 3"),
        new("slot:3", "Controller 4"),
    ];

    private static readonly SettingOption[] ControllerGlyphStyleOptionList =
    [
        new("auto", "Auto"),
        new("xbox", "Xbox"),
        new("playstation", "PlayStation"),
        new("nintendo", "Nintendo"),
    ];

    private static readonly SettingOption[] ControllerActivationModeOptionList =
    [
        new("chord", "Instant chord (40 ms debounce)"),
        new("long_press", "Long-press hold"),
    ];

    private static readonly SettingOption[] ControllerVoiceTriggerModeOptionList =
    [
        new("tap", "Tap to talk (recommended)"),
        new("hold", "Hold to talk (back paddles / single button)"),
    ];

    private const string ControllerStatusDisconnectedText =
        "No controller detected. Connect a pad to record or use bindings.";

    private sealed record HotkeyDefinition(string Field, string Label, string Description);

    private static readonly HotkeyDefinition[] HotkeyDefinitions =
    [
        new("conversation", "Talk", "Hands-free voice talk; staged clipboard items attach automatically"),
        new("ptt_vision", "Talk + Screenshot", "Hold to talk with your screen; staged clipboard items attach too"),
        new("ptt_clipboard", "Voice + Clipboard", "Optional live clipboard grab. F8 Talk and F9 Talk + Screenshot already attach staged items."),
        new("stop_speaking", "Stop speaking", "Cancel active voice playback"),
        new("toggle_mic_mute", "Pause open mic", "Temporarily pause hands-free listening for Discord or friends"),
        new("ptt_voice_only", "Voice only", "Optional hold-to-talk with no attachments"),
        new("snap_vision", "Stage screenshot", "Capture one for your next question"),
        new("snap_clipboard", "Stage copied item", "Attach copied text for your next question"),
        new("save_gear", "Save hovered gear", "Save the copied PoE2 item to Gear Locker"),
        new("switch_profile", "Switch profile", "Cycle the active game profile"),
        new("reset_memory", "Clear chat", "Clear current chat history and start fresh context"),
        new("compact_session", "Compact chat", "Optional hotkey to compact chat"),
    ];

    private const string VadReadyStatusText = "Silero VAD ready";
    private const string VadDownloadingStatusText = "Downloading Silero VAD...";
    private const string VadUnavailableStatusText = "Silero VAD unavailable (RMS fallback)";
    private const string VadDefaultFailureText = "Silero VAD could not be loaded; using RMS fallback.";

    private static readonly Regex FieldPathRegex = new(
        @"(?i)\b(hotkeys|audio|screen|llm|memory|poe2|stt|tts|ui)\.([a-z0-9_]+)\b",
        RegexOptions.Compiled);

    private static readonly TimeSpan VadRegexTimeout = TimeSpan.FromMilliseconds(250);
    private const string VadSpanTail = @"[^\r\n]*";

    private static readonly Regex VadFileUriRegex = new(
        @"(?i)\bfile://" + VadSpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private static readonly Regex VadUrlRegex = new(
        @"(?i)\bhttps?://" + VadSpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private static readonly Regex VadDrivePathRegex = new(
        @"(?i)(?<![A-Za-z0-9])[A-Z]:[\\/]" + VadSpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private static readonly Regex VadUncPathRegex = new(
        @"(?i)[\\/]{2}" + VadSpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private static readonly Regex VadPosixHomePathRegex = new(
        @"(?i)(?<![A-Za-z0-9_])/(?:Users|home)/" + VadSpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private static readonly Regex VadTildeHomePathRegex = new(
        @"(?i)(?<![A-Za-z0-9_])~[/\\]" + VadSpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private static readonly Regex VadAuthorizationHeaderRegex = new(
        @"(?i)\bAuthorization\s*:\s*[^\r\n]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private static readonly Regex VadGoogleApiKeyHeaderRegex = new(
        @"(?i)\bx-goog-api-key\s*[:=]\s*" + VadSpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private static readonly Regex VadBearerTokenRegex = new(
        @"(?i)\bBearer\s+" + VadSpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private static readonly Regex VadSkKeyRegex = new(
        @"\bsk-[A-Za-z0-9._-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private static readonly Regex VadGeminiKeyRegex = new(
        @"AIza[A-Za-z0-9_-]*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private static readonly Regex VadSensitiveAssignmentRegex = new(
        @"(?i)\b(?:api[_-]?key|access[_-]?token|secret|password)\s*[:=]\s*" + VadSpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private static readonly Regex VadWhitespaceRegex = new(
        @"\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        VadRegexTimeout);

    private readonly IUiDispatcher _dispatcher;
    private readonly ToastService _toasts;
    private readonly IConfigService _config;
    private readonly IAudioDeviceService _audioDevices;
    private readonly IAudioTestService? _audioTest;
    private readonly IHotkeyDiagnosticsLauncher? _hotkeyDiagnostics;
    private readonly IVoicePreviewService? _voicePreview;
    private readonly IVoiceCatalog? _voiceCatalog;
    private readonly IPocketTtsModelManager? _pocketTtsModelManager;
    private readonly ISupertonicModelManager? _supertonicModelManager;
    private readonly IZonosModelManager? _zonosModelManager;
    private readonly Action<string>? _copyToClipboard;
    private readonly IVoiceActivityDetector? _vad;
    private readonly IOrchestrator? _orchestrator;
    private readonly ICliProviderDetector? _providerDetector;
    private readonly ILlmModelDiscoveryService? _modelDiscovery;
    private readonly IControllerHotkeyService? _controllerHotkeys;
    private readonly ICodexRuntimeManager? _codexRuntime;
    private readonly ISecretStore? _secretStore;
    private readonly Func<string, string, CancellationToken, Task<HttpConnectionTestResult>>? _testHttpApiConnectionAsync;
    private readonly Action? _openOnboardingWizard;
    private readonly Action? _openFullOnboarding;
    private readonly Action _restartAction;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private IReadOnlyList<VoiceOption>? _voiceCatalogCache;
    private Dictionary<string, ProviderAvailability>? _availabilityByProvider;
    private readonly Dictionary<string, LlmModelDiscoverySnapshot> _httpDiscoveredSnapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _verifiedApiKeyScopes = new(StringComparer.OrdinalIgnoreCase);

    private bool _codexIsInstalled;
    private bool _codexIsSignedIn;
    private bool _codexIsBusy;
    private string _codexStatusText = string.Empty;
    private string _codexAuthSummaryText = string.Empty;
    private bool _codexUpdateAvailable;
    private string _codexUpdateBadgeText = string.Empty;
    private string _codexErrorText = string.Empty;
    private bool _codexDeviceCodeActive;
    private string _codexDeviceVerificationUrl = string.Empty;
    private string _codexDeviceCode = string.Empty;
    private string _codexDeviceCodeStatusText = string.Empty;
    private bool _codexDeviceCodeCopied;
    private CancellationTokenSource? _codexAuthCts;
    private int _codexAuthVersion;
    private int _codexStatusVersion;

    private const string CodexDeviceCodeRequestingText = "Requesting a one-time sign-in code...";
    private const string CodexDeviceCodeReadyText = "Open the link below, enter this code, then return to Backseat.";
    private const string FriendlyLocalBaseUrlMessage =
        "Use a loopback URL like http://localhost:11434/v1, http://127.0.0.1:11434/v1, or http://[::1]:11434/v1.";
    private const string FriendlyRemoteApiBaseUrlMessage =
        "Use an https:// URL or a localhost http:// URL.";

    private bool _isTestingApiKey;
    private string _apiKeyStatusText = "Not saved";
    private bool _apiKeyStatusIsError;
    private bool _apiKeyStatusIsVerified;

    private static readonly IReadOnlyList<VoiceOption> PocketVoiceOptionList =
        Array.AsReadOnly(
            TtsEngineCatalog.PocketVoices
                .Select(static voice => new VoiceOption(voice.Id, voice.Label))
                .ToArray());

    private static readonly IReadOnlyList<VoiceOption> SupertonicVoiceOptionList =
        Array.AsReadOnly(
            TtsEngineCatalog.SupertonicVoices
                .Select(static voice => new VoiceOption(voice.Id, voice.Label))
                .ToArray());

    private static readonly IReadOnlyList<VoiceOption> ZonosVoiceOptionList =
        Array.AsReadOnly(
            TtsEngineCatalog.ZonosVoices
                .Select(static voice => new VoiceOption(voice.Id, voice.Label))
                .ToArray());

    private static readonly SettingOption[] DefaultSupertonicStepOptionList =
    [
        new("5", "Fast (5 steps, default)"),
        new("8", "Balanced (8 steps)"),
        new("10", "High quality (10 steps)"),
    ];

    private static readonly SettingOption[] DefaultZonosIdleUnloadOptionList =
    [
        new("2", "2 min"),
        new("5", "5 min (default)"),
        new("10", "10 min"),
        new("15", "15 min"),
    ];

    private const long DefaultPocketTtsCoreBytes = 125_459_750L;
    private const long DefaultSupertonicCoreBytes = 398_376_209L;
    private const long DefaultZonosCoreBytes = 1_115_922_128L;

    private static readonly string[] RestartOnlySettingKeys =
    [
        "poe2.enabled",
        "poe2.client_log_path",
        "stt.device",
        "tts.device",
    ];

    private SettingsSection _activeSection = SettingsSection.Overview;
    private string _lastSoulProfileKey = "poe2";
    private bool _hasSavedThisSession;
    private bool _justResetToDefaults;

    private CancellationTokenSource? _debounceCts;
    private Task? _activeSaveTask;
    private TimeSpan _autoSaveDebounceDelay = TimeSpan.FromMilliseconds(400);
    private int _saveGeneration;
    private bool _debouncePending;
    private bool _isAdoptingConfig;
    private bool _notifySaveSuccess;
    private bool _pendingHotkeyAutoSave;

    private DevicesResponse? _devices;
    private Task? _loadTask;
    private bool _loaded;
    private bool _isRefreshingModels;
    private int _modelRefreshVersion;
    private int _apiKeyTestVersion;
    private string? _modelRefreshError;
    private LlmModelDiscoverySnapshot? _modelDiscoverySnapshot;
    private string _modelDiscoverySnapshotScopeKey = string.Empty;
    private string _selectedLocalPreset = LlmModelCatalog.LocalPresetOllama;
    private bool _localEndpointRefreshPendingAfterSave;

    private bool _isLoading = true;
    private bool _isSaving;
    private string _loadError = string.Empty;
    private string _saveError = string.Empty;
    private IReadOnlyList<string> _restartRequired = [];
    private bool _hasRunningRestartBaseline;
    private string _runningSttDevice = string.Empty;
    private string _runningTtsDevice = string.Empty;
    private bool _runningPoe2Enabled;
    private string _runningClientLogPath = string.Empty;
    private bool _isDirty;
    private bool _canSave;
    private bool _hasValidationErrors;

    private string _maxTurnsText = string.Empty;
    private string _idleResetSecondsText = string.Empty;
    private string _compactAtTurnsText = string.Empty;
    private string _compactIdleSecondsText = string.Empty;
    private string _ttsSpeedText = string.Empty;
    private string _silenceStopMsText = string.Empty;
    private string _silenceThresholdRmsText = string.Empty;
    private string _minSpeechMsText = string.Empty;
    private string _noSpeechTimeoutMsText = string.Empty;
    private string _vadThresholdText = string.Empty;
    private double _chimesVolumePercent;
    private double _ttsVolumePercent = 100.0;

    private string? _maxTurnsParseError;
    private string? _idleResetParseError;
    private string? _compactAtParseError;
    private string? _compactIdleParseError;
    private string? _ttsSpeedParseError;
    private string? _silenceStopParseError;
    private string? _silenceThresholdParseError;
    private string? _minSpeechParseError;
    private string? _noSpeechTimeoutParseError;
    private string? _vadThresholdParseError;

    private string? _serverMaxTurnsError;
    private string? _serverIdleResetError;
    private string? _serverCompactAtError;
    private string? _serverCompactIdleError;
    private string? _serverTtsSpeedError;
    private string? _serverRecordingModeError;
    private string? _serverSilenceDetectorError;
    private string? _serverVadThresholdError;
    private string? _serverSilenceStopError;
    private string? _serverSilenceThresholdError;
    private string? _serverMinSpeechError;
    private string? _serverNoSpeechError;
    private string? _serverSpeakTypedRepliesError;
    private string? _serverMinimizeToTrayError;
    private string? _serverCloseToTrayError;
    private string? _serverTtsMutedError;
    private string? _serverTtsEngineError;
    private string? _serverTtsVoiceError;
    private string? _serverPocketTtsVoiceError;
    private string? _serverSupertonicVoiceError;
    private string? _serverSupertonicStepsError;
    private string? _serverZonosVoiceError;
    private string? _serverZonosIdleUnloadError;
    private string? _serverSttDeviceError;
    private string? _serverTtsDeviceError;
    private string? _serverModelError;
    private string? _serverEffortError;
    private string? _serverScreenMaxWidthError;
    private string? _serverApiBaseUrlError;
    private string? _apiBaseUrlParseError;
    private string? _serverTradeLeagueError;
    private string? _tradeLeagueParseError;

    private string? _maxTurnsError;
    private string? _idleResetError;
    private string? _compactAtError;
    private string? _compactIdleError;
    private string? _ttsSpeedError;
    private string? _recordingModeError;
    private string? _silenceDetectorError;
    private string? _vadThresholdError;
    private string? _silenceStopMsError;
    private string? _silenceThresholdRmsError;
    private string? _minSpeechMsError;
    private string? _noSpeechTimeoutMsError;
    private string? _speakTypedRepliesError;
    private string? _minimizeToTrayError;
    private string? _closeToTrayError;
    private string? _muteVoiceRepliesError;
    private string? _ttsEngineError;
    private string? _ttsVoiceError;
    private string? _supertonicStepsError;
    private string? _zonosIdleUnloadError;
    private string? _sttDeviceError;
    private string? _ttsDeviceError;
    private string? _modelError;
    private string? _effortError;
    private string? _screenMaxWidthError;
    private string? _apiBaseUrlError;
    private string? _tradeLeagueError;

    private bool _isMicTesting;
    private int _micTestSession;
    private double _micTestLevel;
    private string _micTestLevelText = "--";
    private float? _micTestSpeechProbability;
    private string? _audioTestError;
    private bool _isPlayingTestChime;
    private bool _isTestingVoice;
    private string _voicePreviewStatus = string.Empty;
    private string? _voicePreviewError;
    private int _voicePreviewSession;
    private CancellationTokenSource? _voicePreviewCts;
    private bool _isCompactVoiceEngineTable;
    private readonly Dictionary<string, DownloadableEngineState> _downloadableEngines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TtsEngineRowViewModel> _ttsEngineRowsByKey = new(StringComparer.Ordinal);
    private readonly ObservableCollection<SettingOption> _supertonicStepOptions = [];
    private readonly ObservableCollection<SettingOption> _zonosIdleUnloadOptions = [];
    private bool _zonosBuildCommandCopied;
    private int _zonosVoiceEnsureSession;
    private CancellationTokenSource? _zonosVoiceEnsureCts;
    private readonly List<ThemeOptionViewModel> _themeOptions = [];
    private readonly CancellationTokenSource _vadWarmupCts = new();
    private bool _disposed;
    private readonly bool _ownsSoul;
    private int _disposeState;
    private bool _lastTtsReady;
    private string _lastTtsEngineKey = string.Empty;
    private string _lastTtsWarmupError = string.Empty;
    private bool _refreshingVoiceOptions;
    private bool _isSettingScreenMaxWidth;
    private volatile bool _vadWarmupInFlight;
    private volatile bool _vadRetryInFlight;
    private readonly object _vadRetryGate = new();
    private CancellationTokenSource? _vadRetryCts;
    private string? _localVadError;
    private long _vadStatusGeneration;
    private bool _lastVadReady;
    private bool _lastVadDownloading;
    private string? _lastVadError;

    private readonly ObservableCollection<SettingOption> _modelPresetOptions = [];
    private ConfigView? _draft;
    private ConfigView? _baseline;
    private KeybindRecorderViewModel _recorder = null!;
    private readonly ControllerRecorderViewModel _controllerRecorder;
    private readonly ControllerBindFieldViewModel _controllerConversationBind;
    private readonly ControllerBindFieldViewModel _controllerPttVisionBind;
    private readonly ControllerBindFieldViewModel _controllerStopSpeakingBind;
    private readonly ControllerBindFieldViewModel _controllerToggleMuteBind;
    private readonly ControllerBindFieldViewModel _controllerPttClipboardBind;
    private readonly ControllerBindFieldViewModel _controllerPttVoiceOnlyBind;
    private readonly ControllerBindFieldViewModel _controllerSnapVisionBind;
    private readonly ControllerBindFieldViewModel[] _controllerBindFields;
    private readonly RelayCommand _applySafeControllerPresetCommand;
    private readonly RelayCommand _testControllerCommand;
    private HotkeyDiagnosticsWindow? _controllerDiagnosticsWindow;
    private bool _hasConnectedController;
    private string _controllerStatusText = ControllerStatusDisconnectedText;
    private AsyncRelayCommand? _playTestChimeCommand;
    private RelayCommand? _testHotkeysCommand;
    private RelayCommand? _toggleVoiceTestCommand;
    private RelayCommand? _selectKokoroEngineCommand;
    private RelayCommand? _selectPocketTtsEngineCommand;
    private RelayCommand? _selectSupertonicEngineCommand;
    private RelayCommand? _selectZonosEngineCommand;
    private AsyncRelayCommand? _downloadPocketTtsCommand;
    private RelayCommand? _cancelPocketTtsDownloadCommand;
    private AsyncRelayCommand? _downloadSupertonicCommand;
    private RelayCommand? _cancelSupertonicDownloadCommand;
    private AsyncRelayCommand? _downloadZonosCommand;
    private RelayCommand? _cancelZonosDownloadCommand;
    private RelayCommand? _copyZonosBuildCommandCommand;
    private readonly RelayCommand _requestClearChatCommand;
    private readonly RelayCommand _cancelClearChatCommand;
    private readonly RelayCommand _confirmClearChatCommand;
    private readonly AsyncRelayCommand _resetAiAndModelCommand;
    private readonly AsyncRelayCommand _resetVoiceAndAudioCommand;
    private readonly AsyncRelayCommand _resetHotkeysCommand;
    private readonly AsyncRelayCommand _resetGamesAndProfilesCommand;
    private readonly AsyncRelayCommand _resetSystemAndHealthCommand;
    private readonly RelayCommand<object> _openSectionCommand;
    private readonly RelayCommand _backToOverviewCommand;
    private ICommand? _compactNowCommand;
    private ICommand? _clearChatCommand;
    private bool _isConfirmingClearChat;
    private AsyncRelayCommand? _codexSignInOrOutCommand;
    private AsyncRelayCommand? _codexUseDeviceCodeCommand;
    private RelayCommand? _codexCancelAuthCommand;
    private RelayCommand? _codexCopyDeviceCodeCommand;
    private RelayCommand? _codexOpenDeviceVerificationUrlCommand;
    private AsyncRelayCommand? _checkCodexUpdateCommand;
    private RelayCommand? _clearApiKeyCommand;
    private AsyncRelayCommand? _testApiKeyCommand;
    private RelayCommand? _openApiKeyUrlCommand;
    private RelayCommand? _openOnboardingWizardCommand;
    private RelayCommand? _openFullOnboardingCommand;
    private readonly Action<Uri> _openExternalUri;
    private readonly FeedbackLinkOptions _feedbackLinks;
    private readonly IInstallModeDetector? _installModeDetector;
    private readonly IAppUpdateService? _updateService;
    private readonly RelayCommand _copyFeedbackDebugInfoCommand;
    private readonly RelayCommand _openFeedbackGitHubCommand;
    private readonly RelayCommand _openFeedbackWebFormCommand;
    private readonly RelayCommand _openFeedbackDiscordCommand;
    private bool _feedbackStatusIsError;
    private string _feedbackStatusText = string.Empty;
    private bool _isFeedbackPreviewOpen;
    private string _feedbackDebugInfoPreview = string.Empty;

    private ClientLogState? _clientLog;
    private EngineStatus? _engine;

    public SettingsViewModel(
        IUiDispatcher dispatcher,
        ToastService toasts,
        IConfigService config,
        IAudioDeviceService audioDevices,
        IAudioTestService? audioTest = null,
        IHotkeyDiagnosticsLauncher? hotkeyDiagnostics = null,
        IVoicePreviewService? voicePreview = null,
        IVoiceCatalog? voiceCatalog = null,
        IVoiceActivityDetector? vad = null,
        IProfileManager? profileManager = null,
        ICliProviderDetector? providerDetector = null,
        ILlmModelDiscoveryService? modelDiscovery = null,
        Action? restartAction = null,
        TimeSpan? autoSaveDebounceDelay = null,
        SoulStore? soulStore = null,
        SoulMemoryViewModel? soulViewModel = null,
        IPocketTtsModelManager? pocketTtsModelManager = null,
        TrustedResourceLinksStore? resourceLinksStore = null,
        IControllerHotkeyService? controllerHotkeys = null,
        ISupertonicModelManager? supertonicModelManager = null,
        ICodexRuntimeManager? codexRuntime = null,
        ISecretStore? secretStore = null,
        Func<string, string, CancellationToken, Task<HttpConnectionTestResult>>? testHttpApiConnectionAsync = null,
        Action? openOnboardingWizard = null,
        Action? openFullOnboarding = null,
        IGamePackStore? gamePackStore = null,
        GamePackImporter? gamePackImporter = null,
        GamePackRuntimeCoordinator? gamePackRuntime = null,
        Action? onPackRuntimeChanged = null,
        IAppUpdateService? updateService = null,
        Action? requestAppShutdown = null,
        Action<Uri>? openExternalUri = null,
        IClock? clock = null,
        IZonosModelManager? zonosModelManager = null,
        Action<string>? copyToClipboard = null,
        FeedbackLinkOptions? feedbackLinks = null,
        IInstallModeDetector? installModeDetector = null,
        IOrchestrator? orchestrator = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(audioDevices);

        _dispatcher = dispatcher;
        _toasts = toasts;
        _config = config;
        _audioDevices = audioDevices;
        _audioTest = audioTest;
        _hotkeyDiagnostics = hotkeyDiagnostics;
        _voicePreview = voicePreview;
        _voiceCatalog = voiceCatalog;
        _pocketTtsModelManager = pocketTtsModelManager;
        _supertonicModelManager = supertonicModelManager;
        _zonosModelManager = zonosModelManager;
        _copyToClipboard = copyToClipboard;
        _openExternalUri = openExternalUri ?? DefaultFeedbackOpenExternalUri;
        _feedbackLinks = feedbackLinks ?? FeedbackLinkOptions.Default;
        _installModeDetector = installModeDetector;
        _updateService = updateService;
        _vad = vad;
        _orchestrator = orchestrator;
        _providerDetector = providerDetector;
        _modelDiscovery = modelDiscovery;
        _controllerHotkeys = controllerHotkeys;
        _codexRuntime = codexRuntime;
        _secretStore = secretStore;
        _testHttpApiConnectionAsync = testHttpApiConnectionAsync;
        _openOnboardingWizard = openOnboardingWizard;
        _openFullOnboarding = openFullOnboarding;
        _restartAction = restartAction ?? AppRestartHelper.Restart;
        if (autoSaveDebounceDelay is TimeSpan debounce && debounce >= TimeSpan.Zero)
        {
            _autoSaveDebounceDelay = debounce;
        }

        _lastVadReady = vad?.IsReady == true;
        InitializeTtsEngineRows();
        SyncSupertonicStepOptions();
        SyncZonosIdleUnloadOptions();
        InitializeThemeOptions(config.Config.Ui.Theme);

        Profiles = new ProfileManagerViewModel(
            profileManager,
            dispatcher,
            toasts,
            resourceLinksStore: resourceLinksStore,
            packStore: gamePackStore,
            packImporter: gamePackImporter,
            packRuntime: gamePackRuntime,
            onPackRuntimeChanged: onPackRuntimeChanged);
        Profiles.SetActiveProfile(config.Config.ActiveProfileKey);
        Profiles.Profiles.CollectionChanged += OnProfilesCollectionChanged;

        _ownsSoul = soulViewModel is null;
        Soul = soulViewModel ?? new SoulMemoryViewModel(
            memory: null,
            getProfileKey: () => _config.Config.ActiveProfileKey,
            soulStore: soulStore,
            getProfileDisplayName: () =>
            {
                string activeKey = _config.Config.ActiveProfileKey;
                return _config.Config.Profiles.TryGetValue(activeKey, out GameProfile? profile)
                    ? profile.DisplayName
                    : activeKey;
            });
        _lastSoulProfileKey = _config.Config.ActiveProfileKey;
        Soul.PropertyChanged += OnSoulPropertyChanged;
        SoulEditor = new SettingsSoulEditorViewModel(Soul, () => ActiveSection = SettingsSection.Overview);

        Updates = new UpdateViewModel(
            updateService,
            dispatcher,
            toasts,
            requestAppShutdown: requestAppShutdown,
            openExternalUri: openExternalUri,
            clock: clock);
        Updates.PropertyChanged += OnUpdatePropertyChanged;

        _openSectionCommand = new RelayCommand<object>(OpenSectionParameter);
        _backToOverviewCommand = new RelayCommand(
            () => ActiveSection = SettingsSection.Overview,
            () => !IsOverview);
        _copyFeedbackDebugInfoCommand = new RelayCommand(CopyFeedbackDebugInfo);
        _openFeedbackGitHubCommand = new RelayCommand(
            () => OpenFeedbackLink(_feedbackLinks.GitHubNewIssueUrl, "GitHub Issues"),
            () => FeedbackLinks.TryParseExternalHttpsUri(_feedbackLinks.GitHubNewIssueUrl, out _));
        _openFeedbackWebFormCommand = new RelayCommand(
            () => OpenFeedbackLink(_feedbackLinks.WebFormUrl, "web feedback form"),
            () => HasWebFormUrl);
        _openFeedbackDiscordCommand = new RelayCommand(
            () => OpenFeedbackLink(_feedbackLinks.DiscordInviteUrl, "Discord invite"),
            () => HasDiscordInviteUrl);

        foreach (HotkeyDefinition definition in HotkeyDefinitions)
        {
            HotkeyRows.Add(new KeybindFieldViewModel(
                definition.Field,
                definition.Label,
                definition.Description,
                StartCapture,
                row => ClearHotkey(row.Field)));
        }

        CoreHotkeyRows =
        [
            .. HotkeyRows.Where(row => row.Field is "conversation" or "ptt_vision" or "stop_speaking"),
        ];
        MoreHotkeyRows =
        [
            .. HotkeyRows.Where(row => row.Field is not ("conversation" or "ptt_vision" or "stop_speaking")),
        ];

        _recorder = new KeybindRecorderViewModel(HotkeyRows, TryCommitHotkey, UpdateComputedState);
        _controllerRecorder = new ControllerRecorderViewModel(
            controllerService: _controllerHotkeys,
            onBindingCommitted: OnControllerBindingCommitted,
            validateDuplicate: ValidateControllerBindingDuplicate,
            dispatcher: _dispatcher);
        _controllerRecorder.PropertyChanged += OnControllerRecorderPropertyChanged;

        _controllerConversationBind = _controllerRecorder.CreateField(
            "conversation",
            "Conversation mode",
            "Toggle hands-free voice chat (recommended)",
            isVoiceAction: true);
        _controllerPttVisionBind = _controllerRecorder.CreateField(
            "ptt_vision",
            "Talk + Screenshot",
            "Ask by voice with a screenshot of your screen",
            isVoiceAction: true);
        _controllerStopSpeakingBind = _controllerRecorder.CreateField(
            "stop_speaking",
            "Stop speaking",
            "Cancel active voice playback",
            isVoiceAction: false);
        _controllerToggleMuteBind = _controllerRecorder.CreateField(
            "toggle_mute",
            "Mute / unmute voice",
            "Silence or re-enable spoken replies",
            isVoiceAction: false);
        _controllerPttClipboardBind = _controllerRecorder.CreateField(
            "ptt_clipboard",
            "Voice + Clipboard",
            "Optional live clipboard grab",
            isVoiceAction: true);
        _controllerPttVoiceOnlyBind = _controllerRecorder.CreateField(
            "ptt_voice_only",
            "Voice only",
            "Voice question with no screenshot or clipboard",
            isVoiceAction: true);
        _controllerSnapVisionBind = _controllerRecorder.CreateField(
            "snap_vision",
            "Stage screenshot",
            "Capture one for your next question",
            isVoiceAction: false);
        _controllerBindFields =
        [
            _controllerConversationBind,
            _controllerPttVisionBind,
            _controllerStopSpeakingBind,
            _controllerToggleMuteBind,
            _controllerPttClipboardBind,
            _controllerPttVoiceOnlyBind,
            _controllerSnapVisionBind,
        ];

        if (_controllerHotkeys is not null)
        {
            ApplyControllerStatusSnapshot(_controllerHotkeys.CurrentStatus, raiseNotifications: false);
            _controllerHotkeys.StatusChanged += OnControllerStatusChanged;
        }

        _applySafeControllerPresetCommand = new RelayCommand(
            ApplySafeControllerPreset,
            () => Draft is not null);
        _testControllerCommand = new RelayCommand(
            OpenControllerDiagnostics,
            () => Draft is not null && (_controllerHotkeys is not null || _hotkeyDiagnostics is not null));

        SaveCommand = new AsyncRelayCommand(SaveInternalAsync, () => CanSave, OnCommandError);
        RetryCommand = new AsyncRelayCommand(LoadAsync, () => !IsLoading, OnCommandError);
        RetrySaveCommand = new AsyncRelayCommand(RetrySaveAsync, () => CanRetrySave, OnCommandError);
        RetryVadWarmupCommand = new AsyncRelayCommand(
            RetryVadWarmupAsync,
            () => CanRetryVadWarmup,
            OnCommandError);
        RevertCommand = new RelayCommand(RevertToPersisted, () => CanRevert);
        RestartAppCommand = new AsyncRelayCommand(RestartAppAsync, () => Draft is not null && !IsLoading);
        ToggleMicTestCommand = new RelayCommand(ToggleMicTest);
        _playTestChimeCommand = new AsyncRelayCommand(
            PlayTestChimeAsync,
            () => _audioTest is not null && Draft is not null && !IsPlayingTestChime);
        _testHotkeysCommand = new RelayCommand(
            () => _hotkeyDiagnostics?.Show(),
            () => _hotkeyDiagnostics is not null && Draft is not null);
        _toggleVoiceTestCommand = new RelayCommand(
            () => _ = ToggleVoicePreviewAsync(),
            () => IsTestingVoice || CanTestVoice);
        _selectKokoroEngineCommand = new RelayCommand(
            () => TtsEngine = TtsEngineCatalog.Kokoro,
            () => Draft is not null && !IsKokoroTtsSelected);
        _selectPocketTtsEngineCommand = new RelayCommand(
            () => TtsEngine = TtsEngineCatalog.PocketTts,
            () => Draft is not null && !IsPocketTtsSelected);
        _selectSupertonicEngineCommand = new RelayCommand(
            () => TtsEngine = TtsEngineCatalog.Supertonic,
            () => Draft is not null && !IsSupertonicSelected);
        _selectZonosEngineCommand = new RelayCommand(
            () => TtsEngine = TtsEngineCatalog.Zonos,
            () => Draft is not null && !IsZonosSelected);
        _downloadPocketTtsCommand = _ttsEngineRowsByKey[TtsEngineCatalog.PocketTts].DownloadCommand;
        _cancelPocketTtsDownloadCommand = new RelayCommand(
            () => CancelEngineDownload(TtsEngineCatalog.PocketTts),
            () => CanCancelPocketTtsDownload);
        _downloadSupertonicCommand = _ttsEngineRowsByKey[TtsEngineCatalog.Supertonic].DownloadCommand;
        _cancelSupertonicDownloadCommand = new RelayCommand(
            () => CancelEngineDownload(TtsEngineCatalog.Supertonic),
            () => CanCancelSupertonicDownload);
        _downloadZonosCommand = _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].DownloadCommand;
        _cancelZonosDownloadCommand = new RelayCommand(
            () => CancelEngineDownload(TtsEngineCatalog.Zonos),
            () => CanCancelZonosDownload);
        _copyZonosBuildCommandCommand = new RelayCommand(CopyZonosBuildCommand);
        _requestClearChatCommand = new RelayCommand(
            () => IsConfirmingClearChat = true,
            () => ClearChatCommand is not null);
        _cancelClearChatCommand = new RelayCommand(() => IsConfirmingClearChat = false);
        _confirmClearChatCommand = new RelayCommand(
            ConfirmClearChat,
            () => ClearChatCommand is not null);
        _resetAiAndModelCommand = new AsyncRelayCommand(
            () => ResetSectionAsync(ConfigDefaultsCatalog.BuildAiAndModelResetPatch, cancelRecorders: false),
            () => CanResetAiAndModel,
            OnCommandError);
        _resetVoiceAndAudioCommand = new AsyncRelayCommand(
            () => ResetSectionAsync(ConfigDefaultsCatalog.BuildVoiceAndAudioResetPatch, cancelRecorders: false),
            () => CanResetVoiceAndAudio,
            OnCommandError);
        _resetHotkeysCommand = new AsyncRelayCommand(
            () => ResetSectionAsync(ConfigDefaultsCatalog.BuildHotkeysResetPatch, cancelRecorders: true),
            () => CanResetHotkeys,
            OnCommandError);
        _resetGamesAndProfilesCommand = new AsyncRelayCommand(
            () => ResetSectionAsync(ConfigDefaultsCatalog.BuildGamesAndProfilesResetPatch, cancelRecorders: false),
            () => CanResetGamesAndProfiles,
            OnCommandError);
        _resetSystemAndHealthCommand = new AsyncRelayCommand(
            () => ResetSectionAsync(ConfigDefaultsCatalog.BuildSystemAndHealthResetPatch, cancelRecorders: false),
            () => CanResetSystemAndHealth,
            OnCommandError);
        RefreshModelsCommand = new AsyncRelayCommand(
            () => RefreshModelsAsync(forceRefresh: true),
            () => _modelDiscovery is not null && (IsCliProvider || IsLocalProvider));
        _codexSignInOrOutCommand = new AsyncRelayCommand(
            () => CodexSignInOrOutAsync(),
            () => _codexRuntime is not null && !_codexIsBusy);
        _codexUseDeviceCodeCommand = new AsyncRelayCommand(
            () => CodexUseDeviceCodeAsync(),
            () => _codexRuntime is not null && !_codexIsBusy);
        _codexCancelAuthCommand = new RelayCommand(
            CancelPendingCodexAuth,
            () => _codexIsBusy);
        _codexCopyDeviceCodeCommand = new RelayCommand(
            CopyCodexDeviceCode,
            () => !string.IsNullOrWhiteSpace(_codexDeviceCode));
        _codexOpenDeviceVerificationUrlCommand = new RelayCommand(
            OpenCodexDeviceVerificationUrl,
            () => !string.IsNullOrWhiteSpace(_codexDeviceVerificationUrl));
        _checkCodexUpdateCommand = new AsyncRelayCommand(
            () => CheckCodexUpdateAsync(),
            () => _codexRuntime is not null && !_codexIsBusy);
        _clearApiKeyCommand = new RelayCommand(
            ClearApiKey,
            () => (IsHttpApiProvider || IsLocalProvider) && _secretStore is not null && HasSavedApiKey);
        _testApiKeyCommand = new AsyncRelayCommand(
            () => TestApiKeyConnectionAsync(rawApiKey: null),
            () => CanTestApiKey);
        _openApiKeyUrlCommand = new RelayCommand(
            OpenSelectedApiKeyUrl,
            () => IsHttpApiProvider && !string.IsNullOrWhiteSpace(ApiKeyGetKeyUrl));
        _openOnboardingWizardCommand = new RelayCommand(
            () => _openOnboardingWizard?.Invoke(),
            () => _openOnboardingWizard is not null);
        _openFullOnboardingCommand = new RelayCommand(
            () => _openFullOnboarding?.Invoke(),
            () => _openFullOnboarding is not null);
        if (_modelDiscovery is not null)
        {
            _modelDiscovery.ModelsChanged += OnModelsChanged;
        }

        SyncScreenResolutionOptions();
        UpdateComputedState();
    }

    public KeybindRecorderViewModel Recorder => _recorder;

    public ControllerRecorderViewModel ControllerRecorder => _controllerRecorder;

    public ControllerBindFieldViewModel ControllerConversationBind => _controllerConversationBind;

    public ControllerBindFieldViewModel ControllerPttVisionBind => _controllerPttVisionBind;

    public ControllerBindFieldViewModel ControllerStopSpeakingBind => _controllerStopSpeakingBind;

    public ControllerBindFieldViewModel ControllerToggleMuteBind => _controllerToggleMuteBind;

    public ControllerBindFieldViewModel ControllerPttClipboardBind => _controllerPttClipboardBind;

    public ControllerBindFieldViewModel ControllerPttVoiceOnlyBind => _controllerPttVoiceOnlyBind;

    public ControllerBindFieldViewModel ControllerSnapVisionBind => _controllerSnapVisionBind;

    public IReadOnlyList<SettingOption> ControllerDeviceOptions => ControllerDeviceOptionList;

    public IReadOnlyList<SettingOption> ControllerGlyphStyleOptions => ControllerGlyphStyleOptionList;

    public IReadOnlyList<SettingOption> ControllerActivationModeOptions => ControllerActivationModeOptionList;

    public IReadOnlyList<SettingOption> ControllerVoiceTriggerModeOptions => ControllerVoiceTriggerModeOptionList;

    public bool ControllerEnabled
    {
        get => Draft?.ControllerHotkeys.Enabled ?? false;
        set
        {
            if (Draft is null || Draft.ControllerHotkeys.Enabled == value)
            {
                return;
            }

            if (!value && ControllerRecorder.IsRecording)
            {
                ControllerRecorder.CancelRecording();
            }

            Draft.ControllerHotkeys.Enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HotkeysSummaryText));
            OnPropertyChanged(nameof(HasAnyControllerBinding));
            RequestAutoSave(immediate: true);
            UpdateComputedState();
        }
    }

    public string ControllerDeviceMode
    {
        get => NormalizeControllerDeviceMode(Draft?.ControllerHotkeys.DeviceMode);
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = NormalizeControllerDeviceMode(value);
            if (string.Equals(NormalizeControllerDeviceMode(Draft.ControllerHotkeys.DeviceMode), next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.ControllerHotkeys.DeviceMode = next;
            ControllerRecorder.DeviceMode = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ControllerDeviceOptionValue));
            RequestAutoSave(immediate: true);
            UpdateComputedState();
        }
    }

    public int ControllerDeviceSlot
    {
        get => Math.Clamp(Draft?.ControllerHotkeys.DeviceSlot ?? 0, 0, 3);
        set
        {
            if (Draft is null)
            {
                return;
            }

            int next = Math.Clamp(value, 0, 3);
            if (Draft.ControllerHotkeys.DeviceSlot == next)
            {
                return;
            }

            Draft.ControllerHotkeys.DeviceSlot = next;
            ControllerRecorder.DeviceSlot = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ControllerDeviceOptionValue));
            RequestAutoSave(immediate: true);
            UpdateComputedState();
        }
    }

    public string ControllerDeviceOptionValue
    {
        get => string.Equals(ControllerDeviceMode, "slot", StringComparison.Ordinal)
            ? $"slot:{ControllerDeviceSlot.ToString(CultureInfo.InvariantCulture)}"
            : "auto";
        set
        {
            if (Draft is null)
            {
                return;
            }

            string raw = (value ?? string.Empty).Trim().ToLowerInvariant();
            string nextMode = "auto";
            int nextSlot = Draft.ControllerHotkeys.DeviceSlot;
            if (raw.StartsWith("slot:", StringComparison.Ordinal)
                && int.TryParse(raw.AsSpan(5), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                nextMode = "slot";
                nextSlot = Math.Clamp(parsed, 0, 3);
            }

            bool modeChanged = !string.Equals(
                NormalizeControllerDeviceMode(Draft.ControllerHotkeys.DeviceMode),
                nextMode,
                StringComparison.Ordinal);
            bool slotChanged = Draft.ControllerHotkeys.DeviceSlot != nextSlot;
            if (!modeChanged && !slotChanged)
            {
                return;
            }

            Draft.ControllerHotkeys.DeviceMode = nextMode;
            Draft.ControllerHotkeys.DeviceSlot = nextSlot;
            ControllerRecorder.DeviceMode = nextMode;
            ControllerRecorder.DeviceSlot = nextSlot;
            if (modeChanged)
            {
                OnPropertyChanged(nameof(ControllerDeviceMode));
            }

            if (slotChanged)
            {
                OnPropertyChanged(nameof(ControllerDeviceSlot));
            }

            OnPropertyChanged();
            RequestAutoSave(immediate: true);
            UpdateComputedState();
        }
    }

    public string ControllerGlyphStyle
    {
        get => NormalizeControllerGlyphStyle(Draft?.ControllerHotkeys.GlyphStyle);
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = NormalizeControllerGlyphStyle(value);
            if (string.Equals(NormalizeControllerGlyphStyle(Draft.ControllerHotkeys.GlyphStyle), next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.ControllerHotkeys.GlyphStyle = next;
            ControllerRecorder.GlyphStyle = next;
            OnPropertyChanged();
            RequestAutoSave(immediate: true);
            UpdateComputedState();
        }
    }

    public string ControllerActivationMode
    {
        get => NormalizeControllerActivationMode(Draft?.ControllerHotkeys.ActivationMode);
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = NormalizeControllerActivationMode(value);
            if (string.Equals(NormalizeControllerActivationMode(Draft.ControllerHotkeys.ActivationMode), next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.ControllerHotkeys.ActivationMode = next;
            ControllerRecorder.ActivationMode = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsControllerLongPress));
            RequestAutoSave(immediate: true);
            UpdateComputedState();
        }
    }

    public bool IsControllerLongPress =>
        string.Equals(ControllerActivationMode, "long_press", StringComparison.Ordinal);

    public int ControllerHoldThresholdMs
    {
        get => Math.Clamp(Draft?.ControllerHotkeys.HoldThresholdMs ?? 400, 250, 800);
        set
        {
            if (Draft is null)
            {
                return;
            }

            int next = Math.Clamp(value, 250, 800);
            if (Draft.ControllerHotkeys.HoldThresholdMs == next)
            {
                return;
            }

            Draft.ControllerHotkeys.HoldThresholdMs = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ControllerHoldThresholdLabel));
            RequestAutoSave(immediate: false);
            UpdateComputedState();
        }
    }

    public string ControllerHoldThresholdLabel =>
        $"{ControllerHoldThresholdMs.ToString(CultureInfo.InvariantCulture)} ms";

    public string ControllerVoiceTriggerMode
    {
        get => NormalizeControllerVoiceTriggerMode(Draft?.ControllerHotkeys.VoiceTriggerMode);
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = NormalizeControllerVoiceTriggerMode(value);
            if (string.Equals(NormalizeControllerVoiceTriggerMode(Draft.ControllerHotkeys.VoiceTriggerMode), next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.ControllerHotkeys.VoiceTriggerMode = next;
            ControllerRecorder.VoiceTriggerMode = next;
            OnPropertyChanged();
            RequestAutoSave(immediate: true);
            UpdateComputedState();
        }
    }

    public bool HasConnectedController => _hasConnectedController;

    public UiState ControllerStatusDotState =>
        _hasConnectedController ? UiState.Ready : UiState.Starting;

    public string ControllerStatusText => _controllerStatusText;

    public bool HasAnyControllerBinding =>
        Draft is not null
        && (!string.IsNullOrWhiteSpace(Draft.ControllerHotkeys.Conversation)
            || !string.IsNullOrWhiteSpace(Draft.ControllerHotkeys.PttVision)
            || !string.IsNullOrWhiteSpace(Draft.ControllerHotkeys.PttClipboard)
            || !string.IsNullOrWhiteSpace(Draft.ControllerHotkeys.PttVoiceOnly)
            || !string.IsNullOrWhiteSpace(Draft.ControllerHotkeys.StopSpeaking)
            || !string.IsNullOrWhiteSpace(Draft.ControllerHotkeys.ToggleMute)
            || !string.IsNullOrWhiteSpace(Draft.ControllerHotkeys.SnapVision));

    public ICommand ApplySafeControllerPresetCommand => _applySafeControllerPresetCommand;

    public ICommand TestControllerCommand => _testControllerCommand;

    public ProfileManagerViewModel Profiles { get; }

    public SoulMemoryViewModel Soul { get; }

    public SettingsSoulEditorViewModel SoulEditor { get; }

    public UpdateViewModel Updates { get; }

    public bool HasWebFormUrl =>
        FeedbackLinks.TryParseExternalHttpsUri(_feedbackLinks.WebFormUrl, out _);

    public bool HasDiscordInviteUrl =>
        FeedbackLinks.TryParseExternalHttpsUri(_feedbackLinks.DiscordInviteUrl, out _);

    public string FeedbackDebugInfoPreview
    {
        get => _feedbackDebugInfoPreview;
        private set
        {
            if (SetProperty(ref _feedbackDebugInfoPreview, value))
            {
                OnPropertyChanged(nameof(HasFeedbackDebugInfoPreview));
            }
        }
    }

    public bool HasFeedbackDebugInfoPreview => _feedbackDebugInfoPreview.Length > 0;

    public bool IsFeedbackPreviewOpen
    {
        get => _isFeedbackPreviewOpen;
        set
        {
            if (SetProperty(ref _isFeedbackPreviewOpen, value))
            {
                OnPropertyChanged(nameof(FeedbackPreviewToggleLabel));
                if (value)
                {
                    RefreshFeedbackPreview();
                }
            }
        }
    }

    public string FeedbackPreviewToggleLabel =>
        _isFeedbackPreviewOpen ? "Hide debug info" : "Preview debug info";

    public string FeedbackStatusText
    {
        get => _feedbackStatusText;
        private set
        {
            if (SetProperty(ref _feedbackStatusText, value))
            {
                OnPropertyChanged(nameof(HasFeedbackStatus));
            }
        }
    }

    public bool HasFeedbackStatus => _feedbackStatusText.Length > 0;

    public bool FeedbackStatusIsError
    {
        get => _feedbackStatusIsError;
        private set => SetProperty(ref _feedbackStatusIsError, value);
    }

    public ICommand CopyFeedbackDebugInfoCommand => _copyFeedbackDebugInfoCommand;

    public ICommand OpenFeedbackGitHubCommand => _openFeedbackGitHubCommand;

    public ICommand OpenFeedbackWebFormCommand => _openFeedbackWebFormCommand;

    public ICommand OpenFeedbackDiscordCommand => _openFeedbackDiscordCommand;

    public SettingsSection ActiveSection
    {
        get => _activeSection;
        set
        {
            if (_activeSection == value)
            {
                return;
            }

            if (Recorder.IsRecording)
            {
                Recorder.Cancel();
            }

            if (ControllerRecorder.IsRecording)
            {
                ControllerRecorder.CancelRecording();
            }

            if (IsConfirmingClearChat)
            {
                IsConfirmingClearChat = false;
            }

            if (_activeSection == SettingsSection.Soul && Soul.IsConfirmingResetSoul)
            {
                Soul.CancelResetSoulCommand.Execute(null);
            }

            if (_activeSection == SettingsSection.Soul && Soul.IsConfirmingResetGlobalSoul)
            {
                Soul.CancelResetGlobalSoulCommand.Execute(null);
            }

            if (_activeSection == SettingsSection.Soul && Soul.IsConfirmingResetGameCoaching)
            {
                Soul.CancelResetGameCoachingCommand.Execute(null);
            }

            if (_activeSection == SettingsSection.VoiceAndAudio)
            {
                StopMicTest();
                StopVoicePreview();
                if (_zonosBuildCommandCopied)
                {
                    _zonosBuildCommandCopied = false;
                    OnPropertyChanged(nameof(ZonosCopyBuildCommandLabel));
                }
            }

            _activeSection = value;
            if (_activeSection == SettingsSection.VoiceAndAudio)
            {
                NotifyVadStatusIfChanged(force: true);
            }

            if (_activeSection == SettingsSection.Soul)
            {
                Soul.RefreshActiveProfile();
                Soul.OpenSoulCommand.Execute(null);
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(IsOverview));
            OnPropertyChanged(nameof(IsSubPage));
            OnPropertyChanged(nameof(ActiveSectionTitle));
            OnPropertyChanged(nameof(IsAiAndModelSection));
            OnPropertyChanged(nameof(IsSoulSection));
            OnPropertyChanged(nameof(IsVoiceAndAudioSection));
            OnPropertyChanged(nameof(IsHotkeysSection));
            OnPropertyChanged(nameof(IsGamesAndProfilesSection));
            OnPropertyChanged(nameof(SaveStatusText));
            OnPropertyChanged(nameof(IsSystemAndHealthSection));
            _backToOverviewCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsOverview => _activeSection == SettingsSection.Overview;

    public bool IsSubPage => _activeSection != SettingsSection.Overview;

    public string ActiveSectionTitle => _activeSection switch
    {
        SettingsSection.AiAndModel => "AI & Model",
        SettingsSection.Soul => "Soul",
        SettingsSection.VoiceAndAudio => "Voice & Audio",
        SettingsSection.Hotkeys => "Hotkeys",
        SettingsSection.GamesAndProfiles => "Games & Profiles",
        SettingsSection.SystemAndHealth => "System & Health",
        _ => "Settings",
    };

    public bool IsAiAndModelSection => _activeSection == SettingsSection.AiAndModel;

    public bool IsSoulSection => _activeSection == SettingsSection.Soul;

    public bool IsVoiceAndAudioSection => _activeSection == SettingsSection.VoiceAndAudio;

    public bool IsHotkeysSection => _activeSection == SettingsSection.Hotkeys;

    public bool IsGamesAndProfilesSection => _activeSection == SettingsSection.GamesAndProfiles;

    public bool IsSystemAndHealthSection => _activeSection == SettingsSection.SystemAndHealth;

    public ICommand OpenSectionCommand => _openSectionCommand;

    public ICommand BackToOverviewCommand => _backToOverviewCommand;

    public void OpenSection(SettingsSection section)
    {
        ActiveSection = section;
    }

    private void OpenSectionParameter(object? parameter)
    {
        switch (parameter)
        {
            case SettingsSection section:
                OpenSection(section);
                break;
            case string text when Enum.TryParse(text, ignoreCase: true, out SettingsSection parsed):
                OpenSection(parsed);
                break;
        }
    }

    public string AiModelSummaryText => $"{ShortProviderLabel(Provider)} \u00B7 {ModelDisplayText}";

    public string SoulSummaryText => Soul.SoulStyleSummaryText;

    public string VoiceAudioSummaryText
    {
        get
        {
            string mic = string.IsNullOrWhiteSpace(InputDevice) ? "Default mic" : InputDevice.Trim();
            if (IsPocketTtsSelected)
            {
                return $"{mic} \u00B7 Pocket TTS ({PocketTtsVoice}) \u00B7 CPU";
            }

            if (IsSupertonicSelected)
            {
                return $"{mic} \u00B7 Supertonic 3 ({SupertonicVoice}) \u00B7 CPU";
            }

            if (IsZonosSelected)
            {
                string computeLabel = ZonosUseGpu ? "CUDA" : "CPU";
                return $"{mic} \u00B7 ZONOS3-Mini ({ZonosVoice}) \u00B7 {computeLabel}";
            }

            string voice = string.IsNullOrWhiteSpace(TtsVoice) ? TtsEngineCatalog.DefaultKokoroVoice : TtsVoice.Trim();
            string sttDev = FormatDeviceShort(SttDevice);
            string ttsDev = FormatDeviceShort(TtsDevice);
            string compute = string.Equals(sttDev, ttsDev, StringComparison.Ordinal)
                ? sttDev
                : $"{sttDev}/{ttsDev}";
            return $"{mic} \u00B7 {voice} \u00B7 {compute}";
        }
    }

    public string HotkeysSummaryText
    {
        get
        {
            if (Draft is null)
            {
                return "F8 \u00B7 F9";
            }

            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(Draft.Hotkeys.Conversation))
            {
                parts.Add(Draft.Hotkeys.Conversation.Trim());
            }

            if (!string.IsNullOrWhiteSpace(Draft.Hotkeys.PttVision))
            {
                parts.Add(Draft.Hotkeys.PttVision.Trim());
            }

            if (!string.IsNullOrWhiteSpace(Draft.Hotkeys.PttClipboard))
            {
                parts.Add(Draft.Hotkeys.PttClipboard.Trim());
            }

            string summary = parts.Count > 0 ? string.Join(" \u00B7 ", parts) : "Not configured";
            return ControllerEnabled ? $"{summary} \u00B7 Controller on" : summary;
        }
    }

    public string GamesProfilesSummaryText
    {
        get
        {
            var parts = new List<string>(2);
            if (Profiles.IsAvailable)
            {
                int count = Profiles.Profiles.Count;
                parts.Add(count == 1 ? "1 profile" : $"{count.ToString(CultureInfo.InvariantCulture)} profiles");
            }

            string poe2Status = !Poe2Enabled
                ? "PoE2 Off"
                : ClientLog?.Connected == true
                    ? "PoE2 Connected"
                    : "PoE2 Not connected";
            parts.Add(poe2Status);
            return string.Join(" \u00B7 ", parts);
        }
    }

    public string SystemHealthOverviewText
    {
        get
        {
            string baseText;
            EngineStatus? engine = Engine;
            if (engine is null)
            {
                baseText = "Loading...";
            }
            else if (engine.SttReady && engine.TtsReady && engine.LlmReady)
            {
                string device = (engine.Device ?? string.Empty).Trim();
                string deviceLabel = device.Length == 0
                    ? FormatDeviceShort(SttDevice)
                    : device.ToUpperInvariant();
                baseText = $"All ready \u00B7 {deviceLabel}";
            }
            else
            {
                baseText = "Attention needed";
            }

            return Updates.IsUpdateAvailable
                ? $"{baseText} \u00B7 Update available"
                : baseText;
        }
    }

    private void OnUpdatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || string.Equals(e.PropertyName, nameof(UpdateViewModel.IsUpdateAvailable), StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(SystemHealthOverviewText));
        }
    }

    private void OnProfilesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(GamesProfilesSummaryText));
    }

    private void OnSoulPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(SoulMemoryViewModel.IsSoulDirty)
                or nameof(SoulMemoryViewModel.SoulStatusText)
                or nameof(SoulMemoryViewModel.SoulStyleSummaryText))
        {
            OnPropertyChanged(nameof(SoulSummaryText));
        }
    }

    public event EventHandler? ProfilesSectionRequested;

    public bool HasPendingProfilesScroll { get; private set; }

    public void ClearPendingProfilesScroll()
    {
        HasPendingProfilesScroll = false;
    }

    public void RequestProfilesSection()
    {
        ActiveSection = SettingsSection.GamesAndProfiles;
        HasPendingProfilesScroll = true;
        _ = EnsureLoadedAsync();
        ProfilesSectionRequested?.Invoke(this, EventArgs.Empty);
    }

    private void StartCapture(KeybindFieldViewModel row)
    {
        _recorder.BeginCapture(row);
    }

    public ObservableCollection<KeybindFieldViewModel> HotkeyRows { get; } = [];

    public IReadOnlyList<KeybindFieldViewModel> CoreHotkeyRows { get; }

    public IReadOnlyList<KeybindFieldViewModel> MoreHotkeyRows { get; }

    public string MoreHotkeysSummaryText =>
        $"{MoreHotkeyRows.Count} more: Voice + Clipboard, Pause open mic, Voice only, Stage, Save gear, Profile, Clear chat, Compact";

    public ObservableCollection<DeviceOption> InputDeviceOptions { get; } = [];

    public ObservableCollection<DeviceOption> OutputDeviceOptions { get; } = [];

    public ObservableCollection<VoiceOption> VoiceOptions { get; } = [];

    public ObservableCollection<ScreenResolutionOption> ScreenResolutionOptions { get; } = [];

    public IReadOnlyList<SettingOption> ProviderOptions => LlmModelCatalog.ProviderOptions;

    public string Provider
    {
        get => Draft?.Llm.Provider ?? LlmProviderCatalog.DefaultProviderKey;
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = LlmProviderCatalog.NormalizeKey(value);
            if (!LlmProviderCatalog.IsKnown(next))
            {
                next = LlmProviderCatalog.DefaultProviderKey;
            }

            string current = LlmProviderCatalog.NormalizeKey(Draft.Llm.Provider);
            if (string.Equals(current, next, StringComparison.Ordinal))
            {
                return;
            }

            bool targetLocal = string.Equals(next, LlmProviderCatalog.Local, StringComparison.Ordinal);
            bool leavingLocal = string.Equals(current, LlmProviderCatalog.Local, StringComparison.Ordinal)
                && !targetLocal;
            ResetModelDiscoveryForScopeChange();
            if (targetLocal)
            {
                string currentBase = (Draft.Llm.ApiBaseUrl ?? string.Empty).Trim();
                if (currentBase.Length == 0 || !LlmModelCatalog.IsLocalLoopbackBaseUrl(currentBase))
                {
                    Draft.Llm.ApiBaseUrl = LlmProviderCatalog.LocalDefaultBaseEndpoint;
                }

                SyncSelectedLocalPreset(Draft.Llm.ApiBaseUrl);
                _localEndpointRefreshPendingAfterSave = true;
            }
            else if (leavingLocal)
            {
                string currentBase = (Draft.Llm.ApiBaseUrl ?? string.Empty).Trim();
                if (LlmModelCatalog.IsLocalLoopbackBaseUrl(currentBase))
                {
                    Draft.Llm.ApiBaseUrl = string.Empty;
                }

                _localEndpointRefreshPendingAfterSave = false;
            }
            else
            {
                _localEndpointRefreshPendingAfterSave = false;
            }

            string previousModel = Draft.Llm.Model;
            Draft.Llm.Provider = next;
            if (string.Equals(current, LlmProviderCatalog.Codex, StringComparison.Ordinal)
                && !string.Equals(next, LlmProviderCatalog.Codex, StringComparison.Ordinal))
            {
                CancelPendingCodexAuth();
            }

            string resolvedModel = LlmProviderCatalog.ResolveModelAfterProviderSwitch(
                current,
                next,
                previousModel,
                keepCustomModel: true);
            if (targetLocal && !leavingLocal)
            {
                // Never leak a remote custom model ID into the Local model box.
                resolvedModel = string.Empty;
            }

            Draft.Llm.Model = resolvedModel;
            Draft.Llm.Effort = LlmProviderCatalog.ResolveEffortAfterModelSwitch(
                next,
                resolvedModel,
                Draft.Llm.Effort);
            ResolveAndStoreModelDiscoverySnapshot(next);
            SyncModelPresetOptions();
            RefreshApiKeyStatusForCurrentProvider();

            OnPropertyChanged();
            OnPropertyChanged(nameof(ModelPresetOptions));
            OnPropertyChanged(nameof(ModelPresets));
            OnPropertyChanged(nameof(DefaultModelPlaceholder));
            OnPropertyChanged(nameof(Model));
            OnPropertyChanged(nameof(SelectedModelPreset));
            OnPropertyChanged(nameof(SelectedModelPresetOption));
            OnPropertyChanged(nameof(ModelDisplayText));
            OnPropertyChanged(nameof(IsModelDefaultPlaceholder));
            OnPropertyChanged(nameof(Effort));
            OnPropertyChanged(nameof(IsEffortEditable));
            OnPropertyChanged(nameof(SelectedProviderStatusText));
            OnPropertyChanged(nameof(SelectedProviderInstalled));
            OnPropertyChanged(nameof(HasSelectedProviderStatus));
            NotifyModelDiscoveryUi();
            OnPropertyChanged(nameof(AiModelSummaryText));
            OnPropertyChanged(nameof(EngineLlmProviderLabel));
            NotifyAiProviderModeChanged();
            _serverModelError = null;
            _serverEffortError = null;
            _serverApiBaseUrlError = null;
            _apiBaseUrlParseError = null;
            ClearApiKeyInputRequested?.Invoke(this, EventArgs.Empty);
            RefreshErrors();
            RequestAutoSave(immediate: true);
            if (IsCliProvider)
            {
                StartModelDiscoveryRefresh(forceRefresh: false);
            }

            if (IsCodexProvider && _codexRuntime is not null && !_codexIsBusy)
            {
                _ = RefreshCodexStatusAsync();
            }

            RefreshFeedbackPreviewIfOpen();
        }
    }

    public event EventHandler? ClearApiKeyInputRequested;

    public bool IsHttpApiProvider => LlmProviderCatalog.IsHttpApiProvider(Provider);

    public bool IsLocalProvider => LlmProviderCatalog.IsLocalProvider(Provider);

    public bool IsCliProvider => LlmProviderCatalog.IsCliProvider(Provider);

    public bool IsCodexProvider =>
        string.Equals(NormalizedProvider(), LlmProviderCatalog.Codex, StringComparison.Ordinal);

    public bool IsGeminiProvider =>
        string.Equals(NormalizedProvider(), LlmProviderCatalog.Gemini, StringComparison.Ordinal);

    public bool IsOpenAiCompatibleProvider =>
        NormalizedProvider() is LlmProviderCatalog.OpenAi
            or LlmProviderCatalog.OpenRouter
            or LlmProviderCatalog.Local;

    public bool ShowCodexSection => IsCodexProvider;

    public bool HasCodexRuntime => _codexRuntime is not null;

    public bool ShowHttpApiKeySection => IsHttpApiProvider || IsLocalProvider;

    public bool ShowGeminiSearchGrounding => IsGeminiProvider;

    public bool ShowApiBaseUrl => IsOpenAiCompatibleProvider;

    public bool ShowRemoteApiBaseUrlRow => ShowApiBaseUrl && !IsLocalProvider;

    public bool ShowLocalServerSection => IsLocalProvider;

    public IReadOnlyList<LocalServerPresetOption> LocalServerPresets => LlmModelCatalog.LocalServerPresets;

    public string SelectedLocalPreset
    {
        get => _selectedLocalPreset;
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = (value ?? string.Empty).Trim();
            LocalServerPresetOption? preset = LlmModelCatalog.FindLocalServerPreset(next);
            if (preset is null)
            {
                return;
            }

            if (string.Equals(preset.Key, LlmModelCatalog.LocalPresetCustom, StringComparison.Ordinal))
            {
                SetSelectedLocalPreset(preset.Key);
                return;
            }

            string target = preset.BaseUrl;
            bool urlChanged = !string.Equals(
                LlmModelCatalog.ResolveLocalServerPresetKey(Draft.Llm.ApiBaseUrl),
                preset.Key,
                StringComparison.Ordinal)
                || !string.Equals(
                    (Draft.Llm.ApiBaseUrl ?? string.Empty).Trim().TrimEnd('/'),
                    target,
                    StringComparison.OrdinalIgnoreCase);
            if (urlChanged)
            {
                ApplyLocalPresetUrl(target);
            }
            else
            {
                SetSelectedLocalPreset(preset.Key);
                if (!TryValidateLocalEndpoint(Draft.Llm.ApiBaseUrl, out _, out string validationError))
                {
                    _localEndpointRefreshPendingAfterSave = false;
                    SetModelDiscoverySnapshot(null, string.Empty);
                    _modelRefreshError = validationError;
                    IsRefreshingModels = false;
                    ApplyModelCatalogUpdate();
                    return;
                }

                if (IsLocalDraftEndpointSaved())
                {
                    _localEndpointRefreshPendingAfterSave = false;
                    StartModelDiscoveryRefresh(forceRefresh: true);
                }
                else
                {
                    _localEndpointRefreshPendingAfterSave = true;
                    RequestAutoSave(immediate: true);
                }
            }
        }
    }

    public bool HasRunOnboardingWizard => _openOnboardingWizard is not null;

    public bool CanRunOnboarding => _openOnboardingWizard is not null;

    public bool CanRunFullOnboarding => _openFullOnboarding is not null;

    public string ProviderRowDescription => IsLocalProvider
        ? "Local server on this PC. No key needed for Ollama or LM Studio; add one only if your server requires a token."
        : IsHttpApiProvider
            ? "Direct API connection using your own key. Keys stay in Windows Credential Manager."
            : "Subscription CLI backend. No API key needed. Switches live without restart.";

    public string ModelRowDescription => IsLocalProvider
        ? "Models come from your local server. Click Detect models to load them."
        : IsHttpApiProvider
            ? "Uses your API key directly. Click Test connection to load live models."
            : "Runs through your subscription CLI. No API key needed.";

    public string EffortRowDescription => IsLocalProvider
        ? "Optional reasoning effort override for local models that support it."
        : IsHttpApiProvider
            ? "Optional reasoning effort override for models that support it."
            : "Optional reasoning effort override passed to the selected provider CLI. Leave on Model default when the model ID already includes an effort suffix.";

    public string ApiKeyTitle => IsLocalProvider ? "API key (optional)" : "API key";

    public string ApiKeyPlaceholder => IsLocalProvider ? "Not required for Ollama or LM Studio" : string.Empty;

    public bool ShowApiKeyGetKeyLink => IsHttpApiProvider && !string.IsNullOrWhiteSpace(ApiKeyGetKeyUrl);

    public string ModelRefreshButtonText => IsLocalProvider ? "Detect models" : "Refresh";

    public string ModelRefreshButtonAccessibleName => IsLocalProvider ? "Detect models" : "Refresh models";

    public string ModelRefreshToolTip => IsLocalProvider
        ? "Check your local server for available models"
        : "Probe the selected provider CLI for live model IDs";

    public string LocalModelCaption => LlmModelCatalog.LocalVisionCaption;

    // ----- Codex runtime status & sign-in -----

    public bool CodexIsInstalled
    {
        get => _codexIsInstalled;
        private set
        {
            if (SetProperty(ref _codexIsInstalled, value))
            {
                OnPropertyChanged(nameof(CodexPrimaryButtonText));
                OnPropertyChanged(nameof(ShowCodexUseDeviceCode));
            }
        }
    }

    public bool CodexIsSignedIn
    {
        get => _codexIsSignedIn;
        private set
        {
            if (SetProperty(ref _codexIsSignedIn, value))
            {
                OnPropertyChanged(nameof(CodexPrimaryButtonText));
                OnPropertyChanged(nameof(ShowCodexUseDeviceCode));
            }
        }
    }

    public bool CodexIsBusy
    {
        get => _codexIsBusy;
        private set
        {
            if (SetProperty(ref _codexIsBusy, value))
            {
                OnPropertyChanged(nameof(CodexPrimaryButtonText));
                OnPropertyChanged(nameof(ShowCodexUseDeviceCode));
                _codexSignInOrOutCommand?.NotifyCanExecuteChanged();
                _codexUseDeviceCodeCommand?.NotifyCanExecuteChanged();
                _codexCancelAuthCommand?.NotifyCanExecuteChanged();
                _checkCodexUpdateCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    public string CodexStatusText
    {
        get => _codexStatusText;
        private set => SetProperty(ref _codexStatusText, value);
    }

    public string CodexAuthSummaryText
    {
        get => _codexAuthSummaryText;
        private set => SetProperty(ref _codexAuthSummaryText, value);
    }

    public bool CodexUpdateAvailable
    {
        get => _codexUpdateAvailable;
        private set => SetProperty(ref _codexUpdateAvailable, value);
    }

    public string CodexUpdateBadgeText
    {
        get => _codexUpdateBadgeText;
        private set => SetProperty(ref _codexUpdateBadgeText, value);
    }

    public string CodexErrorText
    {
        get => _codexErrorText;
        private set
        {
            if (SetProperty(ref _codexErrorText, value))
            {
                OnPropertyChanged(nameof(HasCodexError));
            }
        }
    }

    public bool HasCodexError => !string.IsNullOrWhiteSpace(CodexErrorText);

    public string CodexPrimaryButtonText
    {
        get
        {
            if (CodexIsBusy)
            {
                return "Working...";
            }

            if (CodexIsSignedIn)
            {
                return "Sign out";
            }

            return CodexIsInstalled ? "Sign in with ChatGPT" : "Install & Sign in";
        }
    }

    public bool ShowCodexUseDeviceCode => CodexIsInstalled && !CodexIsSignedIn && !CodexIsBusy;

    public bool CodexDeviceCodeActive
    {
        get => _codexDeviceCodeActive;
        private set
        {
            if (SetProperty(ref _codexDeviceCodeActive, value))
            {
                OnPropertyChanged(nameof(ShowCodexDeviceCodePanel));
            }
        }
    }

    public string CodexDeviceVerificationUrl
    {
        get => _codexDeviceVerificationUrl;
        private set
        {
            if (SetProperty(ref _codexDeviceVerificationUrl, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasCodexDeviceVerificationUrl));
                OnPropertyChanged(nameof(ShowCodexDeviceCodePanel));
                _codexOpenDeviceVerificationUrlCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasCodexDeviceVerificationUrl => !string.IsNullOrWhiteSpace(CodexDeviceVerificationUrl);

    public string CodexDeviceCode
    {
        get => _codexDeviceCode;
        private set
        {
            if (SetProperty(ref _codexDeviceCode, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasCodexDeviceCode));
                OnPropertyChanged(nameof(ShowCodexDeviceCodePanel));
                _codexCopyDeviceCodeCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasCodexDeviceCode => !string.IsNullOrWhiteSpace(CodexDeviceCode);

    public string CodexDeviceCodeStatusText
    {
        get => _codexDeviceCodeStatusText;
        private set => SetProperty(ref _codexDeviceCodeStatusText, value ?? string.Empty);
    }

    public bool ShowCodexDeviceCodePanel =>
        CodexDeviceCodeActive || HasCodexDeviceCode || HasCodexDeviceVerificationUrl;

    public bool CodexDeviceCodeCopied
    {
        get => _codexDeviceCodeCopied;
        private set
        {
            if (SetProperty(ref _codexDeviceCodeCopied, value))
            {
                OnPropertyChanged(nameof(CodexCopyDeviceCodeButtonText));
            }
        }
    }

    public string CodexCopyDeviceCodeButtonText => CodexDeviceCodeCopied ? "Copied" : "Copy code";

    public ICommand CodexSignInOrOutCommand => _codexSignInOrOutCommand!;

    public ICommand CodexUseDeviceCodeCommand => _codexUseDeviceCodeCommand!;

    public ICommand CodexCancelAuthCommand => _codexCancelAuthCommand!;

    public ICommand CodexCopyDeviceCodeCommand => _codexCopyDeviceCodeCommand!;

    public ICommand CodexOpenDeviceVerificationUrlCommand => _codexOpenDeviceVerificationUrlCommand!;

    public ICommand CheckCodexUpdateCommand => _checkCodexUpdateCommand!;

    public async Task RefreshCodexStatusAsync(CancellationToken ct = default)
    {
        if (_codexRuntime is null || _disposed)
        {
            return;
        }

        int version = Interlocked.Increment(ref _codexStatusVersion);
        try
        {
            CodexRuntimeStatus status = await _codexRuntime.GetStatusAsync(ct).ConfigureAwait(false);
            if (_disposed
                || version != Volatile.Read(ref _codexStatusVersion)
                || !IsCodexProvider)
            {
                return;
            }

            DispatchToUi(() =>
            {
                if (!_disposed
                    && version == Volatile.Read(ref _codexStatusVersion)
                    && IsCodexProvider)
                {
                    ApplyCodexRuntimeStatus(status);
                }
            });

            if (status.IsInstalled && !_disposed)
            {
                CodexUpdateCheckResult update = await _codexRuntime.CheckForUpdateAsync(ct).ConfigureAwait(false);
                if (_disposed
                    || version != Volatile.Read(ref _codexStatusVersion)
                    || !IsCodexProvider)
                {
                    return;
                }

                DispatchToUi(() =>
                {
                    if (!_disposed
                        && version == Volatile.Read(ref _codexStatusVersion)
                        && IsCodexProvider)
                    {
                        ApplyCodexUpdateResult(update);
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Failed to refresh Codex status: {SecretRedactor.Shared.Redact(ex.Message)}");
        }
    }

    public async Task CodexSignInOrOutAsync(CancellationToken ct = default)
    {
        if (!TryBeginCodexAuth(ct, out int version, out CancellationTokenSource operationCts, out CancellationToken token))
        {
            return;
        }

        CodexIsBusy = true;
        CodexErrorText = string.Empty;
        try
        {
            if (CodexIsSignedIn)
            {
                CodexLoginResult logout = await _codexRuntime!.LogoutAsync(token).ConfigureAwait(false);
                if (!CanApplyCodexAuthCompletion(version, operationCts, token))
                {
                    return;
                }

                DispatchToUi(() =>
                {
                    if (CanApplyCodexAuthCompletion(version, operationCts, token))
                    {
                        CodexIsSignedIn = logout.AuthState == CodexAuthState.SignedIn;
                        CodexAuthSummaryText = logout.Success
                            ? "Signed out"
                            : SecretRedactor.Shared.Redact(logout.Summary);
                        if (!logout.Success)
                        {
                            CodexErrorText = SecretRedactor.Shared.Redact(logout.FriendlyHint ?? logout.Summary);
                        }
                    }
                });
                return;
            }

            if (!CodexIsInstalled)
            {
                CodexRuntimeStatus installed = await _codexRuntime!
                    .InstallOrUpdateAsync(progress: null, token)
                    .ConfigureAwait(false);
                if (!CanApplyCodexAuthCompletion(version, operationCts, token))
                {
                    return;
                }

                DispatchToUi(() =>
                {
                    if (CanApplyCodexAuthCompletion(version, operationCts, token))
                    {
                        ApplyCodexRuntimeStatus(installed);
                    }
                });
                if (!installed.IsInstalled)
                {
                    DispatchToUi(() =>
                    {
                        if (CanApplyCodexAuthCompletion(version, operationCts, token))
                        {
                            CodexErrorText = SecretRedactor.Shared.Redact(
                                installed.FriendlyHint ?? "Could not install the ChatGPT helper.");
                        }
                    });
                    return;
                }
            }

            CodexLoginResult login = await _codexRuntime!.StartBrowserLoginAsync(token).ConfigureAwait(false);
            if (!CanApplyCodexAuthCompletion(version, operationCts, token))
            {
                return;
            }

            DispatchToUi(() =>
            {
                if (CanApplyCodexAuthCompletion(version, operationCts, token))
                {
                    ApplyCodexLoginResult(login);
                    ClearCodexDeviceCodeState();
                }
            });
        }
        catch (OperationCanceledException)
        {
            ApplyCodexAuthCanceledIfCurrent(version, operationCts);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (CanApplyCodexAuthCompletion(version, operationCts, token))
            {
                string scrubbed = SecretRedactor.Shared.Redact(ex.Message);
                DispatchToUi(() =>
                {
                    if (CanApplyCodexAuthCompletion(version, operationCts, token))
                    {
                        CodexErrorText = scrubbed;
                    }
                });
            }
        }
        finally
        {
            FinishCodexAuth(version, operationCts, token);
        }
    }

    public async Task CodexUseDeviceCodeAsync(CancellationToken ct = default)
    {
        if (!TryBeginCodexAuth(ct, out int version, out CancellationTokenSource operationCts, out CancellationToken token))
        {
            return;
        }

        CodexIsBusy = true;
        CodexErrorText = string.Empty;
        DispatchToUi(() =>
        {
            CodexDeviceVerificationUrl = string.Empty;
            CodexDeviceCode = string.Empty;
            CodexDeviceCodeCopied = false;
            CodexDeviceCodeStatusText = CodexDeviceCodeRequestingText;
            CodexDeviceCodeActive = true;
        });

        try
        {
            CodexLoginResult login = await _codexRuntime!
                .StartDeviceAuthLoginAsync(
                    line => DispatchToUi(() => ApplyCodexDeviceCodeLine(line, version, operationCts, token)),
                    token)
                .ConfigureAwait(false);
            if (!CanApplyCodexAuthCompletion(version, operationCts, token))
            {
                return;
            }

            DispatchToUi(() =>
            {
                if (!CanApplyCodexAuthCompletion(version, operationCts, token))
                {
                    return;
                }

                CodexDeviceCodeActive = false;
                if (!string.IsNullOrWhiteSpace(login.VerificationUrl))
                {
                    CodexDeviceVerificationUrl = login.VerificationUrl;
                }

                if (!string.IsNullOrWhiteSpace(login.DeviceCode))
                {
                    CodexDeviceCode = login.DeviceCode;
                }

                ApplyCodexLoginResult(login);
                ClearCodexDeviceCodeState();
            });
        }
        catch (OperationCanceledException)
        {
            ApplyCodexAuthCanceledIfCurrent(version, operationCts);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (CanApplyCodexAuthCompletion(version, operationCts, token))
            {
                string scrubbed = SecretRedactor.Shared.Redact(ex.Message);
                DispatchToUi(() =>
                {
                    if (CanApplyCodexAuthCompletion(version, operationCts, token))
                    {
                        CodexDeviceCodeActive = false;
                        ClearCodexDeviceCodeState();
                        CodexErrorText = scrubbed;
                    }
                });
            }
        }
        finally
        {
            FinishCodexAuth(version, operationCts, token);
        }
    }

    private bool TryBeginCodexAuth(
        CancellationToken outerToken,
        out int version,
        out CancellationTokenSource operationCts,
        out CancellationToken token)
    {
        version = 0;
        operationCts = null!;
        token = default;
        if (_codexRuntime is null || _disposed || _codexIsBusy)
        {
            return false;
        }

        version = Interlocked.Increment(ref _codexAuthVersion);
        operationCts = CancellationTokenSource.CreateLinkedTokenSource(outerToken);
        CancellationTokenSource? previous = Interlocked.Exchange(ref _codexAuthCts, operationCts);
        if (previous is not null)
        {
            CancelAndDisposeCodexAuthCts(previous);
        }

        token = operationCts.Token;
        return true;
    }

    private static void CancelAndDisposeCodexAuthCts(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            cts.Dispose();
        }
    }

    private bool IsCodexAuthCurrent(int version, CancellationTokenSource operationCts)
    {
        return !_disposed
            && version == Volatile.Read(ref _codexAuthVersion)
            && ReferenceEquals(Volatile.Read(ref _codexAuthCts), operationCts);
    }

    private bool CanApplyCodexAuthCompletion(
        int version,
        CancellationTokenSource operationCts,
        CancellationToken token)
    {
        return IsCodexAuthCurrent(version, operationCts) && !token.IsCancellationRequested;
    }

    private void FinishCodexAuth(int version, CancellationTokenSource operationCts, CancellationToken token)
    {
        CancellationTokenSource? owned = Interlocked.CompareExchange(ref _codexAuthCts, null, operationCts);
        if (!ReferenceEquals(owned, operationCts))
        {
            return;
        }

        operationCts.Dispose();
        if (_disposed)
        {
            return;
        }

        DispatchToUi(() =>
        {
            if (version != Volatile.Read(ref _codexAuthVersion))
            {
                return;
            }

            if (token.IsCancellationRequested)
            {
                ApplyCodexAuthCanceledState();
            }

            CodexIsBusy = false;
            NotifyCodexAuthCommands();
        });
    }

    private void ApplyCodexAuthCanceledIfCurrent(int version, CancellationTokenSource operationCts)
    {
        if (!IsCodexAuthCurrent(version, operationCts))
        {
            return;
        }

        DispatchToUi(() =>
        {
            if (!IsCodexAuthCurrent(version, operationCts))
            {
                return;
            }

            ApplyCodexAuthCanceledState();
        });
    }

    private void ApplyCodexAuthCanceledState()
    {
        CodexDeviceCodeActive = false;
        ClearCodexDeviceCodeState();
        if (IsCodexProvider)
        {
            CodexAuthSummaryText = "Sign-in canceled.";
        }
    }

    private void CancelPendingCodexAuth()
    {
        Interlocked.Increment(ref _codexAuthVersion);
        CancellationTokenSource? previous = Interlocked.Exchange(ref _codexAuthCts, null);
        bool hadPendingAuth = previous is not null || _codexIsBusy;
        if (previous is not null)
        {
            CancelAndDisposeCodexAuthCts(previous);
        }

        if (_disposed)
        {
            CodexIsBusy = false;
            CodexDeviceCodeActive = false;
            ClearCodexDeviceCodeState();
            NotifyCodexAuthCommands();
            return;
        }

        DispatchToUi(() =>
        {
            CodexIsBusy = false;
            CodexDeviceCodeActive = false;
            ClearCodexDeviceCodeState();
            if (hadPendingAuth && IsCodexProvider)
            {
                CodexAuthSummaryText = "Sign-in canceled.";
            }

            NotifyCodexAuthCommands();
        });
    }

    private void NotifyCodexAuthCommands()
    {
        _codexSignInOrOutCommand?.NotifyCanExecuteChanged();
        _codexUseDeviceCodeCommand?.NotifyCanExecuteChanged();
        _codexCancelAuthCommand?.NotifyCanExecuteChanged();
        _checkCodexUpdateCommand?.NotifyCanExecuteChanged();
    }

    private void ApplyCodexLoginResult(CodexLoginResult login)
    {
        CodexIsSignedIn = login.AuthState == CodexAuthState.SignedIn;
        CodexAuthSummaryText = SecretRedactor.Shared.Redact(login.Summary);
        if (!login.Success && !login.Cancelled)
        {
            CodexErrorText = SecretRedactor.Shared.Redact(login.FriendlyHint ?? login.Summary);
        }
    }

    private void ApplyCodexDeviceCodeLine(
        string line,
        int version,
        CancellationTokenSource operationCts,
        CancellationToken token)
    {
        if (!CanApplyCodexAuthCompletion(version, operationCts, token))
        {
            return;
        }

        (string? url, string? code) = OnboardingViewModel.ParseDeviceCodeLine(line);
        if (url is null && code is null)
        {
            return;
        }

        if (url is not null)
        {
            CodexDeviceVerificationUrl = url;
        }

        if (code is not null)
        {
            CodexDeviceCode = code;
            CodexDeviceCodeCopied = false;
            CodexDeviceCodeStatusText = CodexDeviceCodeReadyText;
        }
    }

    private void ClearCodexDeviceCodeState()
    {
        CodexDeviceVerificationUrl = string.Empty;
        CodexDeviceCode = string.Empty;
        CodexDeviceCodeCopied = false;
        CodexDeviceCodeStatusText = string.Empty;
    }

    private void CopyCodexDeviceCode()
    {
        string code = CodexDeviceCode;
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        try
        {
            if (_copyToClipboard is not null)
            {
                _copyToClipboard(code);
            }
            else
            {
                System.Windows.Clipboard.SetText(code);
            }

            CodexDeviceCodeCopied = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Failed to copy Codex one-time code: {ex.Message}");
        }
    }

    private void OpenCodexDeviceVerificationUrl()
    {
        string url = CodexDeviceVerificationUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return;
        }

        try
        {
            _openExternalUri(uri);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Failed to open Codex sign-in link: {ex.Message}");
        }
    }

    public async Task CheckCodexUpdateAsync(CancellationToken ct = default)
    {
        if (_codexRuntime is null || _disposed)
        {
            return;
        }

        try
        {
            CodexUpdateCheckResult result = await _codexRuntime.CheckForUpdateAsync(ct).ConfigureAwait(false);
            DispatchToUi(() => ApplyCodexUpdateResult(result));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Codex update check failed: {SecretRedactor.Shared.Redact(ex.Message)}");
        }
    }

    private void ApplyCodexRuntimeStatus(CodexRuntimeStatus status)
    {
        CodexIsInstalled = status.IsInstalled;
        CodexIsSignedIn = status.AuthState == CodexAuthState.SignedIn;
        if (!status.IsInstalled)
        {
            CodexStatusText = "Not installed";
        }
        else if (status.IsManaged)
        {
            string? version = CodexReleaseVersion.Normalize(status.InstalledTag);
            CodexStatusText = string.IsNullOrWhiteSpace(version)
                ? "Backseat managed"
                : $"Backseat managed v{version}";
        }
        else
        {
            CodexStatusText = "System install";
        }

        CodexAuthSummaryText = status.AuthSummary ?? string.Empty;
        if (status.UpdateAvailable)
        {
            string? latest = CodexReleaseVersion.Normalize(status.LatestTag) ?? status.LatestTag;
            CodexUpdateAvailable = true;
            CodexUpdateBadgeText = string.IsNullOrWhiteSpace(latest)
                ? "Update available"
                : $"Update available (v{latest})";
        }
        else
        {
            CodexUpdateAvailable = false;
            CodexUpdateBadgeText = string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(status.FriendlyHint) && status.InstallState == CodexRuntimeInstallState.Failed)
        {
            CodexErrorText = SecretRedactor.Shared.Redact(status.FriendlyHint);
        }
    }

    private void ApplyCodexUpdateResult(CodexUpdateCheckResult result)
    {
        if (result.UpdateAvailable)
        {
            string? latest = result.LatestVersion ?? result.LatestTag;
            CodexUpdateAvailable = true;
            CodexUpdateBadgeText = string.IsNullOrWhiteSpace(latest)
                ? "Update available"
                : $"Update available (v{latest})";
        }
        else
        {
            CodexUpdateAvailable = false;
            CodexUpdateBadgeText = string.Empty;
        }
    }

    // ----- HTTP API key management (Gemini / OpenAI / OpenRouter) -----

    public bool HasSecretStore => _secretStore is not null;

    public bool HasSavedApiKey
    {
        get
        {
            if ((!IsHttpApiProvider && !IsLocalProvider) || _secretStore is null)
            {
                return false;
            }

            try
            {
                return _secretStore.HasSecret(SecretKeys.ForLlmProvider(NormalizedProvider()));
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }
    }

    public bool IsTestingApiKey
    {
        get => _isTestingApiKey;
        private set
        {
            if (SetProperty(ref _isTestingApiKey, value))
            {
                OnPropertyChanged(nameof(CanTestApiKey));
                OnPropertyChanged(nameof(ApiKeyTestButtonText));
                _testApiKeyCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    public bool CanTestApiKey =>
        (IsHttpApiProvider || IsLocalProvider)
        && !_isTestingApiKey
        && _testHttpApiConnectionAsync is not null;

    public string ApiKeyTestButtonText => IsTestingApiKey ? "Testing..." : "Test connection";

    public string ApiKeyStatusText
    {
        get => _apiKeyStatusText;
        private set => SetProperty(ref _apiKeyStatusText, value);
    }

    public bool ApiKeyStatusIsError
    {
        get => _apiKeyStatusIsError;
        private set => SetProperty(ref _apiKeyStatusIsError, value);
    }

    public bool ApiKeyStatusIsVerified
    {
        get => _apiKeyStatusIsVerified;
        private set => SetProperty(ref _apiKeyStatusIsVerified, value);
    }

    public string ApiKeyGetKeyUrl => NormalizedProvider() switch
    {
        LlmProviderCatalog.Gemini => OnboardingViewModel.GeminiKeyUrl,
        LlmProviderCatalog.OpenAi => OnboardingViewModel.OpenAiKeyUrl,
        LlmProviderCatalog.OpenRouter => OnboardingViewModel.OpenRouterKeyUrl,
        _ => string.Empty,
    };

    public string ApiKeyGetKeyLabel => "Get a key";

    public string ApiKeyPrivacyNote => IsGeminiProvider
        ? "Free tier has daily limits and Google may review prompts. Stored in Windows Credential Manager."
        : IsLocalProvider
            ? "Optional. Only needed if your local server requires a bearer token. Stored in Windows Credential Manager."
            : string.Empty;

    public bool HasApiKeyPrivacyNote => !string.IsNullOrWhiteSpace(ApiKeyPrivacyNote);

    public ICommand ClearApiKeyCommand => _clearApiKeyCommand!;

    public ICommand TestApiKeyCommand => _testApiKeyCommand!;

    public ICommand OpenApiKeyUrlCommand => _openApiKeyUrlCommand!;

    public ICommand OpenOnboardingWizardCommand => _openOnboardingWizardCommand!;

    public ICommand RunOnboardingCommand => _openOnboardingWizardCommand!;

    public ICommand RunFullOnboardingCommand => _openFullOnboardingCommand!;

    public bool SaveApiKey(string? rawApiKey)
    {
        if (!IsHttpApiProvider && !IsLocalProvider)
        {
            return false;
        }

        string provider = NormalizedProvider();
        string trimmed = (rawApiKey ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            SetApiKeyStatus("Paste an API key first.", isError: true, isVerified: false);
            return false;
        }

        if (_secretStore is null)
        {
            SetApiKeyStatus("Secure key storage is not available.", isError: true, isVerified: false);
            return false;
        }

        try
        {
            SecretRedactor.Shared.RegisterSecret(trimmed);
            _secretStore.SetSecret(SecretKeys.ForLlmProvider(provider), trimmed);
            _verifiedApiKeyScopes.Remove(ApiKeyScopeKey(provider));
            string storeDesc = string.IsNullOrWhiteSpace(_secretStore.StoreDescription)
                ? "Windows Credential Manager"
                : _secretStore.StoreDescription;
            SetApiKeyStatus($"Saved in {storeDesc}", isError: false, isVerified: false);
            OnPropertyChanged(nameof(HasSavedApiKey));
            _clearApiKeyCommand?.NotifyCanExecuteChanged();
            ClearApiKeyInputRequested?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetApiKeyStatus(SecretRedactor.Shared.Redact(ex.Message), isError: true, isVerified: false);
            return false;
        }
    }

    public void ClearApiKey()
    {
        if ((!IsHttpApiProvider && !IsLocalProvider) || _secretStore is null)
        {
            return;
        }

        string provider = NormalizedProvider();
        try
        {
            _secretStore.DeleteSecret(SecretKeys.ForLlmProvider(provider));
            _verifiedApiKeyScopes.Remove(ApiKeyScopeKey(provider));
            SetApiKeyStatus("Not saved", isError: false, isVerified: false);
            OnPropertyChanged(nameof(HasSavedApiKey));
            _clearApiKeyCommand?.NotifyCanExecuteChanged();
            ClearApiKeyInputRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetApiKeyStatus(SecretRedactor.Shared.Redact(ex.Message), isError: true, isVerified: false);
        }
    }

    public async Task<HttpConnectionTestResult?> TestApiKeyConnectionAsync(
        string? rawApiKey = null,
        CancellationToken ct = default)
    {
        if ((!IsHttpApiProvider && !IsLocalProvider) || _disposed)
        {
            return null;
        }

        if (_testHttpApiConnectionAsync is null)
        {
            SetApiKeyStatus("Connection testing is not configured.", isError: true, isVerified: false);
            return null;
        }

        string provider = NormalizedProvider();
        bool localProvider = LlmProviderCatalog.IsLocalProvider(provider);
        string? expectedLocalEndpoint = null;
        if (localProvider
            && !TryValidateLocalEndpoint(Draft?.Llm.ApiBaseUrl, out expectedLocalEndpoint, out string validationError))
        {
            _apiKeyTestVersion++;
            IsTestingApiKey = false;
            SetApiKeyStatus(validationError, isError: true, isVerified: false);
            return new HttpConnectionTestResult(
                Ok: false,
                Summary: validationError,
                Models: [],
                ErrorCode: HttpLlmErrorCodes.BadRequest);
        }

        string scopeKey = localProvider
            ? DiscoveryScopeKey(provider, expectedLocalEndpoint)
            : provider;
        string key = (rawApiKey ?? string.Empty).Trim();
        if (key.Length == 0 && _secretStore is not null)
        {
            key = (_secretStore.GetSecret(SecretKeys.ForLlmProvider(provider)) ?? string.Empty).Trim();
        }

        if (key.Length == 0 && !localProvider)
        {
            SetApiKeyStatus("Paste an API key or save one first.", isError: true, isVerified: false);
            return new HttpConnectionTestResult(
                Ok: false,
                Summary: "No API key provided.",
                Models: [],
                ErrorCode: HttpLlmErrorCodes.MissingKey);
        }

        if (key.Length > 0)
        {
            SecretRedactor.Shared.RegisterSecret(key);
        }

        int testVersion = ++_apiKeyTestVersion;
        IsTestingApiKey = true;
        SetApiKeyStatus("Testing connection...", isError: false, isVerified: false);

        try
        {
            if (localProvider)
            {
                // Persist the validated draft Local URL before the connection test reads config.
                _localEndpointRefreshPendingAfterSave = false;
                await FlushPendingSaveAsync().ConfigureAwait(false);
                if (_disposed)
                {
                    return null;
                }

                if (!IsApiKeyTestCurrent(testVersion, provider, expectedLocalEndpoint))
                {
                    return null;
                }

                if (!SavedConfigMatchesLocalEndpoint(expectedLocalEndpoint!, out _))
                {
                    string saveFailure = string.IsNullOrWhiteSpace(SaveError)
                        ? "Local server URL could not be saved."
                        : SaveError;
                    DispatchToUi(() =>
                    {
                        if (IsApiKeyTestCurrent(testVersion, provider, expectedLocalEndpoint))
                        {
                            SetApiKeyStatus(saveFailure, isError: true, isVerified: false);
                        }
                    });
                    return new HttpConnectionTestResult(
                        Ok: false,
                        Summary: saveFailure,
                        Models: [],
                        ErrorCode: HttpLlmErrorCodes.BadRequest);
                }
            }

            HttpConnectionTestResult result = await _testHttpApiConnectionAsync(provider, key, ct).ConfigureAwait(false);
            if (_disposed)
            {
                return result;
            }

            DispatchToUi(() =>
            {
                if (!IsApiKeyTestCurrent(testVersion, provider, expectedLocalEndpoint))
                {
                    return;
                }

                if (result.Ok)
                {
                    _verifiedApiKeyScopes.Add(scopeKey);
                    if (result.Models.Count > 0)
                    {
                        var snapshot = new LlmModelDiscoverySnapshot(
                            provider,
                            result.Models,
                            DateTimeOffset.UtcNow,
                            FromCache: false,
                            Stale: false,
                            Error: null);
                        _httpDiscoveredSnapshots[scopeKey] = snapshot;
                        _modelRefreshVersion++;
                        IsRefreshingModels = false;
                        _modelRefreshError = null;
                        SetModelDiscoverySnapshot(snapshot, scopeKey);
                        ApplyModelCatalogUpdate();
                        SetApiKeyStatus(
                            localProvider
                                ? $"Local server reachable - {result.Models.Count} models"
                                : $"Verified ({result.Models.Count} models loaded)",
                            isError: false,
                            isVerified: true);
                    }
                    else if (localProvider)
                    {
                        SetApiKeyStatus("Local server reachable - 0 models", isError: false, isVerified: true);
                        ClearLocalTestDiscoveryState(scopeKey, error: null);
                    }
                    else
                    {
                        SetApiKeyStatus("Verified", isError: false, isVerified: true);
                    }
                }
                else
                {
                    _verifiedApiKeyScopes.Remove(scopeKey);
                    string scrubbed = SecretRedactor.Shared.Redact(
                        string.IsNullOrWhiteSpace(result.Summary) ? "Connection test failed." : result.Summary);
                    if (localProvider)
                    {
                        bool unreachable = string.Equals(result.ErrorCode, HttpLlmErrorCodes.Network, StringComparison.Ordinal)
                            || scrubbed.Contains("Couldn't reach", StringComparison.OrdinalIgnoreCase)
                            || scrubbed.Contains("Connection refused", StringComparison.OrdinalIgnoreCase)
                            || scrubbed.Contains("actively refused", StringComparison.OrdinalIgnoreCase);
                        string localFailureStatus = unreachable
                            ? "Couldn't reach your local server. Start Ollama or LM Studio and check the Local server URL."
                            : scrubbed;
                        SetApiKeyStatus(
                            localFailureStatus,
                            isError: true,
                            isVerified: false);
                        ClearLocalTestDiscoveryState(scopeKey, localFailureStatus);
                    }
                    else
                    {
                        SetApiKeyStatus(scrubbed, isError: true, isVerified: false);
                    }
                }
            });
            return result;
        }
        catch (OperationCanceledException)
        {
            DispatchToUi(() =>
            {
                if (IsApiKeyTestCurrent(testVersion, provider, expectedLocalEndpoint))
                {
                    SetApiKeyStatus("Test cancelled", isError: false, isVerified: false);
                }
            });
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string scrubbed = SecretRedactor.Shared.Redact(ex.Message);
            DispatchToUi(() =>
            {
                if (IsApiKeyTestCurrent(testVersion, provider, expectedLocalEndpoint))
                {
                    _verifiedApiKeyScopes.Remove(scopeKey);
                    if (localProvider)
                    {
                        ClearLocalTestDiscoveryState(scopeKey, scrubbed);
                    }

                    SetApiKeyStatus(scrubbed, isError: true, isVerified: false);
                }
            });
            return new HttpConnectionTestResult(
                Ok: false,
                Summary: scrubbed,
                Models: [],
                ErrorCode: HttpLlmErrorCodes.Network);
        }
        finally
        {
            if (testVersion == _apiKeyTestVersion)
            {
                DispatchToUi(() =>
                {
                    if (testVersion == _apiKeyTestVersion)
                    {
                        IsTestingApiKey = false;
                    }
                });
            }
        }
    }

    public bool GeminiSearchGrounding
    {
        get => Draft?.Llm.GeminiSearchGrounding ?? false;
        set
        {
            if (Draft is null || Draft.Llm.GeminiSearchGrounding == value)
            {
                return;
            }

            Draft.Llm.GeminiSearchGrounding = value;
            OnPropertyChanged();
            RequestAutoSave(immediate: true);
            UpdateComputedState();
        }
    }

    public string ApiBaseUrl
    {
        get => Draft?.Llm.ApiBaseUrl ?? string.Empty;
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = value ?? string.Empty;
            if (string.Equals(Draft.Llm.ApiBaseUrl, next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.Llm.ApiBaseUrl = next;
            _serverApiBaseUrlError = null;
            ValidateApiBaseUrl(next);
            SyncSelectedLocalPreset(next);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedLocalPreset));
            if (IsLocalProvider)
            {
                ResetModelDiscoveryForScopeChange();
                if (TryValidateLocalEndpoint(next, out _, out string validationError))
                {
                    _localEndpointRefreshPendingAfterSave = true;
                }
                else
                {
                    _localEndpointRefreshPendingAfterSave = false;
                    _modelRefreshError = validationError;
                }

                ResolveAndStoreModelDiscoverySnapshot(Provider);
                RefreshApiKeyStatusForCurrentProvider();
                ApplyModelCatalogUpdate();
            }

            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    private void ApplyLocalPresetUrl(string target)
    {
        if (Draft is null)
        {
            return;
        }

        Draft.Llm.ApiBaseUrl = target;
        _serverApiBaseUrlError = null;
        ValidateApiBaseUrl(target);
        SyncSelectedLocalPreset(target);
        OnPropertyChanged(nameof(ApiBaseUrl));
        OnPropertyChanged(nameof(SelectedLocalPreset));
        ResetModelDiscoveryForScopeChange();
        if (TryValidateLocalEndpoint(target, out _, out string validationError))
        {
            _localEndpointRefreshPendingAfterSave = true;
        }
        else
        {
            _localEndpointRefreshPendingAfterSave = false;
            _modelRefreshError = validationError;
        }

        ResolveAndStoreModelDiscoverySnapshot(Provider);
        RefreshApiKeyStatusForCurrentProvider();
        ApplyModelCatalogUpdate();
        RefreshErrors();
        RequestAutoSave(immediate: true);
    }

    private void SyncSelectedLocalPreset(string? apiBaseUrl)
    {
        SetSelectedLocalPreset(LlmModelCatalog.ResolveLocalServerPresetKey(apiBaseUrl));
    }

    private void SetSelectedLocalPreset(string key)
    {
        if (string.Equals(_selectedLocalPreset, key, StringComparison.Ordinal))
        {
            return;
        }

        _selectedLocalPreset = key;
        OnPropertyChanged(nameof(SelectedLocalPreset));
    }

    public string? ApiBaseUrlError
    {
        get => _apiBaseUrlError;
        private set => SetProperty(ref _apiBaseUrlError, value);
    }

    private void ValidateApiBaseUrl(string? raw)
    {
        try
        {
            if (IsLocalProvider)
            {
                _ = ConfigValidator.ValidateLocalApiBaseUrlValue(raw);
            }
            else
            {
                _ = ConfigValidator.ValidateApiBaseUrlValue(raw);
            }

            _apiBaseUrlParseError = null;
        }
        catch (ConfigValidationException ex)
        {
            Trace.TraceWarning($"API base URL validation failed: {ex.Message}");
            _apiBaseUrlParseError = IsLocalProvider
                ? FriendlyLocalBaseUrlMessage
                : FriendlyRemoteApiBaseUrlMessage;
        }
    }

    private void RefreshApiKeyStatusForCurrentProvider()
    {
        if (!IsHttpApiProvider && !IsLocalProvider)
        {
            SetApiKeyStatus(string.Empty, isError: false, isVerified: false);
            return;
        }

        string provider = NormalizedProvider();
        bool hasKey = HasSavedApiKey;
        if (IsLocalProvider && !hasKey)
        {
            SetApiKeyStatus("Optional for local servers", isError: false, isVerified: false);
            return;
        }

        if (_verifiedApiKeyScopes.Contains(ApiKeyScopeKey(provider)))
        {
            SetApiKeyStatus("Verified", isError: false, isVerified: true);
        }
        else if (hasKey)
        {
            string storeDesc = string.IsNullOrWhiteSpace(_secretStore?.StoreDescription)
                ? "Windows Credential Manager"
                : _secretStore.StoreDescription;
            SetApiKeyStatus($"Saved in {storeDesc}", isError: false, isVerified: false);
        }
        else
        {
            SetApiKeyStatus("Not saved", isError: false, isVerified: false);
        }
    }

    private void SetApiKeyStatus(string text, bool isError, bool isVerified)
    {
        ApiKeyStatusText = text;
        ApiKeyStatusIsError = isError;
        ApiKeyStatusIsVerified = isVerified;
    }

    private void OpenSelectedApiKeyUrl()
    {
        string url = ApiKeyGetKeyUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Could not open API key URL: {ex.Message}");
        }
    }

    private void NotifyAiProviderModeChanged()
    {
        OnPropertyChanged(nameof(IsHttpApiProvider));
        OnPropertyChanged(nameof(IsLocalProvider));
        OnPropertyChanged(nameof(IsCliProvider));
        OnPropertyChanged(nameof(IsCodexProvider));
        OnPropertyChanged(nameof(IsGeminiProvider));
        OnPropertyChanged(nameof(IsOpenAiCompatibleProvider));
        OnPropertyChanged(nameof(ShowCodexSection));
        OnPropertyChanged(nameof(ShowHttpApiKeySection));
        OnPropertyChanged(nameof(ShowGeminiSearchGrounding));
        OnPropertyChanged(nameof(ShowApiBaseUrl));
        OnPropertyChanged(nameof(ShowRemoteApiBaseUrlRow));
        OnPropertyChanged(nameof(ShowLocalServerSection));
        OnPropertyChanged(nameof(SelectedLocalPreset));
        OnPropertyChanged(nameof(ApiKeyTitle));
        OnPropertyChanged(nameof(ApiKeyPlaceholder));
        OnPropertyChanged(nameof(ShowApiKeyGetKeyLink));
        OnPropertyChanged(nameof(ModelRefreshButtonText));
        OnPropertyChanged(nameof(ModelRefreshButtonAccessibleName));
        OnPropertyChanged(nameof(ModelRefreshToolTip));
        OnPropertyChanged(nameof(ProviderRowDescription));
        OnPropertyChanged(nameof(ModelRowDescription));
        OnPropertyChanged(nameof(EffortRowDescription));
        OnPropertyChanged(nameof(HasSavedApiKey));
        OnPropertyChanged(nameof(CanTestApiKey));
        OnPropertyChanged(nameof(ApiKeyGetKeyUrl));
        OnPropertyChanged(nameof(ApiKeyGetKeyLabel));
        OnPropertyChanged(nameof(ApiKeyPrivacyNote));
        OnPropertyChanged(nameof(HasApiKeyPrivacyNote));
        OnPropertyChanged(nameof(GeminiSearchGrounding));
        OnPropertyChanged(nameof(ApiBaseUrl));
        RefreshModelsCommand?.NotifyCanExecuteChanged();
        _clearApiKeyCommand?.NotifyCanExecuteChanged();
        _testApiKeyCommand?.NotifyCanExecuteChanged();
        _openApiKeyUrlCommand?.NotifyCanExecuteChanged();
    }

    private void DispatchToUi(Action action)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.BeginInvoke(action);
        }
    }

    public IReadOnlyList<string> ModelPresets => LlmModelCatalog.IdsFor(Provider, CurrentModelDiscoverySnapshot);

    public IReadOnlyList<SettingOption> ModelPresetOptions => _modelPresetOptions;

    public bool IsRefreshingModels
    {
        get => _isRefreshingModels;
        private set
        {
            if (SetProperty(ref _isRefreshingModels, value))
            {
                NotifyModelDiscoveryUi();
                RefreshModelsCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ModelRefreshButtonUsesSecondaryStyle =>
        CurrentModelDiscoverySnapshot is { Models.Count: > 0 }
        && string.IsNullOrWhiteSpace(_modelRefreshError);

    public string ModelDiscoveryStatusText
    {
        get
        {
            if (_isRefreshingModels)
            {
                return IsLocalProvider ? "Checking local server..." : "Refreshing...";
            }

            if (_modelDiscovery is null)
            {
                return "Static list";
            }

            if (!string.IsNullOrWhiteSpace(_modelRefreshError))
            {
                if (IsLocalProvider)
                {
                    string error = _modelRefreshError!;
                    bool unreachable = error.Contains("Couldn't reach", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("Connection refused", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("actively refused", StringComparison.OrdinalIgnoreCase);
                    return unreachable
                        ? "Local server not reachable. Start Ollama or LM Studio and check the Local server URL."
                        : $"Local server problem: {CompactStatusText(error)}";
                }

                return $"Discovery failed: {CompactStatusText(_modelRefreshError)}";
            }

            if (CurrentModelDiscoverySnapshot is { } snapshot
                && snapshot.Models.Count > 0)
            {
                if (IsLocalProvider)
                {
                    return $"Local server reachable - {snapshot.Models.Count} models";
                }

                return $"Live \u00b7 {snapshot.Models.Count} models";
            }

            if (IsLocalProvider)
            {
                return "No local models found. Load a model in Ollama or LM Studio, then click Detect models.";
            }

            return "Static list";
        }
    }

    private void NotifyModelDiscoveryUi()
    {
        OnPropertyChanged(nameof(ModelDiscoveryStatusText));
        OnPropertyChanged(nameof(ModelRefreshButtonUsesSecondaryStyle));
    }

    public AsyncRelayCommand RefreshModelsCommand { get; }

    private static string CompactStatusText(string? text)
    {
        string compact = (text ?? string.Empty)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
        if (compact.Length == 0)
        {
            return "Model discovery failed.";
        }

        return compact.Length <= 80 ? compact : compact[..77] + "...";
    }

    private void StartModelDiscoveryRefresh(bool forceRefresh)
    {
        if (_modelDiscovery is null || _disposed)
        {
            return;
        }

        _ = RefreshModelsAsync(forceRefresh);
    }

    private async Task RefreshModelsAsync(bool forceRefresh)
    {
        ILlmModelDiscoveryService? service = _modelDiscovery;
        if (service is null || _disposed)
        {
            return;
        }

        string provider = NormalizedProvider();
        bool localProvider = LlmProviderCatalog.IsLocalProvider(provider);
        string localEndpoint = string.Empty;
        string scopeKey;
        int version = ++_modelRefreshVersion;
        if (localProvider)
        {
            if (!TryValidateLocalEndpoint(Draft?.Llm.ApiBaseUrl, out localEndpoint, out string validationError))
            {
                _modelRefreshError = validationError;
                IsRefreshingModels = false;
                SetModelDiscoverySnapshot(null, string.Empty);
                NotifyModelDiscoveryUi();
                return;
            }

            scopeKey = DiscoveryScopeKey(provider, localEndpoint);
        }
        else
        {
            scopeKey = provider;
        }

        _modelRefreshError = null;
        IsRefreshingModels = true;
        NotifyModelDiscoveryUi();
        try
        {
            if (localProvider)
            {
                _localEndpointRefreshPendingAfterSave = false;
                if (!IsLocalDraftEndpointSaved())
                {
                    // Persist the validated draft Local URL before discovery reads config.
                    await FlushPendingSaveAsync().ConfigureAwait(false);
                    if (_disposed)
                    {
                        return;
                    }

                    if (version != _modelRefreshVersion)
                    {
                        return;
                    }

                    if (!ProviderMatches(provider) || !ScopeKeyMatchesCurrent(provider, scopeKey))
                    {
                        return;
                    }
                }

                if (!IsLocalDraftEndpointSaved()
                    || !SavedConfigMatchesLocalEndpoint(localEndpoint, out _))
                {
                    string saveFailure = string.IsNullOrWhiteSpace(SaveError)
                        ? "Local server URL could not be saved."
                        : SaveError;
                    DispatchToUi(() =>
                    {
                        if (_disposed
                            || version != _modelRefreshVersion
                            || !ProviderMatches(provider)
                            || !ScopeKeyMatchesCurrent(provider, scopeKey))
                        {
                            return;
                        }

                        _modelRefreshError = saveFailure;
                        IsRefreshingModels = false;
                        NotifyModelDiscoveryUi();
                    });
                    return;
                }
            }

            LlmModelDiscoverySnapshot snapshot = await service
                .RefreshAsync(provider, forceRefresh, CancellationToken.None)
                .ConfigureAwait(false);
            if (_disposed)
            {
                return;
            }

            if (!_dispatcher.CheckAccess())
            {
                _dispatcher.BeginInvoke(() => ApplyModelDiscoverySnapshot(provider, scopeKey, snapshot, version));
                return;
            }

            ApplyModelDiscoverySnapshot(provider, scopeKey, snapshot, version);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_disposed)
            {
                return;
            }

            Trace.TraceWarning($"Model discovery refresh failed: {ex}");
            if (!_dispatcher.CheckAccess())
            {
                _dispatcher.BeginInvoke(() => ApplyModelDiscoveryFailure(provider, scopeKey, version, ex.Message));
                return;
            }

            ApplyModelDiscoveryFailure(provider, scopeKey, version, ex.Message);
        }
    }

    private void ApplyModelDiscoverySnapshot(
        string provider,
        string scopeKey,
        LlmModelDiscoverySnapshot snapshot,
        int version)
    {
        if (_disposed
            || version != _modelRefreshVersion
            || !ProviderMatches(provider)
            || !ScopeKeyMatchesCurrent(provider, scopeKey))
        {
            return;
        }

        if (string.Equals(
                LlmProviderCatalog.NormalizeKey(provider),
                LlmProviderCatalog.Local,
                StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(snapshot.Error) && snapshot.Models.Count > 0)
            {
                _httpDiscoveredSnapshots[scopeKey] = snapshot;
            }
            else
            {
                _httpDiscoveredSnapshots.Remove(scopeKey);
            }
        }

        SetModelDiscoverySnapshot(snapshot, scopeKey);
        _modelRefreshError = string.IsNullOrWhiteSpace(snapshot.Error) ? null : snapshot.Error;
        IsRefreshingModels = false;
        ApplyModelCatalogUpdate();
    }

    private void ApplyModelDiscoveryFailure(string provider, string scopeKey, int version, string message)
    {
        if (_disposed
            || version != _modelRefreshVersion
            || !ProviderMatches(provider)
            || !ScopeKeyMatchesCurrent(provider, scopeKey))
        {
            return;
        }

        if (string.Equals(
                LlmProviderCatalog.NormalizeKey(provider),
                LlmProviderCatalog.Local,
                StringComparison.Ordinal))
        {
            _httpDiscoveredSnapshots.Remove(scopeKey);
        }

        _modelRefreshError = string.IsNullOrWhiteSpace(message) ? "Model discovery failed." : message;
        IsRefreshingModels = false;
        NotifyModelDiscoveryUi();
    }

    private void OnModelsChanged(object? sender, LlmModelDiscoverySnapshot snapshot)
    {
        if (_disposed || snapshot is null)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            try
            {
                _dispatcher.BeginInvoke(() => OnModelsChanged(sender, snapshot));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Failed to dispatch model discovery update: {ex}");
            }

            return;
        }

        if (_disposed || !ProviderMatches(snapshot.Provider))
        {
            return;
        }

        if (LlmProviderCatalog.IsLocalProvider(snapshot.Provider))
        {
            // Local snapshots are applied only by endpoint-scoped refresh/test completions.
            return;
        }

        SetModelDiscoverySnapshot(snapshot, DiscoveryScopeKey(snapshot.Provider, null));
        _modelRefreshError = string.IsNullOrWhiteSpace(snapshot.Error) ? null : snapshot.Error;
        IsRefreshingModels = false;
        ApplyModelCatalogUpdate();
    }

    private void ApplyModelCatalogUpdate()
    {
        SyncModelPresetOptions();
        OnPropertyChanged(nameof(ModelPresetOptions));
        OnPropertyChanged(nameof(ModelPresets));
        OnPropertyChanged(nameof(DefaultModelPlaceholder));
        OnPropertyChanged(nameof(SelectedModelPreset));
        OnPropertyChanged(nameof(SelectedModelPresetOption));
        OnPropertyChanged(nameof(ModelDisplayText));
        OnPropertyChanged(nameof(IsModelDefaultPlaceholder));
        NotifyModelDiscoveryUi();
        OnPropertyChanged(nameof(AiModelSummaryText));
    }

    private LlmModelDiscoverySnapshot? CurrentModelDiscoverySnapshot
    {
        get
        {
            if (_modelDiscoverySnapshot is not { } snapshot
                || !TryGetCurrentDiscoveryScopeKey(NormalizedProvider(), out string currentScope)
                || !string.Equals(_modelDiscoverySnapshotScopeKey, currentScope, StringComparison.OrdinalIgnoreCase)
                || !ProviderMatches(snapshot.Provider))
            {
                return null;
            }

            return snapshot;
        }
    }

    private LlmModelDiscoverySnapshot? ResolveModelDiscoverySnapshot(string? provider)
    {
        string key = LlmProviderCatalog.NormalizeKey(provider);
        if (!TryGetCurrentDiscoveryScopeKey(key, out string scopeKey))
        {
            return null;
        }

        if (_httpDiscoveredSnapshots.TryGetValue(scopeKey, out LlmModelDiscoverySnapshot? httpSnapshot)
            && httpSnapshot.Models.Count > 0)
        {
            return httpSnapshot;
        }

        if (_modelDiscovery is null)
        {
            return null;
        }

        if (_modelDiscoverySnapshot is { } current
            && string.Equals(_modelDiscoverySnapshotScopeKey, scopeKey, StringComparison.OrdinalIgnoreCase)
            && string.Equals(LlmProviderCatalog.NormalizeKey(current.Provider), key, StringComparison.Ordinal)
            && current.Models.Count > 0)
        {
            return current;
        }

        // Local snapshots are cached by endpoint scope above, never by provider alone.
        return string.Equals(key, LlmProviderCatalog.Local, StringComparison.Ordinal)
            ? null
            : _modelDiscovery.GetCached(key);
    }

    private void ResolveAndStoreModelDiscoverySnapshot(string? provider)
    {
        string key = LlmProviderCatalog.NormalizeKey(provider);
        if (TryGetCurrentDiscoveryScopeKey(key, out string scopeKey))
        {
            SetModelDiscoverySnapshot(ResolveModelDiscoverySnapshot(key), scopeKey);
        }
        else
        {
            SetModelDiscoverySnapshot(null, string.Empty);
        }
    }

    private void SetModelDiscoverySnapshot(LlmModelDiscoverySnapshot? snapshot, string scopeKey)
    {
        _modelDiscoverySnapshot = snapshot;
        _modelDiscoverySnapshotScopeKey = snapshot is null ? string.Empty : scopeKey;
    }

    private void ResetModelDiscoveryForScopeChange()
    {
        _modelRefreshVersion++;
        _apiKeyTestVersion++;
        IsRefreshingModels = false;
        IsTestingApiKey = false;
        _localEndpointRefreshPendingAfterSave = false;
        _modelRefreshError = null;
        SetModelDiscoverySnapshot(null, string.Empty);
        NotifyModelDiscoveryUi();
    }

    private void ClearLocalTestDiscoveryState(string scopeKey, string? error)
    {
        _httpDiscoveredSnapshots.Remove(scopeKey);
        _modelRefreshVersion++;
        IsRefreshingModels = false;
        _modelRefreshError = string.IsNullOrWhiteSpace(error) ? null : error;
        SetModelDiscoverySnapshot(null, string.Empty);
        ApplyModelCatalogUpdate();
    }

    private static string NormalizeLocalEndpointForScope(string? raw, bool useDefaultWhenEmpty)
    {
        string trimmed = (raw ?? string.Empty).Trim();
        try
        {
            string validated = ConfigValidator.ValidateLocalApiBaseUrlValue(trimmed);
            if (validated.Length > 0)
            {
                return validated.TrimEnd('/');
            }

            if (useDefaultWhenEmpty)
            {
                return LlmProviderCatalog.LocalDefaultBaseEndpoint;
            }
        }
        catch (ConfigValidationException)
        {
        }

        string fallback = trimmed.TrimEnd('/');
        return fallback.Length > 0 || !useDefaultWhenEmpty
            ? fallback
            : LlmProviderCatalog.LocalDefaultBaseEndpoint;
    }

    private static bool TryValidateLocalEndpoint(
        string? raw,
        out string normalizedEndpoint,
        out string error)
    {
        try
        {
            string validated = ConfigValidator.ValidateLocalApiBaseUrlValue(raw);
            normalizedEndpoint = (validated.Length > 0
                ? validated
                : LlmProviderCatalog.LocalDefaultBaseEndpoint).TrimEnd('/');
            error = string.Empty;
            return true;
        }
        catch (ConfigValidationException ex)
        {
            normalizedEndpoint = string.Empty;
            Trace.TraceWarning($"Local endpoint validation failed: {ex.Message}");
            error = FriendlyLocalBaseUrlMessage;
            return false;
        }
    }

    private static string DiscoveryScopeKey(string provider, string? apiBaseUrl)
    {
        string key = LlmProviderCatalog.NormalizeKey(provider);
        return string.Equals(key, LlmProviderCatalog.Local, StringComparison.Ordinal)
            ? $"{key}|{NormalizeLocalEndpointForScope(apiBaseUrl, useDefaultWhenEmpty: true)}"
            : key;
    }

    private static string ConfigScopeKey(ConfigView? view)
    {
        if (view is null)
        {
            return string.Empty;
        }

        string provider = LlmProviderCatalog.NormalizeKey(view.Llm.Provider);
        return provider.Length == 0 ? string.Empty : DiscoveryScopeKey(provider, view.Llm.ApiBaseUrl);
    }

    private string ApiKeyScopeKey(string provider)
    {
        string key = LlmProviderCatalog.NormalizeKey(provider);
        return string.Equals(key, LlmProviderCatalog.Local, StringComparison.Ordinal)
            ? DiscoveryScopeKey(key, Draft?.Llm.ApiBaseUrl)
            : key;
    }

    private bool TryGetCurrentDiscoveryScopeKey(string provider, out string scopeKey)
    {
        string key = LlmProviderCatalog.NormalizeKey(provider);
        if (string.Equals(key, LlmProviderCatalog.Local, StringComparison.Ordinal))
        {
            if (!TryValidateLocalEndpoint(Draft?.Llm.ApiBaseUrl, out string endpoint, out _))
            {
                scopeKey = string.Empty;
                return false;
            }

            scopeKey = DiscoveryScopeKey(key, endpoint);
            return true;
        }

        scopeKey = key;
        return true;
    }

    private bool ScopeKeyMatchesCurrent(string provider, string scopeKey)
    {
        if (!ProviderMatches(provider))
        {
            return false;
        }

        return TryGetCurrentDiscoveryScopeKey(provider, out string currentScope)
            && string.Equals(currentScope, scopeKey, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsApiKeyTestCurrent(int testVersion, string provider, string? expectedLocalEndpoint)
    {
        if (testVersion != _apiKeyTestVersion || !ProviderMatches(provider))
        {
            return false;
        }

        if (LlmProviderCatalog.IsLocalProvider(provider))
        {
            if (expectedLocalEndpoint is null
                || !TryGetCurrentDiscoveryScopeKey(provider, out string currentScope))
            {
                return false;
            }

            return string.Equals(
                currentScope,
                DiscoveryScopeKey(provider, expectedLocalEndpoint),
                StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    private bool SavedConfigMatchesLocalEndpoint(string expectedEndpoint, out string savedEndpoint)
    {
        savedEndpoint = string.Empty;
        static bool TryMatch(LlmConfigView llm, string expected, out string saved)
        {
            if (!string.Equals(
                    LlmProviderCatalog.NormalizeKey(llm.Provider),
                    LlmProviderCatalog.Local,
                    StringComparison.Ordinal)
                || !TryValidateLocalEndpoint(llm.ApiBaseUrl, out string normalized, out _))
            {
                saved = string.Empty;
                return false;
            }

            saved = normalized;
            return string.Equals(normalized, expected, StringComparison.OrdinalIgnoreCase);
        }

        if (_config is not null)
        {
            try
            {
                if (TryMatch(_config.GetView().Llm, expectedEndpoint, out savedEndpoint))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Could not read saved Local LLM endpoint: {ex.Message}");
            }
        }

        return Baseline is not null
            && TryMatch(Baseline.Llm, expectedEndpoint, out savedEndpoint);
    }

    private bool IsLocalDraftEndpointSaved()
    {
        string provider = NormalizedProvider();
        if (!LlmProviderCatalog.IsLocalProvider(provider)
            || !TryGetCurrentDiscoveryScopeKey(provider, out _)
            || !TryValidateLocalEndpoint(Draft?.Llm.ApiBaseUrl, out string endpoint, out _))
        {
            return false;
        }

        return SavedConfigMatchesLocalEndpoint(endpoint, out _);
    }

    private string NormalizedProvider()
    {
        string key = LlmProviderCatalog.NormalizeKey(Provider);
        return LlmProviderCatalog.IsKnown(key) ? key : LlmProviderCatalog.DefaultProviderKey;
    }

    private bool ProviderMatches(string? provider)
    {
        string left = LlmProviderCatalog.NormalizeKey(provider);
        string right = LlmProviderCatalog.NormalizeKey(Provider);
        return string.Equals(left, right, StringComparison.Ordinal);
    }

    private void SyncModelPresetOptions()
    {
        IReadOnlyList<SettingOption> desired = LlmModelCatalog.OptionsFor(Provider, CurrentModelDiscoverySnapshot);
        if (_modelPresetOptions.Count == desired.Count)
        {
            bool matches = true;
            for (int index = 0; index < desired.Count; index++)
            {
                if (!ReferenceEquals(_modelPresetOptions[index], desired[index]))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                return;
            }
        }

        _modelPresetOptions.Clear();
        foreach (SettingOption option in desired)
        {
            _modelPresetOptions.Add(option);
        }
    }

    public string DefaultModelPlaceholder
    {
        get
        {
            string placeholder = LlmModelCatalog.DefaultModelFor(Provider);
            return placeholder.Length > 0
                ? placeholder
                : IsLocalProvider
                    ? "Choose a model"
                    : IsCodexProvider ? "Codex default" : "default";
        }
    }

    public string SelectedProviderStatusText =>
        IsHttpApiProvider || IsLocalProvider
            ? string.Empty
            : TryDetectProvider(Provider) is { } availability ? availability.StatusText : string.Empty;

    public bool SelectedProviderInstalled =>
        IsHttpApiProvider || IsLocalProvider
        || TryDetectProvider(Provider) is not { } availability
        || availability.Installed;

    public bool HasSelectedProviderStatus => IsCliProvider && SelectedProviderStatusText.Length > 0;

    public IReadOnlyList<SettingOption> EffortOptions => LlmModelCatalog.EffortOptions;

    public IReadOnlyList<SettingOption> RecordingModeOptions => RecordingModeOptionList;

    public IReadOnlyList<SettingOption> SilenceDetectorOptions => SilenceDetectorOptionList;

    public IReadOnlyList<SettingOption> ComputeDeviceOptions => ComputeDeviceOptionList;

    public string RecordingModeDescription => RecordingMode switch
    {
        "open_mic" =>
            "Hands-free listens while you talk and sends when you pause. Voice only by default; press F9 anytime for a screenshot. F8 Conversation remains a separate quick toggle.",
        "tap_silence" =>
            "Tap once to start and pause to send. Silero VAD or RMS volume detects when you stop speaking.",
        _ => "Hold a key to talk, or tap once and pause to send",
    };

    public string SilenceDetectorToolTip
    {
        get
        {
            string selected = SilenceDetector;
            SettingOption? option = SilenceDetectorOptionList.FirstOrDefault(
                candidate => string.Equals(candidate.Value, selected, StringComparison.Ordinal));
            string label = option?.Label ?? SilenceDetectorOptionList[0].Label;
            return $"Choose how Tap to talk and Hands-free decide when you are speaking: {label}";
        }
    }

    public AsyncRelayCommand SaveCommand { get; }

    public AsyncRelayCommand RetryCommand { get; }

    public AsyncRelayCommand RetrySaveCommand { get; }

    public AsyncRelayCommand RetryVadWarmupCommand { get; }

    public RelayCommand RevertCommand { get; }

    public AsyncRelayCommand RestartAppCommand { get; }

    public ICommand ResetAiAndModelCommand => _resetAiAndModelCommand;

    public ICommand ResetVoiceAndAudioCommand => _resetVoiceAndAudioCommand;

    public ICommand ResetHotkeysCommand => _resetHotkeysCommand;

    public ICommand ResetGamesAndProfilesCommand => _resetGamesAndProfilesCommand;

    public ICommand ResetSystemAndHealthCommand => _resetSystemAndHealthCommand;

    public bool CanResetAiAndModel => CanResetSection(ConfigDefaultsCatalog.IsAiAndModelDefault);

    public bool CanResetVoiceAndAudio => CanResetSection(ConfigDefaultsCatalog.IsVoiceAndAudioDefault);

    public bool CanResetHotkeys => CanResetSection(ConfigDefaultsCatalog.IsHotkeysDefault);

    public bool CanResetGamesAndProfiles => CanResetSection(ConfigDefaultsCatalog.IsGamesAndProfilesDefault);

    public bool CanResetSystemAndHealth => CanResetSection(ConfigDefaultsCatalog.IsSystemAndHealthDefault);

    public TimeSpan AutoSaveDebounceDelay
    {
        get => _autoSaveDebounceDelay;
        set
        {
            TimeSpan next = value < TimeSpan.Zero ? TimeSpan.Zero : value;
            SetProperty(ref _autoSaveDebounceDelay, next);
        }
    }

    public bool HasPendingDebouncedSave => _debouncePending;

    public ICommand ToggleMicTestCommand { get; }

    public ICommand PlayTestChimeCommand => _playTestChimeCommand!;

    public ICommand TestHotkeysCommand => _testHotkeysCommand!;

    public ICommand ToggleVoiceTestCommand => _toggleVoiceTestCommand!;

    public ICommand? CompactNowCommand
    {
        get => _compactNowCommand;
        set
        {
            if (ReferenceEquals(_compactNowCommand, value))
            {
                return;
            }

            _compactNowCommand = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCompactNowAvailable));
        }
    }

    public ICommand? ClearChatCommand
    {
        get => _clearChatCommand;
        set
        {
            if (ReferenceEquals(_clearChatCommand, value))
            {
                return;
            }

            _clearChatCommand = value;
            if (value is null && IsConfirmingClearChat)
            {
                IsConfirmingClearChat = false;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(IsClearChatAvailable));
            _requestClearChatCommand.NotifyCanExecuteChanged();
            _confirmClearChatCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsCompactNowAvailable => CompactNowCommand is not null;

    public bool IsClearChatAvailable => ClearChatCommand is not null;

    public bool IsConfirmingClearChat
    {
        get => _isConfirmingClearChat;
        private set => SetProperty(ref _isConfirmingClearChat, value);
    }

    public ICommand RequestClearChatCommand => _requestClearChatCommand;

    public ICommand CancelClearChatCommand => _cancelClearChatCommand;

    public ICommand ConfirmClearChatCommand => _confirmClearChatCommand;

    private void ConfirmClearChat()
    {
        IsConfirmingClearChat = false;
        if (ClearChatCommand is { } command && command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    public ConfigView? Baseline
    {
        get => _baseline;
        private set => SetProperty(ref _baseline, value);
    }

    public ConfigView? Draft
    {
        get => _draft;
        private set => SetProperty(ref _draft, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(ShowLoading));
                OnPropertyChanged(nameof(ShowLoadError));
                OnPropertyChanged(nameof(ShowContent));
                UpdateComputedState();
            }
        }
    }

    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (SetProperty(ref _isSaving, value))
            {
                UpdateComputedState();
            }
        }
    }

    public string SaveStatusText
    {
        get
        {
            if (HasSaveError || HasValidationErrors)
            {
                return "Not saved";
            }

            if (IsSaving || _debouncePending)
            {
                return "Saving...";
            }

            if (_justResetToDefaults)
            {
                return "Reset to defaults";
            }

            if (HasRestartRequired)
            {
                return "Restart needed";
            }

            if (IsGamesAndProfilesSection)
            {
                return "Use Save for profile edits";
            }

            return _hasSavedThisSession ? "Saved" : "Changes save automatically";
        }
    }

    public bool SaveStatusIsError => HasSaveError || HasValidationErrors;

    public bool HasSaveErrorBanner => HasSaveError || HasValidationErrors;

    public string SaveErrorBannerTitle => HasSaveError ? "Could not save settings" : "Changes not saved";

    public string SaveErrorBannerMessage => HasSaveError ? _saveError : FirstValidationError();

    public string SaveErrorPrimaryActionText => CanRetrySave ? "Retry" : string.Empty;

    public ICommand? SaveErrorPrimaryActionCommand => CanRetrySave ? RetrySaveCommand : null;

    private bool CanRetrySave =>
        HasSaveError
        && !IsSaving
        && Draft is not null
        && Baseline is not null
        && !HasValidationErrors
        && !IsAnyHotkeyRecording;

    private bool IsAnyHotkeyRecording => Recorder.IsRecording || ControllerRecorder.IsRecording;

    private bool CanRevert =>
        Draft is not null
        && Baseline is not null
        && (IsDirty || HasSaveError || HasValidationErrors);

    public string LoadError
    {
        get => _loadError;
        private set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _loadError, next))
            {
                OnPropertyChanged(nameof(HasLoadError));
                OnPropertyChanged(nameof(ShowLoading));
                OnPropertyChanged(nameof(ShowLoadError));
                OnPropertyChanged(nameof(ShowContent));
                UpdateComputedState();
            }
        }
    }

    public bool HasLoadError => _loadError.Length > 0;

    public bool ShowLoading => IsLoading && !HasLoadError;

    public bool ShowLoadError => HasLoadError && !IsLoading;

    public bool ShowContent => !IsLoading && !HasLoadError && Draft is not null && Baseline is not null;

    public string SaveError
    {
        get => _saveError;
        private set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _saveError, next))
            {
                OnPropertyChanged(nameof(HasSaveError));
                RaiseSaveStatusProperties();
            }
        }
    }

    public bool HasSaveError => _saveError.Length > 0;

    public IReadOnlyList<string> RestartRequired
    {
        get => _restartRequired;
        private set
        {
            IReadOnlyList<string> next = value ?? [];
            if (SetProperty(ref _restartRequired, next))
            {
                OnPropertyChanged(nameof(HasRestartRequired));
                OnPropertyChanged(nameof(RestartRequiredText));
                RaiseSaveStatusProperties();
            }
        }
    }

    public bool HasRestartRequired => _restartRequired.Count > 0;

    public string RestartRequiredText => HasRestartRequired
        ? $"Restart Backseat to apply: {string.Join(", ", _restartRequired.Select(DescribeRestartKey))}"
        : string.Empty;

    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (SetProperty(ref _isDirty, value))
            {
                RaiseSaveStatusProperties();
            }
        }
    }

    public bool CanSave
    {
        get => _canSave;
        private set => SetProperty(ref _canSave, value);
    }

    public bool HasValidationErrors
    {
        get => _hasValidationErrors;
        private set
        {
            if (SetProperty(ref _hasValidationErrors, value))
            {
                RaiseSaveStatusProperties();
            }
        }
    }

    public bool AreLegacyTurnLimitsVisible => Draft is not null && !Draft.Llm.AutoCompact;

    public bool AreAutoCompactThresholdsVisible => Draft is not null && Draft.Llm.AutoCompact;

    // ----- Audio & Chimes -----

    public string RecordingMode
    {
        get => Draft?.Audio.RecordingMode ?? "hold";
        set
        {
            if (Draft is null)
            {
                return;
            }

            string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (normalized is not ("hold" or "tap_silence" or "open_mic"))
            {
                return;
            }

            _serverRecordingModeError = null;
            if (string.Equals(Draft.Audio.RecordingMode, normalized, StringComparison.Ordinal))
            {
                RefreshErrors();
                TriggerVadWarmup();
                return;
            }

            Draft.Audio.RecordingMode = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RecordingModeDescription));
            OnPropertyChanged(nameof(ShowSilenceSettings));
            OnPropertyChanged(nameof(ShowRmsThresholdSettings));
            OnPropertyChanged(nameof(ShowVadThresholdSettings));
            OnPropertyChanged(nameof(ShowVadThresholdMarker));
            OnPropertyChanged(nameof(ShowSilenceThresholdMarker));
            OnPropertyChanged(nameof(ShowSpeechProbabilityMeter));
            OnPropertyChanged(nameof(SilenceThresholdMarkerFraction));
            OnPropertyChanged(nameof(VadThresholdMarkerFraction));
            RefreshErrors();
            TriggerVadWarmup();
            RequestAutoSave(immediate: true);
        }
    }

    public string SilenceDetector
    {
        get => Draft?.Audio.SilenceDetector ?? "vad";
        set
        {
            if (Draft is null)
            {
                return;
            }

            string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (normalized is not ("vad" or "rms"))
            {
                return;
            }

            _serverSilenceDetectorError = null;
            if (string.Equals(Draft.Audio.SilenceDetector, normalized, StringComparison.Ordinal))
            {
                RefreshErrors();
                TriggerVadWarmup();
                return;
            }

            Draft.Audio.SilenceDetector = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SilenceDetectorToolTip));
            OnPropertyChanged(nameof(ShowSilenceSettings));
            OnPropertyChanged(nameof(ShowRmsThresholdSettings));
            OnPropertyChanged(nameof(ShowVadThresholdSettings));
            OnPropertyChanged(nameof(ShowVadThresholdMarker));
            OnPropertyChanged(nameof(ShowSilenceThresholdMarker));
            OnPropertyChanged(nameof(ShowSpeechProbabilityMeter));
            OnPropertyChanged(nameof(SilenceThresholdMarkerFraction));
            OnPropertyChanged(nameof(VadThresholdMarkerFraction));
            NotifyVadStatusIfChanged();
            RefreshErrors();
            TriggerVadWarmup();
            RequestAutoSave(immediate: true);
        }
    }

    public bool ShowSilenceSettings => Draft is not null
        && (string.Equals(Draft.Audio.RecordingMode, "tap_silence", StringComparison.Ordinal)
            || string.Equals(Draft.Audio.RecordingMode, "open_mic", StringComparison.Ordinal));

    public bool ShowRmsThresholdSettings =>
        ShowSilenceSettings && string.Equals(Draft?.Audio.SilenceDetector, "rms", StringComparison.Ordinal);

    public bool ShowVadThresholdSettings =>
        ShowSilenceSettings && string.Equals(Draft?.Audio.SilenceDetector, "vad", StringComparison.Ordinal);

    public string VadThresholdText
    {
        get => _vadThresholdText;
        set
        {
            string text = value ?? string.Empty;
            if (string.Equals(_vadThresholdText, text, StringComparison.Ordinal))
            {
                return;
            }

            _vadThresholdText = text;
            OnPropertyChanged();
            if (Draft is not null)
            {
                _serverVadThresholdError = null;
                if (TryParseInvariantDouble(text, out double parsed) && parsed >= 0.1 && parsed <= 0.95)
                {
                    _vadThresholdParseError = null;
                    Draft.Audio.VadThreshold = parsed;
                    OnPropertyChanged(nameof(VadThresholdValue));
                    OnPropertyChanged(nameof(VadThresholdLabel));
                    OnPropertyChanged(nameof(VadThresholdMarkerFraction));
                }
                else
                {
                    _vadThresholdParseError = "Enter probability between 0.1 and 0.95.";
                }
            }

            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    public double VadThresholdValue
    {
        get => Draft?.Audio.VadThreshold ?? 0.5;
        set
        {
            if (Draft is null)
            {
                return;
            }

            double next = double.IsFinite(value) ? Math.Clamp(value, 0.10, 0.95) : Draft.Audio.VadThreshold;
            next = Math.Round(next, 2);
            if (Math.Abs(Draft.Audio.VadThreshold - next) < 1e-9)
            {
                return;
            }

            _serverVadThresholdError = null;
            _vadThresholdParseError = null;
            Draft.Audio.VadThreshold = next;
            _vadThresholdText = next.ToString("0.##", CultureInfo.InvariantCulture);
            OnPropertyChanged(nameof(VadThresholdText));
            OnPropertyChanged(nameof(VadThresholdValue));
            OnPropertyChanged(nameof(VadThresholdLabel));
            OnPropertyChanged(nameof(VadThresholdMarkerFraction));
            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    public string VadThresholdLabel
    {
        get
        {
            double value = Draft?.Audio.VadThreshold ?? 0.5;
            if (value <= 0.35)
            {
                return "Low";
            }

            if (value >= 0.70)
            {
                return "Strict";
            }

            return "Balanced";
        }
    }

    public double VadThresholdMarkerFraction => Math.Clamp(Draft?.Audio.VadThreshold ?? 0.5, 0.0, 1.0);

    public bool ShowVadThresholdMarker => ShowVadThresholdSettings;

    public bool IsVadReady => _vad?.IsReady == true;

    public bool IsVadDownloading => !IsVadReady && (_vadWarmupInFlight || _vadRetryInFlight);

    public bool IsVadUnavailable => !IsVadReady && !IsVadDownloading;

    public bool ShowVadRetryButton => IsVadUnavailable;

    public bool CanRetryVadWarmup =>
        IsVadUnavailable && (_vad is not null || _orchestrator is not null);

    public string VadStatusText => IsVadReady
        ? VadReadyStatusText
        : IsVadDownloading
            ? VadDownloadingStatusText
            : VadUnavailableStatusText;

    public UiState VadStatusDotState => IsVadReady
        ? UiState.Ready
        : IsVadDownloading
            ? UiState.Starting
            : UiState.Thinking;

    public string? VadLastError
    {
        get
        {
            if (IsVadReady)
            {
                return null;
            }

            string? raw = _orchestrator?.LastError;
            if (string.IsNullOrWhiteSpace(raw))
            {
                raw = _localVadError;
            }

            return SanitizeVadError(raw);
        }
    }

    public string SilenceStopMsText
    {
        get => _silenceStopMsText;
        set
        {
            string text = value ?? string.Empty;
            if (string.Equals(_silenceStopMsText, text, StringComparison.Ordinal))
            {
                return;
            }

            _silenceStopMsText = text;
            OnPropertyChanged();
            if (Draft is not null)
            {
                _serverSilenceStopError = null;
                if (TryParseBoundedInt(text, 300, 5000, out int parsed))
                {
                    _silenceStopParseError = null;
                    Draft.Audio.SilenceStopMs = parsed;
                }
                else
                {
                    _silenceStopParseError = "Enter milliseconds between 300 and 5000.";
                }
            }

            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    public string SilenceThresholdRmsText
    {
        get => _silenceThresholdRmsText;
        set
        {
            string text = value ?? string.Empty;
            if (string.Equals(_silenceThresholdRmsText, text, StringComparison.Ordinal))
            {
                return;
            }

            _silenceThresholdRmsText = text;
            OnPropertyChanged();
            if (Draft is not null)
            {
                _serverSilenceThresholdError = null;
                if (TryParseInvariantDouble(text, out double parsed) && parsed >= 0.001 && parsed <= 0.2)
                {
                    _silenceThresholdParseError = null;
                    Draft.Audio.SilenceThresholdRms = parsed;
                    OnPropertyChanged(nameof(SilenceThresholdMarkerFraction));
                }
                else
                {
                    _silenceThresholdParseError = "Enter RMS between 0.001 and 0.2.";
                }
            }

            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    public string MinSpeechMsText
    {
        get => _minSpeechMsText;
        set
        {
            string text = value ?? string.Empty;
            if (string.Equals(_minSpeechMsText, text, StringComparison.Ordinal))
            {
                return;
            }

            _minSpeechMsText = text;
            OnPropertyChanged();
            if (Draft is not null)
            {
                _serverMinSpeechError = null;
                if (TryParseBoundedInt(text, 50, 3000, out int parsed))
                {
                    _minSpeechParseError = null;
                    Draft.Audio.MinSpeechMs = parsed;
                }
                else
                {
                    _minSpeechParseError = "Enter milliseconds between 50 and 3000.";
                }
            }

            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    public string NoSpeechTimeoutMsText
    {
        get => _noSpeechTimeoutMsText;
        set
        {
            string text = value ?? string.Empty;
            if (string.Equals(_noSpeechTimeoutMsText, text, StringComparison.Ordinal))
            {
                return;
            }

            _noSpeechTimeoutMsText = text;
            OnPropertyChanged();
            if (Draft is not null)
            {
                _serverNoSpeechError = null;
                if (TryParseBoundedInt(text, 1000, 30000, out int parsed))
                {
                    _noSpeechTimeoutParseError = null;
                    Draft.Audio.NoSpeechTimeoutMs = parsed;
                }
                else
                {
                    _noSpeechTimeoutParseError = "Enter milliseconds between 1000 and 30000.";
                }
            }

            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    public string InputDevice
    {
        get => Draft?.Audio.InputDevice ?? string.Empty;
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = value ?? string.Empty;
            if (string.Equals(Draft.Audio.InputDevice, next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.Audio.InputDevice = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedInputDevice));
            OnPropertyChanged(nameof(VoiceAudioSummaryText));
            UpdateComputedState();
            RequestAutoSave(immediate: true);
        }
    }

    public string SelectedInputDevice
    {
        get
        {
            string device = Draft?.Audio.InputDevice ?? string.Empty;
            return device.Length == 0 ? DefaultDeviceSentinel : device;
        }
        set
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            string next = string.Equals(value, DefaultDeviceSentinel, StringComparison.Ordinal)
                ? string.Empty
                : value;
            InputDevice = next;
        }
    }

    public string OutputDevice
    {
        get => Draft?.Audio.OutputDevice ?? string.Empty;
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = value ?? string.Empty;
            if (string.Equals(Draft.Audio.OutputDevice, next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.Audio.OutputDevice = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedOutputDevice));
            UpdateComputedState();
            RequestAutoSave(immediate: true);
        }
    }

    public string SelectedOutputDevice
    {
        get
        {
            string device = Draft?.Audio.OutputDevice ?? string.Empty;
            return device.Length == 0 ? DefaultDeviceSentinel : device;
        }
        set
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            string next = string.Equals(value, DefaultDeviceSentinel, StringComparison.Ordinal)
                ? string.Empty
                : value;
            OutputDevice = next;
        }
    }

    public bool ChimesEnabled
    {
        get => Draft?.Audio.ChimesEnabled ?? true;
        set
        {
            if (Draft is null || Draft.Audio.ChimesEnabled == value)
            {
                return;
            }

            Draft.Audio.ChimesEnabled = value;
            OnPropertyChanged();
            UpdateComputedState();
            RequestAutoSave(immediate: true);
        }
    }

    public bool MuteVoiceReplies
    {
        get => Draft?.Audio.TtsMuted ?? false;
        set
        {
            if (Draft is null || Draft.Audio.TtsMuted == value)
            {
                return;
            }

            Draft.Audio.TtsMuted = value;
            _serverTtsMutedError = null;
            OnPropertyChanged();
            RefreshErrors();
            RequestAutoSave(immediate: true);
        }
    }

    public double ChimesVolumePercent
    {
        get => _chimesVolumePercent;
        set
        {
            double clamped = double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0;
            double rounded = Math.Round(clamped, MidpointRounding.AwayFromZero);
            if (Draft is null)
            {
                if (SetProperty(ref _chimesVolumePercent, rounded))
                {
                    OnPropertyChanged(nameof(ChimesVolumeLabel));
                }

                return;
            }

            if (Math.Abs(_chimesVolumePercent - rounded) < 1e-9
                && Math.Abs(Draft.Audio.ChimesVolume - (rounded / 100.0)) < 1e-12)
            {
                return;
            }

            _chimesVolumePercent = rounded;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChimesVolumeLabel));
            Draft.Audio.ChimesVolume = rounded / 100.0;
            UpdateComputedState();
            RequestAutoSave(immediate: false);
        }
    }

    public string ChimesVolumeLabel => _chimesVolumePercent.ToString("0", CultureInfo.InvariantCulture) + "%";

    public double TtsVolumePercent
    {
        get => _ttsVolumePercent;
        set
        {
            double clamped = double.IsFinite(value) ? Math.Clamp(value, 0, 200) : 0;
            double rounded = Math.Round(clamped, MidpointRounding.AwayFromZero);
            if (Draft is null)
            {
                if (SetProperty(ref _ttsVolumePercent, rounded))
                {
                    OnPropertyChanged(nameof(TtsVolumeLabel));
                }

                return;
            }

            if (Math.Abs(_ttsVolumePercent - rounded) < 1e-9
                && Math.Abs(Draft.Tts.Volume - (rounded / 100.0)) < 1e-12)
            {
                return;
            }

            _ttsVolumePercent = rounded;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TtsVolumeLabel));
            Draft.Tts.Volume = rounded / 100.0;
            UpdateComputedState();
            RequestAutoSave(immediate: false);
        }
    }

    public string TtsVolumeLabel
    {
        get
        {
            int percent = (int)Math.Round(_ttsVolumePercent, MidpointRounding.AwayFromZero);
            if (percent <= 0)
            {
                return "Muted (0%)";
            }

            string text = percent.ToString(CultureInfo.InvariantCulture) + "%";
            return percent > 100 ? text + " (Boost)" : text;
        }
    }

    // ----- Audio test -----

    public bool IsMicTesting
    {
        get => _isMicTesting;
        private set
        {
            if (SetProperty(ref _isMicTesting, value))
            {
                OnPropertyChanged(nameof(MicTestButtonLabel));
                OnPropertyChanged(nameof(ShowMicTestMeter));
                OnPropertyChanged(nameof(ShowSpeechProbabilityMeter));
            }
        }
    }

    public string MicTestButtonLabel => IsMicTesting ? "Stop" : "Test mic";

    public double MicTestLevel
    {
        get => _micTestLevel;
        private set
        {
            if (SetProperty(ref _micTestLevel, value))
            {
                OnPropertyChanged(nameof(MicTestBarFraction));
            }
        }
    }

    public string MicTestLevelText
    {
        get => _micTestLevelText;
        private set => SetProperty(ref _micTestLevelText, value);
    }

    public double MicTestBarFraction => Math.Clamp(_micTestLevel / 0.2, 0.0, 1.0);

    public string MicTestSpeechProbabilityText => _micTestSpeechProbability is float probability
        ? $"Speech probability: {Math.Round(probability * 100f).ToString("0", CultureInfo.InvariantCulture)}%"
        : "Speech probability: --";

    public double SpeechProbabilityBarFraction => Math.Clamp(_micTestSpeechProbability ?? 0f, 0f, 1f);

    public bool HasMicTestSpeechProbability => _micTestSpeechProbability.HasValue;

    public bool ShowSpeechProbabilityMeter =>
        ShowVadThresholdSettings && IsMicTesting && HasMicTestSpeechProbability;

    public bool ShowMicTestMeter => IsMicTesting || HasAudioTestError;

    public bool ShowSilenceThresholdMarker => ShowRmsThresholdSettings;

    public double SilenceThresholdMarkerFraction =>
        Math.Clamp((Draft?.Audio.SilenceThresholdRms ?? 0.015) / 0.2, 0.0, 1.0);

    public string? AudioTestError
    {
        get => _audioTestError;
        private set
        {
            string? next = string.IsNullOrWhiteSpace(value) ? null : value;
            if (SetProperty(ref _audioTestError, next))
            {
                OnPropertyChanged(nameof(HasAudioTestError));
                OnPropertyChanged(nameof(ShowMicTestMeter));
            }
        }
    }

    public bool HasAudioTestError => !string.IsNullOrEmpty(_audioTestError);

    public bool IsTestingVoice
    {
        get => _isTestingVoice;
        private set
        {
            if (SetProperty(ref _isTestingVoice, value))
            {
                OnPropertyChanged(nameof(VoiceTestButtonLabel));
                OnPropertyChanged(nameof(VoicePreviewHint));
                _toggleVoiceTestCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    public string VoiceTestButtonLabel => IsTestingVoice ? "Stop test" : "Test voice";

    public string VoicePreviewStatus
    {
        get => _voicePreviewStatus;
        private set
        {
            string next = value ?? string.Empty;
            if (SetProperty(ref _voicePreviewStatus, next))
            {
                OnPropertyChanged(nameof(HasVoicePreviewStatus));
            }
        }
    }

    public bool HasVoicePreviewStatus => _voicePreviewStatus.Length > 0;

    public string? VoicePreviewError
    {
        get => _voicePreviewError;
        private set
        {
            string? next = string.IsNullOrWhiteSpace(value) ? null : value;
            if (SetProperty(ref _voicePreviewError, next))
            {
                OnPropertyChanged(nameof(HasVoicePreviewError));
            }
        }
    }

    public bool HasVoicePreviewError => !string.IsNullOrEmpty(_voicePreviewError);

    public bool CanTestVoice
    {
        get
        {
            if (_voicePreview?.CanPreview != true
                || Draft is null
                || IsLoading
                || HasLoadError)
            {
                return false;
            }

            string engine = TtsEngine;
            if (TtsEngineCatalog.SupportsSpeed(engine) && TtsSpeedError is not null)
            {
                return false;
            }

            if (_downloadableEngines.TryGetValue(engine, out DownloadableEngineState? state)
                && state.Manager is not null
                && (!state.Row.IsReady || state.Row.IsSidecarMissing))
            {
                return false;
            }

            if (CurrentTtsWarmupError(engine) is not null)
            {
                return false;
            }

            return !string.IsNullOrWhiteSpace(ActiveTtsVoice);
        }
    }

    public string VoicePreviewHint
    {
        get
        {
            if (CanTestVoice || IsTestingVoice)
            {
                return string.Empty;
            }

            if (_voicePreview is null)
            {
                return "Voice preview is unavailable.";
            }

            if (IsLoading || HasLoadError || Draft is null)
            {
                return "Voice engine is still loading...";
            }

            string engine = TtsEngine;
            if (_downloadableEngines.TryGetValue(engine, out DownloadableEngineState? state)
                && state.Manager is not null)
            {
                string shortName = ShortEngineLabel(engine);
                if (state.Row.IsDownloading)
                {
                    return $"Downloading {shortName}...";
                }

                if (!state.Row.IsReady)
                {
                    return $"Download {shortName} first to preview voices.";
                }

                if (state.Row.IsSidecarMissing)
                {
                    return "Studio Natural needs extra setup before voice preview. Open Setup steps on its engine row.";
                }
            }

            if (TtsEngineCatalog.SupportsSpeed(engine) && TtsSpeedError is not null)
            {
                return "Fix TTS speed to preview.";
            }

            if (string.IsNullOrWhiteSpace(ActiveTtsVoice))
            {
                return "Pick a voice to preview.";
            }

            if (CurrentTtsWarmupError(engine) is string warmupError)
            {
                return $"Voice engine failed to start: {warmupError}";
            }

            if (_voicePreview.CanPreview != true)
            {
                return "Voice engine is still loading...";
            }

            return "Voice engine is still loading...";
        }
    }

    private string? CurrentTtsWarmupError(string engine)
    {
        EngineStatus? live = Engine;
        if (live is null || string.IsNullOrWhiteSpace(live.TtsWarmupError))
        {
            return null;
        }

        return string.Equals(
            TtsEngineCatalog.NormalizeKey(live.TtsEngine),
            TtsEngineCatalog.NormalizeKey(engine),
            StringComparison.Ordinal)
            ? live.TtsWarmupError.Trim()
            : null;
    }

    public bool IsPlayingTestChime
    {
        get => _isPlayingTestChime;
        private set
        {
            if (SetProperty(ref _isPlayingTestChime, value))
            {
                _playTestChimeCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    // ----- Live & Tray -----

    public IReadOnlyList<ThemeOptionViewModel> ThemeOptions => _themeOptions;

    public string SelectedThemeKey
    {
        get
        {
            string normalized = ThemeCatalog.NormalizeTheme(Draft?.Ui.Theme);
            return ThemeCatalog.IsKnownTheme(normalized) ? normalized : ThemeCatalog.DefaultTheme;
        }
        set
        {
            if (Draft is null)
            {
                return;
            }

            string normalized = ThemeCatalog.NormalizeTheme(value);
            string next = ThemeCatalog.IsKnownTheme(normalized) ? normalized : ThemeCatalog.DefaultTheme;
            string current = ThemeCatalog.NormalizeTheme(Draft.Ui.Theme);
            if (string.Equals(current, next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.Ui.Theme = next;
            SyncThemeOptionSelection(next);
            ThemePaletteService.ApplyTheme(next);
            OnPropertyChanged();
            RequestAutoSave(immediate: true);
            RefreshFeedbackPreviewIfOpen();
        }
    }

    public bool SpeakTypedReplies
    {
        get => Draft?.Ui.SpeakTypedReplies ?? false;
        set
        {
            if (Draft is null || Draft.Ui.SpeakTypedReplies == value)
            {
                return;
            }

            Draft.Ui.SpeakTypedReplies = value;
            _serverSpeakTypedRepliesError = null;
            OnPropertyChanged();
            RefreshErrors();
            RequestAutoSave(immediate: true);
        }
    }

    public bool MinimizeToTray
    {
        get => Draft?.Ui.MinimizeToTray ?? false;
        set
        {
            if (Draft is null || Draft.Ui.MinimizeToTray == value)
            {
                return;
            }

            Draft.Ui.MinimizeToTray = value;
            _serverMinimizeToTrayError = null;
            OnPropertyChanged();
            RefreshErrors();
            RequestAutoSave(immediate: true);
        }
    }

    public bool CloseToTray
    {
        get => Draft?.Ui.CloseToTray ?? false;
        set
        {
            if (Draft is null || Draft.Ui.CloseToTray == value)
            {
                return;
            }

            Draft.Ui.CloseToTray = value;
            _serverCloseToTrayError = null;
            OnPropertyChanged();
            RefreshErrors();
            RequestAutoSave(immediate: true);
        }
    }

    // ----- Model & Session -----

    public string Model
    {
        get => Draft?.Llm.Model ?? string.Empty;
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = value ?? string.Empty;
            if (string.Equals(Draft.Llm.Model, next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.Llm.Model = next;
            _serverModelError = null;
            _serverEffortError = null;
            if (ClearIncompatibleEffort())
            {
                OnPropertyChanged(nameof(Effort));
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedModelPreset));
            OnPropertyChanged(nameof(SelectedModelPresetOption));
            OnPropertyChanged(nameof(ModelDisplayText));
            OnPropertyChanged(nameof(IsModelDefaultPlaceholder));
            OnPropertyChanged(nameof(IsEffortEditable));
            OnPropertyChanged(nameof(AiModelSummaryText));
            RefreshErrors();
            bool catalogSelected = _modelPresetOptions.Any(
                option => string.Equals(option.Value, next, StringComparison.Ordinal));
            RequestAutoSave(immediate: catalogSelected);
            RefreshFeedbackPreviewIfOpen();
        }
    }

    public string ModelDisplayText
    {
        get
        {
            if (SelectedModelPresetOption is { } option)
            {
                return option.Label;
            }

            string model = Model;
            return model.Length > 0 ? model : DefaultModelPlaceholder;
        }
    }

    public bool IsModelDefaultPlaceholder =>
        SelectedModelPresetOption is null && Model.Length == 0;

    public SettingOption? SelectedModelPresetOption
    {
        get
        {
            string model = Model;
            foreach (SettingOption option in _modelPresetOptions)
            {
                if (string.Equals(option.Value, model, StringComparison.Ordinal))
                {
                    return option;
                }
            }

            return null;
        }
        set
        {
            if (value is not null && !string.Equals(value.Value, Model, StringComparison.Ordinal))
            {
                SelectedModelPreset = value.Value;
            }
        }
    }

    public string? SelectedModelPreset
    {
        get
        {
            string model = Model;
            foreach (SettingOption option in LlmModelCatalog.OptionsFor(Provider, CurrentModelDiscoverySnapshot))
            {
                if (string.Equals(option.Value, model, StringComparison.Ordinal))
                {
                    return option.Value;
                }
            }

            return null;
        }
        set
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            if (value != Model)
            {
                Model = value;
            }
            else if (ClearIncompatibleEffort())
            {
                OnPropertyChanged(nameof(Effort));
                RefreshErrors();
            }
            else
            {
                return;
            }

            OnPropertyChanged(nameof(IsEffortEditable));
            RequestAutoSave(immediate: true);
        }
    }

    public bool IsEffortEditable =>
        !(IsAgyProvider && LlmModelCatalog.HasEffortSuffix(Model));

    public string? ModelError
    {
        get => _modelError;
        private set => SetProperty(ref _modelError, value);
    }

    public string? EffortError
    {
        get => _effortError;
        private set => SetProperty(ref _effortError, value);
    }

    public string? ScreenMaxWidthError
    {
        get => _screenMaxWidthError;
        private set => SetProperty(ref _screenMaxWidthError, value);
    }

    public int ScreenMaxWidth
    {
        get => Draft?.Screen.MaxWidth ?? ScreenResolutionCatalog.DefaultMaxWidth;
        set
        {
            if (Draft is null || !ScreenResolutionCatalog.IsValidMaxWidth(value))
            {
                return;
            }

            if (Draft.Screen.MaxWidth == value)
            {
                return;
            }

            Draft.Screen.MaxWidth = value;
            _serverScreenMaxWidthError = null;
            _isSettingScreenMaxWidth = true;
            try
            {
                EnsureCurrentScreenResolutionOption(value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(ScreenResolutionGuidance));
                OnPropertyChanged(nameof(ScreenResolutionSummaryText));
                RefreshErrors();
                RequestAutoSave(immediate: true);
            }
            finally
            {
                _isSettingScreenMaxWidth = false;
            }
        }
    }

    public string ScreenResolutionGuidance => ScreenResolutionCatalog.GuidanceForMaxWidth(ScreenMaxWidth);

    public string ScreenResolutionSummaryText => ScreenResolutionCatalog.DescribeMaxWidth(ScreenMaxWidth);

    private bool IsAgyProvider => string.Equals(
        LlmProviderCatalog.NormalizeKey(Draft?.Llm.Provider ?? Provider),
        LlmProviderCatalog.Agy,
        StringComparison.Ordinal);

    private bool ClearIncompatibleEffort()
    {
        if (Draft is null
            || !IsAgyProvider
            || !LlmModelCatalog.HasEffortSuffix(Draft.Llm.Model)
            || string.IsNullOrEmpty(Draft.Llm.Effort))
        {
            return false;
        }

        Draft.Llm.Effort = string.Empty;
        return true;
    }

    public string Effort
    {
        get => Draft?.Llm.Effort ?? string.Empty;
        set
        {
            if (Draft is null)
            {
                return;
            }

            string raw = value ?? string.Empty;
            string trimmed = raw.Trim().ToLowerInvariant();
            string next = LlmModelCatalog.EffortOptions.Any(
                option => string.Equals(option.Value, trimmed, StringComparison.Ordinal))
                ? trimmed
                : raw;
            if (IsAgyProvider && LlmModelCatalog.HasEffortSuffix(Model) && next.Length > 0)
            {
                next = string.Empty;
            }

            if (string.Equals(Draft.Llm.Effort, next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.Llm.Effort = next;
            _serverEffortError = null;
            OnPropertyChanged();
            RefreshErrors();
            RequestAutoSave(immediate: true);
        }
    }

    public bool AutoCompact
    {
        get => Draft?.Llm.AutoCompact ?? true;
        set
        {
            if (Draft is null || Draft.Llm.AutoCompact == value)
            {
                return;
            }

            Draft.Llm.AutoCompact = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AreLegacyTurnLimitsVisible));
            OnPropertyChanged(nameof(AreAutoCompactThresholdsVisible));
            RefreshErrors();
            RequestAutoSave(immediate: true);
            RefreshFeedbackPreviewIfOpen();
        }
    }

    public string MaxTurnsText
    {
        get => _maxTurnsText;
        set
        {
            string text = value ?? string.Empty;
            if (string.Equals(_maxTurnsText, text, StringComparison.Ordinal))
            {
                return;
            }

            _maxTurnsText = text;
            OnPropertyChanged();
            if (Draft is not null)
            {
                _serverMaxTurnsError = null;
                if (TryParseWholeNumber(text, 0, out int parsed))
                {
                    _maxTurnsParseError = null;
                    Draft.Llm.MaxTurns = parsed;
                }
                else
                {
                    _maxTurnsParseError = "Enter a whole number for Max turns.";
                }
            }

            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    public string IdleResetSecondsText
    {
        get => _idleResetSecondsText;
        set
        {
            string text = value ?? string.Empty;
            if (string.Equals(_idleResetSecondsText, text, StringComparison.Ordinal))
            {
                return;
            }

            _idleResetSecondsText = text;
            OnPropertyChanged();
            if (Draft is not null)
            {
                _serverIdleResetError = null;
                if (TryParseWholeNumber(text, 0, out int parsed))
                {
                    _idleResetParseError = null;
                    Draft.Llm.IdleResetSeconds = parsed;
                }
                else
                {
                    _idleResetParseError = "Enter a whole number for Idle reset.";
                }
            }

            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    public string CompactAtTurnsText
    {
        get => _compactAtTurnsText;
        set
        {
            string text = value ?? string.Empty;
            if (string.Equals(_compactAtTurnsText, text, StringComparison.Ordinal))
            {
                return;
            }

            _compactAtTurnsText = text;
            OnPropertyChanged();
            if (Draft is not null)
            {
                _serverCompactAtError = null;
                if (TryParseWholeNumber(text, 2, out int parsed))
                {
                    _compactAtParseError = null;
                    Draft.Llm.CompactAtTurns = parsed;
                }
                else
                {
                    _compactAtParseError = "Enter a whole number for Compact after turns.";
                }
            }

            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    public string CompactIdleSecondsText
    {
        get => _compactIdleSecondsText;
        set
        {
            string text = value ?? string.Empty;
            if (string.Equals(_compactIdleSecondsText, text, StringComparison.Ordinal))
            {
                return;
            }

            _compactIdleSecondsText = text;
            OnPropertyChanged();
            if (Draft is not null)
            {
                _serverCompactIdleError = null;
                if (TryParseWholeNumber(text, 0, out int parsed))
                {
                    _compactIdleParseError = null;
                    Draft.Llm.CompactIdleSeconds = parsed;
                }
                else
                {
                    _compactIdleParseError = "Enter a whole number for Compact after idle.";
                }
            }

            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    public bool CompactPrewarm
    {
        get => Draft?.Llm.CompactPrewarm ?? true;
        set
        {
            if (Draft is null || Draft.Llm.CompactPrewarm == value)
            {
                return;
            }

            Draft.Llm.CompactPrewarm = value;
            OnPropertyChanged();
            UpdateComputedState();
            RequestAutoSave(immediate: true);
        }
    }

    public IReadOnlyList<TtsEngineDescriptor> TtsEngineOptions => TtsEngineCatalog.Engines;

    public ObservableCollection<TtsEngineRowViewModel> TtsEngineRows { get; } = [];

    public bool IsCompactVoiceEngineTable
    {
        get => _isCompactVoiceEngineTable;
        set
        {
            if (!SetProperty(ref _isCompactVoiceEngineTable, value))
            {
                return;
            }

            foreach (TtsEngineRowViewModel row in TtsEngineRows)
            {
                row.SetCompactLayout(value);
            }
        }
    }

    public TtsEngineRowViewModel GetTtsEngineRow(string engineKey)
    {
        string normalized = TtsEngineCatalog.NormalizeKey(engineKey);
        return _ttsEngineRowsByKey[normalized];
    }

    public ICommand SelectKokoroEngineCommand => _selectKokoroEngineCommand!;

    public ICommand SelectPocketTtsEngineCommand => _selectPocketTtsEngineCommand!;

    public ICommand SelectSupertonicEngineCommand => _selectSupertonicEngineCommand!;

    public ICommand SelectZonosEngineCommand => _selectZonosEngineCommand!;

    public IReadOnlyList<VoiceOption> PocketVoiceOptions => PocketVoiceOptionList;

    public IReadOnlyList<VoiceOption> SupertonicVoiceOptions => SupertonicVoiceOptionList;

    public IReadOnlyList<VoiceOption> ZonosVoiceOptions => ZonosVoiceOptionList;

    public IReadOnlyList<SettingOption> SupertonicStepOptions => _supertonicStepOptions;

    public IReadOnlyList<SettingOption> ZonosIdleUnloadOptions => _zonosIdleUnloadOptions;

    public string ZonosBuildCommandText => TtsEngineCatalog.ZonosBuildCommand;

    public string ZonosCopyBuildCommandLabel => _zonosBuildCommandCopied ? "Copied" : "Copy command";

    public ICommand CopyZonosBuildCommandCommand => _copyZonosBuildCommandCommand!;

    public string TtsEngine
    {
        get => TtsEngineCatalog.NormalizeKey(Draft?.Tts.Engine);
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = TtsEngineCatalog.NormalizeKey(value);
            if (!TtsEngineCatalog.IsKnown(next))
            {
                return;
            }

            string current = TtsEngineCatalog.NormalizeKey(Draft.Tts.Engine);
            if (string.Equals(current, next, StringComparison.Ordinal))
            {
                return;
            }

            StopVoicePreview();
            if (TtsEngineCatalog.IsZonos(current) && !TtsEngineCatalog.IsZonos(next))
            {
                CancelZonosVoiceEnsure(clearDownloadingStatus: true);
            }

            Draft.Tts.Engine = next;
            _serverTtsEngineError = null;
            RefreshVoiceOptions(reloadCatalog: false);
            if (_downloadableEngines.ContainsKey(next))
            {
                RefreshEngineModelStatus(next);
            }

            SyncTtsEngineRowSelections();
            RaiseTtsEngineDependentProperties();
            RefreshErrors();
            RequestAutoSave(immediate: true);
            RefreshFeedbackPreviewIfOpen();
        }
    }

    public TtsEngineDescriptor SelectedTtsEngineDescriptor => TtsEngineCatalog.GetDescriptor(TtsEngine);

    public bool IsPocketTtsSelected => TtsEngineCatalog.IsPocketTts(TtsEngine);

    public bool IsSupertonicSelected => TtsEngineCatalog.IsSupertonic(TtsEngine);

    public bool IsZonosSelected => TtsEngineCatalog.IsZonos(TtsEngine);

    public bool IsKokoroTtsSelected => !IsPocketTtsSelected && !IsSupertonicSelected && !IsZonosSelected;

    public bool IsCuratedVoiceEngineSelected => IsPocketTtsSelected || IsSupertonicSelected || IsZonosSelected;

    public string CuratedVoiceAutomationName => TtsEngine switch
    {
        TtsEngineCatalog.Supertonic => "Supertonic 3 voice",
        TtsEngineCatalog.Zonos => "ZONOS3-Mini voice",
        _ => "Pocket TTS voice",
    };

    public string CuratedVoiceToolTip => TtsEngine switch
    {
        TtsEngineCatalog.Supertonic => "Pick a built-in Supertonic 3 voice",
        TtsEngineCatalog.Zonos => "Pick a built-in ZONOS3-Mini preset voice (27 preset voices)",
        _ => "Pick a built-in Pocket TTS English voice",
    };

    public string SelectedTtsEngineSystemUsageSummary => IsZonosSelected
        ? TtsEngineCatalog.ZonosSystemUsageSummary(ZonosUseGpu)
        : SelectedTtsEngineDescriptor.SystemUsage.Summary;

    public string TtsVoiceDescription => TtsEngine switch
    {
        TtsEngineCatalog.PocketTts => "Pocket TTS English voice (~6 MB downloaded once on first use).",
        TtsEngineCatalog.Supertonic => "Supertonic 3 voice (10 presets, ~0.3 MB each).",
        TtsEngineCatalog.Zonos => "ZONOS3-Mini preset voice (27 preset voices, default Savannah).",
        _ => "Kokoro voice. Pick an installed voice or type a custom ID.",
    };

    public bool IsTtsSpeedEnabled => TtsEngineCatalog.SupportsSpeed(TtsEngine);

    public string TtsSpeedDescription => IsTtsSpeedEnabled
        ? "Adjusts speaking pace for Kokoro-82M, Supertonic 3, and ZONOS3-Mini."
        : "Applies to Kokoro-82M, Supertonic 3, and ZONOS3-Mini only. Pocket TTS uses natural voice pacing.";

    public bool IsTtsDeviceEnabled => IsKokoroTtsSelected;

    public string TtsDeviceDescription => TtsEngine switch
    {
        TtsEngineCatalog.Zonos => "Applies to Kokoro-82M only. Use the ZONOS3-Mini GPU toggle above.",
        TtsEngineCatalog.PocketTts or TtsEngineCatalog.Supertonic => "Applies to Kokoro-82M only.",
        _ => "Compute device for Kokoro voice synthesis. Requires restart.",
    };

    public string PocketTtsVoice
    {
        get => TtsEngineCatalog.NormalizePocketVoice(Draft?.Tts.PocketVoice);
        set
        {
            if (Draft is null || _refreshingVoiceOptions)
            {
                return;
            }

            string next = TtsEngineCatalog.NormalizePocketVoice(value);
            string current = TtsEngineCatalog.NormalizePocketVoice(Draft.Tts.PocketVoice);
            if (string.Equals(current, next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.Tts.PocketVoice = next;
            _serverPocketTtsVoiceError = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ActiveCuratedVoiceId));
            OnPropertyChanged(nameof(ActiveTtsVoice));
            OnPropertyChanged(nameof(VoiceAudioSummaryText));
            RefreshErrors();
            RequestAutoSave(immediate: true);
            RefreshFeedbackPreviewIfOpen();
        }
    }

    public string SupertonicVoice
    {
        get => TtsEngineCatalog.NormalizeSupertonicVoice(Draft?.Tts.SupertonicVoice);
        set
        {
            if (Draft is null || _refreshingVoiceOptions)
            {
                return;
            }

            string next = TtsEngineCatalog.NormalizeSupertonicVoice(value);
            string current = TtsEngineCatalog.NormalizeSupertonicVoice(Draft.Tts.SupertonicVoice);
            if (string.Equals(current, next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.Tts.SupertonicVoice = next;
            _serverSupertonicVoiceError = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ActiveCuratedVoiceId));
            OnPropertyChanged(nameof(ActiveTtsVoice));
            OnPropertyChanged(nameof(VoiceAudioSummaryText));
            RefreshErrors();
            RequestAutoSave(immediate: true);
            RefreshFeedbackPreviewIfOpen();
        }
    }

    public int SupertonicSteps
    {
        get => TtsEngineCatalog.NormalizeSupertonicSteps(
            Draft?.Tts.SupertonicSteps ?? TtsEngineCatalog.DefaultSupertonicSteps);
        set
        {
            if (Draft is null)
            {
                return;
            }

            int next = TtsEngineCatalog.NormalizeSupertonicSteps(value);
            int current = TtsEngineCatalog.NormalizeSupertonicSteps(Draft.Tts.SupertonicSteps);
            if (current == next)
            {
                return;
            }

            Draft.Tts.SupertonicSteps = next;
            _serverSupertonicStepsError = null;
            SyncSupertonicStepOptions();
            OnPropertyChanged();
            OnPropertyChanged(nameof(SupertonicStepsOptionValue));
            RefreshErrors();
            RequestAutoSave(immediate: true);
        }
    }

    public string SupertonicStepsOptionValue
    {
        get => SupertonicSteps.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                SupertonicSteps = parsed;
            }
        }
    }

    public string? SupertonicStepsError
    {
        get => _supertonicStepsError;
        private set => SetProperty(ref _supertonicStepsError, value);
    }

    public string ZonosVoice
    {
        get => TtsEngineCatalog.NormalizeZonosVoice(Draft?.Tts.ZonosVoice);
        set
        {
            if (Draft is null || _refreshingVoiceOptions)
            {
                return;
            }

            string next = TtsEngineCatalog.NormalizeZonosVoice(value);
            string current = TtsEngineCatalog.NormalizeZonosVoice(Draft.Tts.ZonosVoice);
            if (string.Equals(current, next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.Tts.ZonosVoice = next;
            _serverZonosVoiceError = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ActiveCuratedVoiceId));
            OnPropertyChanged(nameof(ActiveTtsVoice));
            OnPropertyChanged(nameof(VoiceAudioSummaryText));
            RefreshErrors();
            RequestAutoSave(immediate: true);
            RefreshFeedbackPreviewIfOpen();
            EnsureZonosVoiceDownloadedInBackground(next);
        }
    }

    public bool ZonosUseGpu
    {
        get => Draft?.Tts.ZonosUseGpu ?? TtsEngineCatalog.DefaultZonosUseGpu;
        set
        {
            if (Draft is null || Draft.Tts.ZonosUseGpu == value)
            {
                return;
            }

            Draft.Tts.ZonosUseGpu = value;
            if (_ttsEngineRowsByKey.TryGetValue(TtsEngineCatalog.Zonos, out TtsEngineRowViewModel? zonosRow))
            {
                zonosRow.SetUseGpu(value);
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedTtsEngineSystemUsageSummary));
            OnPropertyChanged(nameof(VoiceAudioSummaryText));
            OnPropertyChanged(nameof(EngineTtsDescription));
            OnPropertyChanged(nameof(EngineComputeDevicesText));
            OnPropertyChanged(nameof(TtsActiveDeviceCaption));
            RequestAutoSave(immediate: true);
        }
    }

    public int ZonosIdleUnloadMinutes
    {
        get => TtsEngineCatalog.NormalizeZonosIdleUnloadMinutes(
            Draft?.Tts.ZonosIdleUnloadMinutes ?? TtsEngineCatalog.DefaultZonosIdleUnloadMinutes);
        set
        {
            if (Draft is null)
            {
                return;
            }

            int next = TtsEngineCatalog.NormalizeZonosIdleUnloadMinutes(value);
            int current = TtsEngineCatalog.NormalizeZonosIdleUnloadMinutes(Draft.Tts.ZonosIdleUnloadMinutes);
            if (current == next)
            {
                return;
            }

            Draft.Tts.ZonosIdleUnloadMinutes = next;
            _serverZonosIdleUnloadError = null;
            SyncZonosIdleUnloadOptions();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ZonosIdleUnloadOptionValue));
            RefreshErrors();
            RequestAutoSave(immediate: true);
        }
    }

    public string ZonosIdleUnloadOptionValue
    {
        get => ZonosIdleUnloadMinutes.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                ZonosIdleUnloadMinutes = parsed;
            }
        }
    }

    public string? ZonosIdleUnloadError
    {
        get => _zonosIdleUnloadError;
        private set => SetProperty(ref _zonosIdleUnloadError, value);
    }

    public bool IsZonosServerBinaryInstalled =>
        _zonosModelManager?.IsServerBinaryInstalled == true;

    public bool AreZonosWeightsInstalled =>
        _zonosModelManager?.AreWeightsInstalled == true
        || _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].IsReady;

    public bool ShowZonosOptionsCard => IsZonosSelected;

    public string ActiveCuratedVoiceId
    {
        get => _refreshingVoiceOptions ? string.Empty : TtsEngine switch
        {
            TtsEngineCatalog.Supertonic => SupertonicVoice,
            TtsEngineCatalog.Zonos => ZonosVoice,
            _ => PocketTtsVoice,
        };
        set
        {
            if (Draft is null || _refreshingVoiceOptions || string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (IsSupertonicSelected)
            {
                SupertonicVoice = value;
            }
            else if (IsZonosSelected)
            {
                ZonosVoice = value;
            }
            else if (IsPocketTtsSelected)
            {
                PocketTtsVoice = value;
            }
        }
    }

    public string ActiveTtsVoice => TtsEngine switch
    {
        TtsEngineCatalog.PocketTts => PocketTtsVoice,
        TtsEngineCatalog.Supertonic => SupertonicVoice,
        TtsEngineCatalog.Zonos => ZonosVoice,
        _ => TtsVoice,
    };

    public bool ShowPocketTtsStatusPanel => IsPocketTtsSelected;

    public TtsEngineDownloadState PocketTtsDownloadState =>
        _ttsEngineRowsByKey[TtsEngineCatalog.PocketTts].DownloadState;

    public bool IsPocketTtsNotDownloaded => _ttsEngineRowsByKey[TtsEngineCatalog.PocketTts].IsNotDownloaded;

    public bool IsPocketTtsDownloading => _ttsEngineRowsByKey[TtsEngineCatalog.PocketTts].IsDownloading;

    public bool IsPocketTtsReady => _ttsEngineRowsByKey[TtsEngineCatalog.PocketTts].IsReady;

    public bool IsPocketTtsError => _ttsEngineRowsByKey[TtsEngineCatalog.PocketTts].IsError;

    public double PocketTtsDownloadProgressFraction =>
        _ttsEngineRowsByKey[TtsEngineCatalog.PocketTts].DownloadProgressFraction;

    public int PocketTtsDownloadPercent =>
        _ttsEngineRowsByKey[TtsEngineCatalog.PocketTts].DownloadPercent;

    public string PocketTtsDownloadButtonLabel =>
        _ttsEngineRowsByKey[TtsEngineCatalog.PocketTts].DownloadButtonLabel;

    public string PocketTtsStatusText =>
        _ttsEngineRowsByKey[TtsEngineCatalog.PocketTts].StatusText;

    public bool CanDownloadPocketTts => _ttsEngineRowsByKey[TtsEngineCatalog.PocketTts].CanDownload;

    public bool CanCancelPocketTtsDownload => _ttsEngineRowsByKey[TtsEngineCatalog.PocketTts].CanCancelDownload;

    public AsyncRelayCommand DownloadPocketTtsCommand => _downloadPocketTtsCommand!;

    public ICommand CancelPocketTtsDownloadCommand => _cancelPocketTtsDownloadCommand!;

    public TtsEngineDownloadState SupertonicDownloadState =>
        _ttsEngineRowsByKey[TtsEngineCatalog.Supertonic].DownloadState;

    public bool IsSupertonicNotDownloaded => _ttsEngineRowsByKey[TtsEngineCatalog.Supertonic].IsNotDownloaded;

    public bool IsSupertonicDownloading => _ttsEngineRowsByKey[TtsEngineCatalog.Supertonic].IsDownloading;

    public bool IsSupertonicReady => _ttsEngineRowsByKey[TtsEngineCatalog.Supertonic].IsReady;

    public bool IsSupertonicError => _ttsEngineRowsByKey[TtsEngineCatalog.Supertonic].IsError;

    public double SupertonicDownloadProgressFraction =>
        _ttsEngineRowsByKey[TtsEngineCatalog.Supertonic].DownloadProgressFraction;

    public int SupertonicDownloadPercent =>
        _ttsEngineRowsByKey[TtsEngineCatalog.Supertonic].DownloadPercent;

    public string SupertonicDownloadButtonLabel =>
        _ttsEngineRowsByKey[TtsEngineCatalog.Supertonic].DownloadButtonLabel;

    public string SupertonicStatusText =>
        _ttsEngineRowsByKey[TtsEngineCatalog.Supertonic].StatusText;

    public bool CanDownloadSupertonic => _ttsEngineRowsByKey[TtsEngineCatalog.Supertonic].CanDownload;

    public bool CanCancelSupertonicDownload => _ttsEngineRowsByKey[TtsEngineCatalog.Supertonic].CanCancelDownload;

    public AsyncRelayCommand DownloadSupertonicCommand => _downloadSupertonicCommand!;

    public ICommand CancelSupertonicDownloadCommand => _cancelSupertonicDownloadCommand!;

    public TtsEngineDownloadState ZonosDownloadState =>
        _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].DownloadState;

    public bool IsZonosNotDownloaded => _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].IsNotDownloaded;

    public bool IsZonosDownloading => _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].IsDownloading;

    public bool IsZonosReady => _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].IsReady;

    public bool IsZonosError => _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].IsError;

    public bool IsZonosSidecarMissing => _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].IsSidecarMissing;

    public double ZonosDownloadProgressFraction =>
        _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].DownloadProgressFraction;

    public int ZonosDownloadPercent =>
        _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].DownloadPercent;

    public string ZonosDownloadButtonLabel =>
        _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].DownloadButtonLabel;

    public string ZonosStatusText =>
        _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].StatusText;

    public bool CanDownloadZonos => _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].CanDownload;

    public bool CanCancelZonosDownload => _ttsEngineRowsByKey[TtsEngineCatalog.Zonos].CanCancelDownload;

    public AsyncRelayCommand DownloadZonosCommand => _downloadZonosCommand!;

    public ICommand CancelZonosDownloadCommand => _cancelZonosDownloadCommand!;

    public void RefreshPocketTtsModelStatus() => RefreshEngineModelStatus(TtsEngineCatalog.PocketTts);

    public void RefreshSupertonicModelStatus() => RefreshEngineModelStatus(TtsEngineCatalog.Supertonic);

    public void RefreshZonosModelStatus() => RefreshEngineModelStatus(TtsEngineCatalog.Zonos);

    public void RefreshTtsModelStatuses()
    {
        foreach (string engineKey in _downloadableEngines.Keys)
        {
            RefreshEngineModelStatus(engineKey);
        }
    }

    public string TtsVoice
    {
        get => Draft?.Tts.Voice ?? string.Empty;
        set
        {
            if (Draft is null || _refreshingVoiceOptions)
            {
                return;
            }

            string next = value ?? string.Empty;
            if (string.Equals(Draft.Tts.Voice, next, StringComparison.Ordinal))
            {
                return;
            }

            bool catalogSelected = IsKokoroTtsSelected && VoiceOptions.Any(
                option => string.Equals(option.Id, next, StringComparison.Ordinal)
                    && !option.Label.EndsWith(" (Custom voice)", StringComparison.Ordinal));
            Draft.Tts.Voice = next;
            _serverTtsVoiceError = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ActiveTtsVoice));
            OnPropertyChanged(nameof(VoiceAudioSummaryText));
            if (IsKokoroTtsSelected && !string.IsNullOrWhiteSpace(next) && !_refreshingVoiceOptions)
            {
                RefreshVoiceOptions();
            }

            RefreshErrors();
            RequestAutoSave(immediate: catalogSelected);
            RefreshFeedbackPreviewIfOpen();
        }
    }

    public string TtsSpeedText
    {
        get => _ttsSpeedText;
        set
        {
            string text = value ?? string.Empty;
            if (string.Equals(_ttsSpeedText, text, StringComparison.Ordinal))
            {
                return;
            }

            _ttsSpeedText = text;
            OnPropertyChanged();
            if (Draft is not null)
            {
                _serverTtsSpeedError = null;
                if (TryParseInvariantDouble(text, out double speed))
                {
                    Draft.Tts.Speed = speed;
                    _ttsSpeedParseError = speed >= 0.5 && speed <= 2.0
                        ? null
                        : "TTS speed must be between 0.5 and 2.0.";
                }
                else
                {
                    _ttsSpeedParseError = "TTS speed must be between 0.5 and 2.0.";
                }
            }

            OnPropertyChanged(nameof(TtsSpeedValue));
            OnPropertyChanged(nameof(TtsSpeedLabel));
            OnPropertyChanged(nameof(TtsSpeedSliderMinimum));
            OnPropertyChanged(nameof(TtsSpeedSliderMaximum));
            OnPropertyChanged(nameof(TtsSpeedOutOfRangeHint));
            OnPropertyChanged(nameof(HasTtsSpeedOutOfRangeHint));
            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    public double TtsSpeedValue
    {
        get => Draft?.Tts.Speed ?? 1.0;
        set
        {
            if (Draft is null)
            {
                return;
            }

            double next = double.IsFinite(value)
                ? Math.Clamp(value, TtsSpeedSliderMinimum, TtsSpeedSliderMaximum)
                : Draft.Tts.Speed;
            next = Math.Round(next, 4);
            if (Math.Abs(Draft.Tts.Speed - next) < 1e-9)
            {
                return;
            }

            _serverTtsSpeedError = null;
            _ttsSpeedParseError = null;
            Draft.Tts.Speed = next;
            _ttsSpeedText = next.ToString("0.0##", CultureInfo.InvariantCulture);
            OnPropertyChanged(nameof(TtsSpeedValue));
            OnPropertyChanged(nameof(TtsSpeedText));
            OnPropertyChanged(nameof(TtsSpeedLabel));
            OnPropertyChanged(nameof(TtsSpeedSliderMinimum));
            OnPropertyChanged(nameof(TtsSpeedSliderMaximum));
            OnPropertyChanged(nameof(TtsSpeedOutOfRangeHint));
            OnPropertyChanged(nameof(HasTtsSpeedOutOfRangeHint));
            RefreshErrors();
            RequestAutoSave(immediate: false);
        }
    }

    public string TtsSpeedLabel =>
        (Draft?.Tts.Speed ?? 1.0).ToString("0.0#", CultureInfo.InvariantCulture) + "x";

    public double TtsSpeedSliderMinimum
    {
        get
        {
            double speed = Draft?.Tts.Speed ?? 1.0;
            bool validSpeed = speed >= VoicePreviewDefaults.MinSpeed && speed <= VoicePreviewDefaults.MaxSpeed;
            return validSpeed && speed < TtsSpeedSliderDefaultMinimum ? speed : TtsSpeedSliderDefaultMinimum;
        }
    }

    public double TtsSpeedSliderMaximum
    {
        get
        {
            double speed = Draft?.Tts.Speed ?? 1.0;
            bool validSpeed = speed >= VoicePreviewDefaults.MinSpeed && speed <= VoicePreviewDefaults.MaxSpeed;
            return validSpeed && speed > TtsSpeedSliderDefaultMaximum ? speed : TtsSpeedSliderDefaultMaximum;
        }
    }

    public string TtsSpeedOutOfRangeHint
    {
        get
        {
            double speed = Draft?.Tts.Speed ?? 1.0;
            return speed < TtsSpeedSliderDefaultMinimum || speed > TtsSpeedSliderDefaultMaximum
                ? "Configured speed is outside 0.8x to 1.5x"
                : string.Empty;
        }
    }

    public bool HasTtsSpeedOutOfRangeHint => TtsSpeedOutOfRangeHint.Length > 0;

    // ----- Speech Compute Devices (Item 58) -----

    public string SttDevice
    {
        get => NormalizeComputeDevice(Draft?.Stt.Device);
        set
        {
            if (Draft is null)
            {
                return;
            }

            string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (normalized is not ("cuda" or "cpu"))
            {
                return;
            }

            _serverSttDeviceError = null;
            if (string.Equals(NormalizeComputeDevice(Draft.Stt.Device), normalized, StringComparison.Ordinal))
            {
                RefreshErrors();
                return;
            }

            Draft.Stt.Device = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VoiceAudioSummaryText));
            OnPropertyChanged(nameof(SystemHealthOverviewText));
            OnPropertyChanged(nameof(EngineSttDescription));
            OnPropertyChanged(nameof(EngineComputeDevicesText));
            RefreshErrors();
            RequestAutoSave(immediate: true);
            RefreshFeedbackPreviewIfOpen();
        }
    }

    public string TtsDevice
    {
        get => NormalizeComputeDevice(Draft?.Tts.Device);
        set
        {
            if (Draft is null)
            {
                return;
            }

            string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (normalized is not ("cuda" or "cpu"))
            {
                return;
            }

            _serverTtsDeviceError = null;
            if (string.Equals(NormalizeComputeDevice(Draft.Tts.Device), normalized, StringComparison.Ordinal))
            {
                RefreshErrors();
                return;
            }

            Draft.Tts.Device = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VoiceAudioSummaryText));
            OnPropertyChanged(nameof(EngineTtsDescription));
            OnPropertyChanged(nameof(EngineComputeDevicesText));
            RefreshErrors();
            RequestAutoSave(immediate: true);
        }
    }

    public string? SttDeviceError
    {
        get => _sttDeviceError;
        private set => SetProperty(ref _sttDeviceError, value);
    }

    public string? TtsDeviceError
    {
        get => _ttsDeviceError;
        private set => SetProperty(ref _ttsDeviceError, value);
    }

    public string SttActiveDeviceCaption
    {
        get
        {
            if (Engine is not { SttReady: true })
            {
                return string.Empty;
            }

            string device = (Engine.Device ?? string.Empty).Trim();
            return device.Length > 0 ? $"Active: {device.ToUpperInvariant()}" : string.Empty;
        }
    }

    public string TtsActiveDeviceCaption
    {
        get
        {
            if (TtsEngineCatalog.IsCpuOnly(TtsEngine))
            {
                return $"{SelectedTtsEngineDescriptor.DisplayName} runs on CPU only (0 MB GPU VRAM)";
            }

            if (IsZonosSelected)
            {
                return ZonosUseGpu
                    ? "ZONOS3-Mini uses CUDA (~1.2 GB VRAM) with automatic CPU fallback"
                    : "ZONOS3-Mini runs on CPU only (0 MB GPU VRAM)";
            }

            if (Engine is not { TtsReady: true })
            {
                return string.Empty;
            }

            string device = !string.IsNullOrWhiteSpace(Engine.TtsDevice)
                ? Engine.TtsDevice.Trim()
                : (Engine.Device ?? string.Empty).Trim();
            return device.Length > 0 ? $"Active: {device.ToUpperInvariant()}" : string.Empty;
        }
    }

    // ----- Memory -----

    public bool MemoryAutoCapture
    {
        get => Draft?.Memory.AutoCapture ?? true;
        set
        {
            if (Draft is null || Draft.Memory.AutoCapture == value)
            {
                return;
            }

            Draft.Memory.AutoCapture = value;
            OnPropertyChanged();
            UpdateComputedState();
            RequestAutoSave(immediate: true);
        }
    }

    public bool MemoryConfirmMassChanges
    {
        get => Draft?.Memory.ConfirmMassChanges ?? true;
        set
        {
            if (Draft is null || Draft.Memory.ConfirmMassChanges == value)
            {
                return;
            }

            Draft.Memory.ConfirmMassChanges = value;
            OnPropertyChanged();
            UpdateComputedState();
            RequestAutoSave(immediate: true);
        }
    }

    // ----- Path of Exile 2 -----

    public bool Poe2Enabled
    {
        get => Draft?.Poe2.Enabled ?? true;
        set
        {
            if (Draft is null || Draft.Poe2.Enabled == value)
            {
                return;
            }

            Draft.Poe2.Enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanEditAutoStageCopiedItems));
            OnPropertyChanged(nameof(CanEditWikiLookupEnabled));
            OnPropertyChanged(nameof(CanEditWikiCacheIcons));
            OnPropertyChanged(nameof(CanEditRequirePoe2ItemOnF10));
            OnPropertyChanged(nameof(GamesProfilesSummaryText));
            UpdateComputedState();
            RequestAutoSave(immediate: true);
        }
    }

    public bool CanEditAutoStageCopiedItems => Draft?.Poe2.Enabled ?? true;

    public bool AutoStageCopiedItems
    {
        get => Draft?.Poe2.AutoStageCopiedItems ?? false;
        set
        {
            if (Draft is null || Draft.Poe2.AutoStageCopiedItems == value)
            {
                return;
            }

            Draft.Poe2.AutoStageCopiedItems = value;
            OnPropertyChanged();
            UpdateComputedState();
            RequestAutoSave(immediate: true);
        }
    }

    public bool CanEditWikiLookupEnabled => Draft?.Poe2.Enabled ?? true;

    public bool WikiLookupEnabled
    {
        get => Draft?.Poe2.WikiLookupEnabled ?? true;
        set
        {
            if (Draft is null || Draft.Poe2.WikiLookupEnabled == value)
            {
                return;
            }

            Draft.Poe2.WikiLookupEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanEditWikiCacheIcons));
            UpdateComputedState();
            RequestAutoSave(immediate: true);
        }
    }

    public bool CanEditWikiCacheIcons =>
        (Draft?.Poe2.Enabled ?? true) && (Draft?.Poe2.WikiLookupEnabled ?? true);

    public bool WikiCacheIcons
    {
        get => Draft?.Poe2.WikiCacheIcons ?? true;
        set
        {
            if (Draft is null || Draft.Poe2.WikiCacheIcons == value)
            {
                return;
            }

            Draft.Poe2.WikiCacheIcons = value;
            OnPropertyChanged();
            UpdateComputedState();
            RequestAutoSave(immediate: true);
        }
    }

    public bool CanEditRequirePoe2ItemOnF10 => Draft?.Poe2.Enabled ?? true;

    public bool RequirePoe2ItemOnF10
    {
        get => Draft?.Poe2.RequirePoe2ItemOnF10 ?? true;
        set
        {
            if (Draft is null || Draft.Poe2.RequirePoe2ItemOnF10 == value)
            {
                return;
            }

            Draft.Poe2.RequirePoe2ItemOnF10 = value;
            OnPropertyChanged();
            UpdateComputedState();
            RequestAutoSave(immediate: true);
        }
    }

    public string Pob2BuildPath
    {
        get => Draft?.Poe2.Pob2BuildPath ?? string.Empty;
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = value ?? string.Empty;
            if (string.Equals(Draft.Poe2.Pob2BuildPath, next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.Poe2.Pob2BuildPath = next;
            OnPropertyChanged();
            UpdateComputedState();
            RequestAutoSave(immediate: false);
        }
    }

    public string ClientLogPath
    {
        get => Draft?.Poe2.ClientLogPath ?? string.Empty;
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = value ?? string.Empty;
            if (string.Equals(Draft.Poe2.ClientLogPath, next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.Poe2.ClientLogPath = next;
            OnPropertyChanged();
            UpdateComputedState();
            RequestAutoSave(immediate: false);
        }
    }

    public IReadOnlyList<string> TradeLeaguePresets => Poe2TradeLeagues.Presets;

    public string TradeLeague
    {
        get => Draft?.Poe2.TradeLeague ?? Poe2TradeLeagues.DefaultSeasonalLeague;
        set
        {
            if (Draft is null)
            {
                return;
            }

            string next = value ?? string.Empty;
            if (string.Equals(Draft.Poe2.TradeLeague, next, StringComparison.Ordinal))
            {
                return;
            }

            Draft.Poe2.TradeLeague = next;
            _serverTradeLeagueError = null;
            ValidateTradeLeague(next);
            OnPropertyChanged();
            RefreshErrors();
            bool normalizedUnchanged = Baseline is not null
                && Poe2TradeLeagues.TryNormalizeLeague(next, out string normalizedNext)
                && string.Equals(normalizedNext, Baseline.Poe2.TradeLeague, StringComparison.Ordinal);
            if (!normalizedUnchanged)
            {
                RequestAutoSave(immediate: false);
            }
        }
    }

    public string? TradeLeagueError
    {
        get => _tradeLeagueError;
        private set => SetProperty(ref _tradeLeagueError, value);
    }

    private void ValidateTradeLeague(string? raw)
    {
        if (Poe2TradeLeagues.TryNormalizeLeague(raw, out _))
        {
            _tradeLeagueParseError = null;
            return;
        }

        _tradeLeagueParseError =
            $"Enter 1 to {Poe2TradeLeagues.MaxLeagueLength} characters using letters, digits, spaces, apostrophes, or hyphens.";
    }

    // ----- Inline errors -----

    public string? MaxTurnsError
    {
        get => _maxTurnsError;
        private set => SetProperty(ref _maxTurnsError, value);
    }

    public string? IdleResetError
    {
        get => _idleResetError;
        private set => SetProperty(ref _idleResetError, value);
    }

    public string? CompactAtTurnsError
    {
        get => _compactAtError;
        private set => SetProperty(ref _compactAtError, value);
    }

    public string? CompactIdleError
    {
        get => _compactIdleError;
        private set => SetProperty(ref _compactIdleError, value);
    }

    public string? TtsSpeedError
    {
        get => _ttsSpeedError;
        private set => SetProperty(ref _ttsSpeedError, value);
    }

    public string? RecordingModeError
    {
        get => _recordingModeError;
        private set => SetProperty(ref _recordingModeError, value);
    }

    public string? SilenceDetectorError
    {
        get => _silenceDetectorError;
        private set => SetProperty(ref _silenceDetectorError, value);
    }

    public string? VadThresholdError
    {
        get => _vadThresholdError;
        private set => SetProperty(ref _vadThresholdError, value);
    }

    public string? SilenceStopMsError
    {
        get => _silenceStopMsError;
        private set => SetProperty(ref _silenceStopMsError, value);
    }

    public string? SilenceThresholdRmsError
    {
        get => _silenceThresholdRmsError;
        private set => SetProperty(ref _silenceThresholdRmsError, value);
    }

    public string? MinSpeechMsError
    {
        get => _minSpeechMsError;
        private set => SetProperty(ref _minSpeechMsError, value);
    }

    public string? NoSpeechTimeoutMsError
    {
        get => _noSpeechTimeoutMsError;
        private set => SetProperty(ref _noSpeechTimeoutMsError, value);
    }

    public string? SpeakTypedRepliesError
    {
        get => _speakTypedRepliesError;
        private set => SetProperty(ref _speakTypedRepliesError, value);
    }

    public string? MinimizeToTrayError
    {
        get => _minimizeToTrayError;
        private set => SetProperty(ref _minimizeToTrayError, value);
    }

    public string? CloseToTrayError
    {
        get => _closeToTrayError;
        private set => SetProperty(ref _closeToTrayError, value);
    }

    public string? MuteVoiceRepliesError
    {
        get => _muteVoiceRepliesError;
        private set => SetProperty(ref _muteVoiceRepliesError, value);
    }

    public string? TtsEngineError
    {
        get => _ttsEngineError;
        private set => SetProperty(ref _ttsEngineError, value);
    }

    public string? TtsVoiceError
    {
        get => _ttsVoiceError;
        private set => SetProperty(ref _ttsVoiceError, value);
    }

    // ----- Live Client.txt status -----

    public ClientLogState? ClientLog
    {
        get => _clientLog;
        private set
        {
            if (SetProperty(ref _clientLog, value))
            {
                OnPropertyChanged(nameof(ClientLogDotState));
                OnPropertyChanged(nameof(ClientLogStateText));
                OnPropertyChanged(nameof(ClientLogSubText));
                OnPropertyChanged(nameof(ClientLogSummaryText));
                OnPropertyChanged(nameof(ClientLogPathText));
                OnPropertyChanged(nameof(HasClientLogPath));
                OnPropertyChanged(nameof(GamesProfilesSummaryText));
            }
        }
    }

    public UiState ClientLogDotState => ClientLog?.Connected == true ? UiState.Ready : UiState.Starting;

    public string ClientLogStateText => ClientLog?.Connected == true ? "Connected" : "Not connected";

    public string ClientLogSummaryText
    {
        get
        {
            ClientLogState? log = ClientLog;
            if (log is not { Connected: true })
            {
                return "Not detected";
            }

            bool hasDetail = !string.IsNullOrWhiteSpace(log.Zone)
                || log.AreaLevel is int
                || !string.IsNullOrWhiteSpace(log.Character);
            return hasDetail ? $"Connected \u00B7 {ClientLogSubText}" : "Connected";
        }
    }

    public string ClientLogSubText
    {
        get
        {
            ClientLogState? log = ClientLog;
            if (log is null)
            {
                return "Waiting for game log";
            }

            if (log.Connected)
            {
                var parts = new List<string>(3);
                if (!string.IsNullOrWhiteSpace(log.Zone))
                {
                    parts.Add(log.Zone);
                }

                if (log.AreaLevel is int areaLevel)
                {
                    parts.Add($"Area {areaLevel.ToString(CultureInfo.InvariantCulture)}");
                }

                if (!string.IsNullOrWhiteSpace(log.Character))
                {
                    string character = log.Character;
                    if (log.Level is int level)
                    {
                        character += $" Lv {level.ToString(CultureInfo.InvariantCulture)}";
                    }

                    parts.Add(character);
                }

                if (parts.Count > 0)
                {
                    return string.Join(" \u00B7 ", parts);
                }
            }

            if (!string.IsNullOrWhiteSpace(log.Path))
            {
                return log.Path;
            }

            return "Auto-detect pending";
        }
    }

    public string ClientLogPathText => ClientLog is { Connected: true } log && !string.IsNullOrWhiteSpace(log.Path)
        ? log.Path
        : string.Empty;

    public bool HasClientLogPath => ClientLogPathText.Length > 0;

    // ----- Live local engine status -----

    public EngineStatus? Engine
    {
        get => _engine;
        private set
        {
            if (SetProperty(ref _engine, value))
            {
                OnPropertyChanged(nameof(HasEngine));
                OnPropertyChanged(nameof(ShowEngineWaiting));
                OnPropertyChanged(nameof(EngineSttReady));
                OnPropertyChanged(nameof(EngineSttDotState));
                OnPropertyChanged(nameof(EngineSttValueText));
                OnPropertyChanged(nameof(EngineSttStatusText));
                OnPropertyChanged(nameof(EngineTtsReady));
                OnPropertyChanged(nameof(EngineTtsDotState));
                OnPropertyChanged(nameof(EngineTtsValueText));
                OnPropertyChanged(nameof(EngineTtsStatusText));
                OnPropertyChanged(nameof(EngineLlmReady));
                OnPropertyChanged(nameof(EngineLlmDotState));
                OnPropertyChanged(nameof(EngineLlmValueText));
                OnPropertyChanged(nameof(EngineLlmStatusText));
                OnPropertyChanged(nameof(EngineDeviceText));
                OnPropertyChanged(nameof(EngineSttDescription));
                OnPropertyChanged(nameof(EngineTtsDescription));
                OnPropertyChanged(nameof(EngineLlmProviderLabel));
                OnPropertyChanged(nameof(EngineComputeDevicesText));
                OnPropertyChanged(nameof(SttActiveDeviceCaption));
                OnPropertyChanged(nameof(TtsActiveDeviceCaption));
                OnPropertyChanged(nameof(EngineHealthSummaryText));
                OnPropertyChanged(nameof(EngineHealthDotState));
                OnPropertyChanged(nameof(SystemHealthOverviewText));
            }
        }
    }

    public string EngineHealthSummaryText
    {
        get
        {
            EngineStatus? engine = Engine;
            if (engine is null)
            {
                return "System health: Loading...";
            }

            if (engine.SttReady && engine.TtsReady && engine.LlmReady)
            {
                string device = (engine.Device ?? string.Empty).Trim();
                string deviceLabel = device.Length == 0 ? "Unknown" : device.ToUpperInvariant();
                string ttsName = EffectiveTtsEngineKey switch
                {
                    TtsEngineCatalog.PocketTts => "Pocket TTS",
                    TtsEngineCatalog.Supertonic => "Supertonic 3",
                    _ => "Kokoro",
                };
                return $"System health: Ready \u00B7 {deviceLabel} \u00B7 Whisper \u00B7 {ttsName}";
            }

            return "System health: Attention needed";
        }
    }

    public UiState EngineHealthDotState
    {
        get
        {
            EngineStatus? engine = Engine;
            if (engine is null)
            {
                return UiState.Starting;
            }

            return engine.SttReady && engine.TtsReady && engine.LlmReady
                ? UiState.Ready
                : UiState.Error;
        }
    }

    public bool HasEngine => Engine is not null;

    public bool ShowEngineWaiting => Engine is null;

    public bool EngineSttReady => Engine?.SttReady == true;

    public UiState EngineSttDotState => EngineSttReady ? UiState.Ready : UiState.Starting;

    public string EngineSttValueText => NonEmptyOr(Engine?.SttModel, "Not loaded");

    public string EngineSttStatusText => EngineSttReady ? "Ready" : "Not ready";

    public bool EngineTtsReady => Engine?.TtsReady == true;

    public UiState EngineTtsDotState => EngineTtsReady ? UiState.Ready : UiState.Starting;

    public string EngineTtsValueText => NonEmptyOr(Engine?.TtsVoice, "Not loaded");

    public string EngineTtsStatusText => EngineTtsReady ? "Ready" : "Not ready";

    public bool EngineLlmReady => Engine?.LlmReady == true;

    public UiState EngineLlmDotState => EngineLlmReady ? UiState.Ready : UiState.Starting;

    public string EngineLlmValueText => NonEmptyOr(Engine?.LlmModel, "Not loaded");

    public string EngineLlmStatusText => EngineLlmReady ? "Ready" : "Not ready";

    public string EngineDeviceText => NonEmptyOr(Engine?.Device, "Unknown");

    private string EffectiveTtsEngineKey
    {
        get
        {
            if (Draft is not null)
            {
                string draftKey = TtsEngineCatalog.NormalizeKey(Draft.Tts.Engine);
                if (!string.Equals(draftKey, TtsEngineCatalog.Kokoro, StringComparison.Ordinal))
                {
                    return draftKey;
                }

                if (!IsDirty && Engine is not null)
                {
                    return TtsEngineCatalog.NormalizeKey(Engine.TtsEngine);
                }

                return TtsEngineCatalog.Kokoro;
            }

            return Engine is not null
                ? TtsEngineCatalog.NormalizeKey(Engine.TtsEngine)
                : TtsEngineCatalog.Kokoro;
        }
    }

    public string EngineSttDescription => $"Whisper STT \u00B7 {FormatDeviceShort(SttDevice)}";

    public string EngineTtsDescription => EffectiveTtsEngineKey switch
    {
        TtsEngineCatalog.PocketTts => "Kyutai Pocket TTS \u00B7 CPU",
        TtsEngineCatalog.Supertonic => "Supertonic 3 \u00B7 CPU",
        TtsEngineCatalog.Zonos => $"ZONOS3-Mini \u00B7 {(ZonosUseGpu ? "CUDA" : "CPU")}",
        _ => $"Kokoro TTS \u00B7 {FormatDeviceShort(TtsDevice)}",
    };

    public string EngineLlmProviderLabel
    {
        get
        {
            string raw = !string.IsNullOrWhiteSpace(Engine?.LlmProvider)
                ? Engine.LlmProvider
                : Provider;
            return ProviderCliLabel(raw);
        }
    }

    public string EngineComputeDevicesText => EffectiveTtsEngineKey switch
    {
        TtsEngineCatalog.Zonos => $"STT: {FormatDeviceShort(SttDevice)} \u00B7 TTS: {(ZonosUseGpu ? "CUDA" : "CPU")}",
        var key when TtsEngineCatalog.IsCpuOnly(key) => $"STT: {FormatDeviceShort(SttDevice)} \u00B7 TTS: CPU",
        _ => $"STT: {FormatDeviceShort(SttDevice)} \u00B7 TTS: {FormatDeviceShort(TtsDevice)}",
    };

    // ----- Lifecycle -----

    public bool IsLoaded => _loaded;

    public async Task EnsureLoadedAsync()
    {
        if (!_loaded)
        {
            if (_loadTask is null || _loadTask.IsCompleted)
            {
                _loadTask = LoadInternalAsync();
            }

            await _loadTask.ConfigureAwait(true);
        }

        if (_loaded && !_disposed)
        {
            StartModelDiscoveryRefresh(forceRefresh: false);
        }
    }

    public async Task ActivateAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (!_loaded)
        {
            await EnsureLoadedAsync().ConfigureAwait(true);
            return;
        }

        await RefreshDevicesAsync().ConfigureAwait(true);
        if (!_disposed)
        {
            RefreshTtsModelStatuses();
            StartModelDiscoveryRefresh(forceRefresh: false);
        }
    }

    public async Task RefreshDevicesAsync()
    {
        if (_disposed || !_loaded)
        {
            return;
        }

        try
        {
            DevicesResponse devices = await _audioDevices.GetAsync().ConfigureAwait(true);
            if (_disposed || !_loaded)
            {
                return;
            }

            _devices = devices;
            RebuildDeviceOptions();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Failed to refresh audio devices: {ex}");
        }
    }

    public Task LoadAsync()
    {
        if (IsLoading && _loadTask is not null && !_loadTask.IsCompleted)
        {
            return _loadTask;
        }

        _loadTask = LoadInternalAsync();
        return _loadTask;
    }

    private async Task LoadInternalAsync()
    {
        IsLoading = true;
        LoadError = string.Empty;
        try
        {
            async Task<ConfigView> GetConfigAsync() => _config.GetView();

            Task<ConfigView> configTask = GetConfigAsync();
            Task<DevicesResponse> devicesTask = _audioDevices.GetAsync();
            await Task.WhenAll(configTask, devicesTask).ConfigureAwait(true);
            ConfigView view = await configTask.ConfigureAwait(true);
            DevicesResponse devices = await devicesTask.ConfigureAwait(true);

            _devices = devices;
            CaptureRunningRestartBaseline(view);
            AdoptConfig(view, []);
            _loaded = true;
        }
        catch (Exception ex)
        {
            string message = RelativeTimeFormatter.ErrorText(ex);
            LoadError = message.Length > 0
                ? message
                : "Could not load settings from Backseat. Check that the configuration is readable.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void AdoptConfig(
        ConfigView view,
        IReadOnlyList<string> restartRequired,
        bool preserveTradeLeagueDraft = false)
    {
        _isAdoptingConfig = true;
        IsConfirmingClearChat = false;
        try
        {
            string previousScopeKey = ConfigScopeKey(Draft);
            string nextScopeKey = ConfigScopeKey(view);
            if (!string.Equals(previousScopeKey, nextScopeKey, StringComparison.OrdinalIgnoreCase))
            {
                ResetModelDiscoveryForScopeChange();
            }

            string? preservedTradeLeague = null;
            if (preserveTradeLeagueDraft
                && Draft?.Poe2.TradeLeague is { Length: > 0 } currentLeague
                && !string.Equals(currentLeague, view.Poe2.TradeLeague, StringComparison.Ordinal)
                && string.Equals(currentLeague.Trim(), (view.Poe2.TradeLeague ?? string.Empty).Trim(), StringComparison.Ordinal))
            {
                preservedTradeLeague = currentLeague;
            }

            CancelDebounce();
            _debouncePending = false;
            if (Recorder.IsRecording)
            {
                Recorder.Cancel();
            }

            if (ControllerRecorder.IsRecording)
            {
                ControllerRecorder.CancelRecording();
            }

            Baseline = CloneConfig(view);
            Draft = CloneConfig(view);
            if (preservedTradeLeague is not null)
            {
                Draft.Poe2.TradeLeague = preservedTradeLeague;
            }

            AdoptConfigCore(view, restartRequired);
        }
        finally
        {
            _isAdoptingConfig = false;
            UpdateComputedState();
            RaiseSaveStatusProperties();
        }
    }

    private void AdoptConfigCore(ConfigView view, IReadOnlyList<string> restartRequired)
    {

        _maxTurnsParseError = null;
        _idleResetParseError = null;
        _compactAtParseError = null;
        _compactIdleParseError = null;
        _ttsSpeedParseError = null;
        _silenceStopParseError = null;
        _silenceThresholdParseError = null;
        _minSpeechParseError = null;
        _noSpeechTimeoutParseError = null;
        _vadThresholdParseError = null;
        _serverMaxTurnsError = null;
        _serverIdleResetError = null;
        _serverCompactAtError = null;
        _serverCompactIdleError = null;
        _serverTtsSpeedError = null;
        _serverRecordingModeError = null;
        _serverSilenceDetectorError = null;
        _serverVadThresholdError = null;
        _serverSilenceStopError = null;
        _serverSilenceThresholdError = null;
        _serverMinSpeechError = null;
        _serverNoSpeechError = null;
        _serverSpeakTypedRepliesError = null;
        _serverMinimizeToTrayError = null;
        _serverCloseToTrayError = null;
        _serverTtsMutedError = null;
        _serverTtsEngineError = null;
        _serverTtsVoiceError = null;
        _serverPocketTtsVoiceError = null;
        _serverSupertonicVoiceError = null;
        _serverSupertonicStepsError = null;
        _serverZonosVoiceError = null;
        _serverZonosIdleUnloadError = null;
        _serverSttDeviceError = null;
        _serverTtsDeviceError = null;
        _serverModelError = null;
        _serverEffortError = null;
        _serverScreenMaxWidthError = null;
        _serverApiBaseUrlError = null;
        _apiBaseUrlParseError = null;
        _serverTradeLeagueError = null;
        _tradeLeagueParseError = null;

        _maxTurnsText = view.Llm.MaxTurns.ToString(CultureInfo.InvariantCulture);
        _idleResetSecondsText = view.Llm.IdleResetSeconds.ToString(CultureInfo.InvariantCulture);
        _compactAtTurnsText = view.Llm.CompactAtTurns.ToString(CultureInfo.InvariantCulture);
        _compactIdleSecondsText = view.Llm.CompactIdleSeconds.ToString(CultureInfo.InvariantCulture);
        _ttsSpeedText = view.Tts.Speed.ToString(CultureInfo.InvariantCulture);
        _silenceStopMsText = view.Audio.SilenceStopMs.ToString(CultureInfo.InvariantCulture);
        _silenceThresholdRmsText = view.Audio.SilenceThresholdRms.ToString(CultureInfo.InvariantCulture);
        _minSpeechMsText = view.Audio.MinSpeechMs.ToString(CultureInfo.InvariantCulture);
        _noSpeechTimeoutMsText = view.Audio.NoSpeechTimeoutMs.ToString(CultureInfo.InvariantCulture);
        _vadThresholdText = view.Audio.VadThreshold.ToString(CultureInfo.InvariantCulture);
        _chimesVolumePercent = Math.Round(
            Math.Clamp(view.Audio.ChimesVolume * 100.0, 0, 100),
            MidpointRounding.AwayFromZero);
        double ttsVolume = double.IsFinite(view.Tts.Volume) ? view.Tts.Volume : 1.0;
        _ttsVolumePercent = Math.Round(
            Math.Clamp(ttsVolume * 100.0, 0, 200),
            MidpointRounding.AwayFromZero);
        ResolveAndStoreModelDiscoverySnapshot(Provider);
        _modelRefreshError = _modelDiscoverySnapshot?.Error;
        SyncSelectedLocalPreset(view.Llm.ApiBaseUrl);
        RefreshApiKeyStatusForCurrentProvider();
        NotifyAiProviderModeChanged();
        if (IsCodexProvider && _codexRuntime is not null && !_codexIsBusy)
        {
            _ = RefreshCodexStatusAsync();
        }

        RebuildDeviceOptions();
        SyncSupertonicStepOptions();
        SyncZonosIdleUnloadOptions();
        SyncTtsEngineRowSelections();
        RefreshVoiceOptions(reloadCatalog: true);
        RefreshTtsModelStatuses();
        EnsureCurrentScreenResolutionOption(view.Screen.MaxWidth);
        SyncHotkeyRows();
        SyncControllerHotkeys();
        SyncThemeOptionSelection(view.Ui.Theme);
        RestartRequired = restartRequired;
        SaveError = string.Empty;
        RaiseAllDraftProperties();
        if (!_isSettingScreenMaxWidth)
        {
            PruneStaleScreenResolutionOptions(view.Screen.MaxWidth);
        }

        RefreshErrors();
        RefreshFeedbackPreview();
        TriggerVadWarmup();
    }

    private void SyncScreenResolutionOptions()
    {
        int current = ScreenMaxWidth;
        EnsureCurrentScreenResolutionOption(current);
        if (!_isSettingScreenMaxWidth)
        {
            PruneStaleScreenResolutionOptions(current);
        }
    }

    private void EnsureCurrentScreenResolutionOption(int width)
    {
        if (ScreenResolutionOptions.Count == 0)
        {
            foreach (ScreenResolutionPreset preset in ScreenResolutionCatalog.Presets)
            {
                ScreenResolutionOptions.Add(
                    new ScreenResolutionOption(preset.MaxWidth, preset.Label, preset.Guidance));
            }
        }

        if (ScreenResolutionCatalog.FindByMaxWidth(width) is not null)
        {
            return;
        }

        foreach (ScreenResolutionOption existing in ScreenResolutionOptions)
        {
            if (existing.MaxWidth == width)
            {
                return;
            }
        }

        ScreenResolutionOptions.Add(new ScreenResolutionOption(
            width,
            ScreenResolutionCatalog.DescribeMaxWidth(width),
            ScreenResolutionCatalog.GuidanceForMaxWidth(width)));
    }

    private void PruneStaleScreenResolutionOptions(int activeWidth)
    {
        for (int index = ScreenResolutionOptions.Count - 1; index >= 0; index--)
        {
            int optionWidth = ScreenResolutionOptions[index].MaxWidth;
            if (ScreenResolutionCatalog.FindByMaxWidth(optionWidth) is null && optionWidth != activeWidth)
            {
                ScreenResolutionOptions.RemoveAt(index);
            }
        }
    }

    private void RebuildDeviceOptions()
    {
        SyncDeviceOptions(
            InputDeviceOptions,
            BuildDeviceOptions(_devices?.Inputs, Draft?.Audio.InputDevice ?? string.Empty));
        SyncDeviceOptions(
            OutputDeviceOptions,
            BuildDeviceOptions(_devices?.Outputs, Draft?.Audio.OutputDevice ?? string.Empty));
    }

    private static List<DeviceOption> BuildDeviceOptions(
        IReadOnlyList<AudioDeviceInfo>? devices,
        string current)
    {
        var options = new List<DeviceOption> { new(DefaultDeviceSentinel, "Default") };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (devices is not null)
        {
            foreach (AudioDeviceInfo device in devices)
            {
                string name = device.Name?.Trim() ?? string.Empty;
                if (name.Length == 0
                    || name.Contains("WDM-KS", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (seen.Add(name))
                {
                    options.Add(new DeviceOption(name, name));
                }
            }
        }

        if (!string.IsNullOrEmpty(current) && seen.Add(current))
        {
            options.Add(new DeviceOption(current, current));
        }

        return options;
    }

    private static void SyncDeviceOptions(
        ObservableCollection<DeviceOption> target,
        IReadOnlyList<DeviceOption> desired)
    {
        if (SequenceMatches(target, desired))
        {
            return;
        }

        int common = Math.Min(target.Count, desired.Count);
        for (int index = 0; index < common; index++)
        {
            if (!OptionsEqual(target[index], desired[index]))
            {
                target[index] = desired[index];
            }
        }

        while (target.Count > desired.Count)
        {
            target.RemoveAt(target.Count - 1);
        }

        for (int index = common; index < desired.Count; index++)
        {
            target.Add(desired[index]);
        }
    }

    private static bool SequenceMatches(
        ObservableCollection<DeviceOption> target,
        IReadOnlyList<DeviceOption> desired)
    {
        if (target.Count != desired.Count)
        {
            return false;
        }

        for (int index = 0; index < desired.Count; index++)
        {
            if (!OptionsEqual(target[index], desired[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool OptionsEqual(DeviceOption left, DeviceOption right) =>
        string.Equals(left.Value, right.Value, StringComparison.Ordinal)
        && string.Equals(left.Label, right.Label, StringComparison.Ordinal);

    private void RefreshVoiceOptions(bool reloadCatalog = false)
    {
        if (_refreshingVoiceOptions)
        {
            return;
        }

        _refreshingVoiceOptions = true;
        try
        {
            if (IsPocketTtsSelected)
            {
                SyncVoiceOptions(VoiceOptions, PocketVoiceOptionList);
                return;
            }

            if (IsSupertonicSelected)
            {
                SyncVoiceOptions(VoiceOptions, SupertonicVoiceOptionList);
                return;
            }

            if (IsZonosSelected)
            {
                SyncVoiceOptions(VoiceOptions, ZonosVoiceOptionList);
                return;
            }

            string draftVoice = (Draft?.Tts.Voice ?? string.Empty).Trim();
            string baselineVoice = (Baseline?.Tts.Voice ?? string.Empty).Trim();
            if (reloadCatalog)
            {
                _voiceCatalogCache = _voiceCatalog?.ListVoices(
                    string.IsNullOrWhiteSpace(draftVoice) ? null : draftVoice);
            }

            IReadOnlyList<VoiceOption>? listed = _voiceCatalogCache;
            var desired = new List<VoiceOption>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            if (listed is not null)
            {
                foreach (VoiceOption option in listed)
                {
                    if (option is null)
                    {
                        continue;
                    }

                    string id = option.Id ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                    {
                        continue;
                    }

                    string label = string.IsNullOrWhiteSpace(option.Label) ? id : option.Label;
                    desired.Add(new VoiceOption(id, label));
                }
            }
            else if (!string.IsNullOrWhiteSpace(draftVoice))
            {
                desired.Add(new VoiceOption(draftVoice, draftVoice));
                seen.Add(draftVoice);
            }

            AddCustomVoiceOption(desired, seen, baselineVoice);
            AddCustomVoiceOption(desired, seen, draftVoice);
            SyncVoiceOptions(VoiceOptions, desired);
        }
        finally
        {
            _refreshingVoiceOptions = false;
            OnPropertyChanged(nameof(ActiveCuratedVoiceId));
        }
    }

    private static void AddCustomVoiceOption(
        List<VoiceOption> desired,
        HashSet<string> seen,
        string voiceId)
    {
        if (string.IsNullOrWhiteSpace(voiceId) || !seen.Add(voiceId))
        {
            return;
        }

        desired.Add(new VoiceOption(voiceId, $"{voiceId} (Custom voice)"));
    }

    private void SyncVoiceOptions(
        ObservableCollection<VoiceOption> target,
        IReadOnlyList<VoiceOption> desired)
    {
        if (VoiceSequenceMatches(target, desired))
        {
            return;
        }

        // Release the old selection before replacing options at the same index.
        // Otherwise WPF can retain SelectedValue with no selected item or text.
        OnPropertyChanged(nameof(ActiveCuratedVoiceId));
        int common = Math.Min(target.Count, desired.Count);
        for (int index = 0; index < common; index++)
        {
            if (!VoiceOptionsEqual(target[index], desired[index]))
            {
                target[index] = desired[index];
            }
        }

        while (target.Count > desired.Count)
        {
            target.RemoveAt(target.Count - 1);
        }

        for (int index = common; index < desired.Count; index++)
        {
            target.Add(desired[index]);
        }
    }

    private static bool VoiceSequenceMatches(
        ObservableCollection<VoiceOption> target,
        IReadOnlyList<VoiceOption> desired)
    {
        if (target.Count != desired.Count)
        {
            return false;
        }

        for (int index = 0; index < desired.Count; index++)
        {
            if (!VoiceOptionsEqual(target[index], desired[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool VoiceOptionsEqual(VoiceOption left, VoiceOption right) =>
        string.Equals(left.Id, right.Id, StringComparison.Ordinal)
        && string.Equals(left.Label, right.Label, StringComparison.Ordinal);

    private void SyncHotkeyRows()
    {
        if (Draft is null)
        {
            return;
        }

        foreach (KeybindFieldViewModel row in HotkeyRows)
        {
            row.SetError(null);
            row.Binding = GetHotkey(Draft.Hotkeys, row.Field);
        }

        OnPropertyChanged(nameof(HotkeysSummaryText));
    }

    private void SyncControllerHotkeys()
    {
        if (Draft is null)
        {
            return;
        }

        ControllerHotkeysConfigView cfg = Draft.ControllerHotkeys;
        ControllerRecorder.DeviceMode = NormalizeControllerDeviceMode(cfg.DeviceMode);
        ControllerRecorder.DeviceSlot = Math.Clamp(cfg.DeviceSlot, 0, 3);
        ControllerRecorder.GlyphStyle = NormalizeControllerGlyphStyle(cfg.GlyphStyle);
        ControllerRecorder.ActivationMode = NormalizeControllerActivationMode(cfg.ActivationMode);
        ControllerRecorder.VoiceTriggerMode = NormalizeControllerVoiceTriggerMode(cfg.VoiceTriggerMode);

        foreach (ControllerBindFieldViewModel field in _controllerBindFields)
        {
            field.ErrorText = string.Empty;
            field.HintText = string.Empty;
            field.CanonicalBinding = GetControllerHotkey(cfg, field.ActionKey);
        }

        ControllerRecorder.RefreshDisplayAndWarnings();
        OnPropertyChanged(nameof(HasAnyControllerBinding));
        OnPropertyChanged(nameof(HotkeysSummaryText));
    }

    private void OnControllerRecorderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(ControllerRecorderViewModel.IsRecording), StringComparison.Ordinal))
        {
            UpdateComputedState();
        }
    }

    private void OnControllerStatusChanged(ControllerStatusSnapshot status)
    {
        if (_disposed)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed)
                {
                    ApplyControllerStatusSnapshot(status, raiseNotifications: true);
                }
            });
            return;
        }

        ApplyControllerStatusSnapshot(status, raiseNotifications: true);
    }

    private void ApplyControllerStatusSnapshot(ControllerStatusSnapshot status, bool raiseNotifications)
    {
        bool connected = status.HasConnectedController;
        string text = connected
            ? (string.IsNullOrWhiteSpace(status.ActiveDeviceLabel)
                ? "Controller connected"
                : status.ActiveDeviceLabel.Trim())
            : ControllerStatusDisconnectedText;

        bool connectedChanged = _hasConnectedController != connected;
        bool textChanged = !string.Equals(_controllerStatusText, text, StringComparison.Ordinal);
        _hasConnectedController = connected;
        _controllerStatusText = text;

        if (!raiseNotifications)
        {
            return;
        }

        if (connectedChanged)
        {
            OnPropertyChanged(nameof(HasConnectedController));
            OnPropertyChanged(nameof(ControllerStatusDotState));
        }

        if (textChanged)
        {
            OnPropertyChanged(nameof(ControllerStatusText));
        }
    }

    private string? ValidateControllerBindingDuplicate(string actionKey, string candidateCanonical)
    {
        if (Draft is null || string.IsNullOrWhiteSpace(candidateCanonical))
        {
            return null;
        }

        if (!ControllerChordParser.TryParse(candidateCanonical, out ControllerButtons candidateButtons, out _)
            || candidateButtons == ControllerButtons.None)
        {
            return null;
        }

        foreach (ControllerBindFieldViewModel other in _controllerBindFields)
        {
            if (string.Equals(other.ActionKey, actionKey, StringComparison.Ordinal))
            {
                continue;
            }

            string existing = GetControllerHotkey(Draft.ControllerHotkeys, other.ActionKey);
            if (!string.IsNullOrWhiteSpace(existing)
                && ControllerChordParser.TryParse(existing, out ControllerButtons existingButtons, out _)
                && existingButtons == candidateButtons)
            {
                return $"Already assigned to {other.Title}.";
            }
        }

        return null;
    }

    private void OnControllerBindingCommitted(string actionKey, string canonicalBinding)
    {
        if (_isAdoptingConfig || _disposed || Draft is null)
        {
            return;
        }

        SetControllerHotkey(Draft.ControllerHotkeys, actionKey, canonicalBinding);
        OnPropertyChanged(nameof(HasAnyControllerBinding));
        RequestAutoSave(immediate: true);
        UpdateComputedState();
    }

    private void ApplySafeControllerPreset()
    {
        if (Draft is null)
        {
            return;
        }

        if (ControllerRecorder.IsRecording)
        {
            ControllerRecorder.CancelRecording();
        }

        ControllerHotkeysConfig preset = ControllerHotkeysConfig.CreateSafePreset();
        Draft.ControllerHotkeys.Conversation = preset.Conversation;
        Draft.ControllerHotkeys.PttVision = preset.PttVision;
        Draft.ControllerHotkeys.StopSpeaking = preset.StopSpeaking;
        Draft.ControllerHotkeys.ToggleMute = preset.ToggleMute;

        _controllerConversationBind.ErrorText = string.Empty;
        _controllerConversationBind.HintText = string.Empty;
        _controllerConversationBind.CanonicalBinding = preset.Conversation;
        _controllerPttVisionBind.ErrorText = string.Empty;
        _controllerPttVisionBind.HintText = string.Empty;
        _controllerPttVisionBind.CanonicalBinding = preset.PttVision;
        _controllerStopSpeakingBind.ErrorText = string.Empty;
        _controllerStopSpeakingBind.HintText = string.Empty;
        _controllerStopSpeakingBind.CanonicalBinding = preset.StopSpeaking;
        _controllerToggleMuteBind.ErrorText = string.Empty;
        _controllerToggleMuteBind.HintText = string.Empty;
        _controllerToggleMuteBind.CanonicalBinding = preset.ToggleMute;

        ControllerRecorder.RefreshDisplayAndWarnings();
        OnPropertyChanged(nameof(HasAnyControllerBinding));
        RequestAutoSave(immediate: true);
        UpdateComputedState();
    }

    private void OpenControllerDiagnostics()
    {
        if (_controllerHotkeys is null)
        {
            _hotkeyDiagnostics?.Show();
            return;
        }

        if (_controllerDiagnosticsWindow is { IsLoaded: true })
        {
            if (_controllerDiagnosticsWindow.WindowState == System.Windows.WindowState.Minimized)
            {
                _controllerDiagnosticsWindow.WindowState = System.Windows.WindowState.Normal;
            }

            _controllerDiagnosticsWindow.Activate();
            _controllerDiagnosticsWindow.Focus();
            return;
        }

        var diagnostics = new HotkeyDiagnostics();
        var window = new HotkeyDiagnosticsWindow(
            diagnostics,
            TimeSpan.FromSeconds(AppCliArgs.DefaultTestHotkeysSeconds),
            logger: null,
            controllerHotkeys: _controllerHotkeys);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_controllerDiagnosticsWindow, window))
            {
                _controllerDiagnosticsWindow = null;
            }
        };
        _controllerDiagnosticsWindow = window;
        try
        {
            window.Show();
        }
        catch
        {
            if (ReferenceEquals(_controllerDiagnosticsWindow, window))
            {
                _controllerDiagnosticsWindow = null;
            }

            throw;
        }
    }

    private void CloseControllerDiagnosticsWindow()
    {
        HotkeyDiagnosticsWindow? window = _controllerDiagnosticsWindow;
        _controllerDiagnosticsWindow = null;
        if (window is null)
        {
            return;
        }

        try
        {
            if (window.Dispatcher.HasShutdownStarted || window.Dispatcher.HasShutdownFinished)
            {
                return;
            }

            if (window.Dispatcher.CheckAccess())
            {
                window.Close();
            }
            else
            {
                window.Dispatcher.BeginInvoke(window.Close);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Failed to close controller diagnostics window: {ex}");
        }
    }

    private static string GetControllerHotkey(ControllerHotkeysConfigView cfg, string actionKey) =>
        actionKey switch
        {
            "conversation" => cfg.Conversation ?? string.Empty,
            "ptt_vision" => cfg.PttVision ?? string.Empty,
            "ptt_clipboard" => cfg.PttClipboard ?? string.Empty,
            "ptt_voice_only" => cfg.PttVoiceOnly ?? string.Empty,
            "stop_speaking" => cfg.StopSpeaking ?? string.Empty,
            "toggle_mute" => cfg.ToggleMute ?? string.Empty,
            "snap_vision" => cfg.SnapVision ?? string.Empty,
            _ => string.Empty,
        };

    private static void SetControllerHotkey(ControllerHotkeysConfigView cfg, string actionKey, string value)
    {
        string text = value ?? string.Empty;
        switch (actionKey)
        {
            case "conversation":
                cfg.Conversation = text;
                break;
            case "ptt_vision":
                cfg.PttVision = text;
                break;
            case "ptt_clipboard":
                cfg.PttClipboard = text;
                break;
            case "ptt_voice_only":
                cfg.PttVoiceOnly = text;
                break;
            case "stop_speaking":
                cfg.StopSpeaking = text;
                break;
            case "toggle_mute":
                cfg.ToggleMute = text;
                break;
            case "snap_vision":
                cfg.SnapVision = text;
                break;
        }
    }

    private static string NormalizeControllerDeviceMode(string? value) =>
        string.Equals((value ?? string.Empty).Trim(), "slot", StringComparison.OrdinalIgnoreCase)
            ? "slot"
            : "auto";

    private static string NormalizeControllerGlyphStyle(string? value)
    {
        string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return normalized is "xbox" or "playstation" or "nintendo" ? normalized : "auto";
    }

    private static string NormalizeControllerActivationMode(string? value) =>
        string.Equals((value ?? string.Empty).Trim(), "long_press", StringComparison.OrdinalIgnoreCase)
            ? "long_press"
            : "chord";

    private static string NormalizeControllerVoiceTriggerMode(string? value) =>
        string.Equals((value ?? string.Empty).Trim(), "hold", StringComparison.OrdinalIgnoreCase)
            ? "hold"
            : "tap";

    private void RaiseAllDraftProperties()
    {
        SyncModelPresetOptions();
        OnPropertyChanged(nameof(Draft));
        OnPropertyChanged(nameof(Baseline));
        OnPropertyChanged(nameof(AreLegacyTurnLimitsVisible));
        OnPropertyChanged(nameof(AreAutoCompactThresholdsVisible));
        OnPropertyChanged(nameof(RecordingMode));
        OnPropertyChanged(nameof(RecordingModeDescription));
        OnPropertyChanged(nameof(SilenceDetector));
        OnPropertyChanged(nameof(SilenceDetectorToolTip));
        OnPropertyChanged(nameof(SilenceDetectorOptions));
        OnPropertyChanged(nameof(ShowSilenceSettings));
        OnPropertyChanged(nameof(ShowRmsThresholdSettings));
        OnPropertyChanged(nameof(ShowVadThresholdSettings));
        OnPropertyChanged(nameof(ShowVadThresholdMarker));
        OnPropertyChanged(nameof(ShowSilenceThresholdMarker));
        OnPropertyChanged(nameof(SilenceThresholdMarkerFraction));
        OnPropertyChanged(nameof(VadThresholdText));
        OnPropertyChanged(nameof(VadThresholdValue));
        OnPropertyChanged(nameof(VadThresholdLabel));
        OnPropertyChanged(nameof(VadThresholdMarkerFraction));
        OnPropertyChanged(nameof(VadThresholdError));
        OnPropertyChanged(nameof(SilenceDetectorError));
        NotifyVadStatusIfChanged(force: true);
        OnPropertyChanged(nameof(MicTestSpeechProbabilityText));
        OnPropertyChanged(nameof(SpeechProbabilityBarFraction));
        OnPropertyChanged(nameof(HasMicTestSpeechProbability));
        OnPropertyChanged(nameof(ShowSpeechProbabilityMeter));
        OnPropertyChanged(nameof(ShowMicTestMeter));
        OnPropertyChanged(nameof(SilenceStopMsText));
        OnPropertyChanged(nameof(SilenceThresholdRmsText));
        OnPropertyChanged(nameof(MinSpeechMsText));
        OnPropertyChanged(nameof(NoSpeechTimeoutMsText));
        OnPropertyChanged(nameof(SelectedThemeKey));
        OnPropertyChanged(nameof(SpeakTypedReplies));
        OnPropertyChanged(nameof(MinimizeToTray));
        OnPropertyChanged(nameof(CloseToTray));
        OnPropertyChanged(nameof(InputDevice));
        OnPropertyChanged(nameof(SelectedInputDevice));
        OnPropertyChanged(nameof(OutputDevice));
        OnPropertyChanged(nameof(SelectedOutputDevice));
        OnPropertyChanged(nameof(ChimesEnabled));
        OnPropertyChanged(nameof(ChimesVolumePercent));
        OnPropertyChanged(nameof(ChimesVolumeLabel));
        OnPropertyChanged(nameof(TtsVolumePercent));
        OnPropertyChanged(nameof(TtsVolumeLabel));
        OnPropertyChanged(nameof(Provider));
        OnPropertyChanged(nameof(ModelPresetOptions));
        OnPropertyChanged(nameof(ModelPresets));
        OnPropertyChanged(nameof(DefaultModelPlaceholder));
        OnPropertyChanged(nameof(Model));
        OnPropertyChanged(nameof(SelectedModelPreset));
        OnPropertyChanged(nameof(SelectedModelPresetOption));
        OnPropertyChanged(nameof(ModelDisplayText));
        OnPropertyChanged(nameof(IsModelDefaultPlaceholder));
        OnPropertyChanged(nameof(ShowRemoteApiBaseUrlRow));
        OnPropertyChanged(nameof(ShowLocalServerSection));
        OnPropertyChanged(nameof(SelectedLocalPreset));
        OnPropertyChanged(nameof(ApiKeyTitle));
        OnPropertyChanged(nameof(ApiKeyPlaceholder));
        OnPropertyChanged(nameof(ShowApiKeyGetKeyLink));
        OnPropertyChanged(nameof(ModelRefreshButtonText));
        OnPropertyChanged(nameof(ModelRefreshButtonAccessibleName));
        OnPropertyChanged(nameof(ModelRefreshToolTip));
        OnPropertyChanged(nameof(Effort));
        OnPropertyChanged(nameof(IsEffortEditable));
        OnPropertyChanged(nameof(ScreenMaxWidth));
        OnPropertyChanged(nameof(ScreenResolutionGuidance));
        OnPropertyChanged(nameof(ScreenResolutionSummaryText));
        OnPropertyChanged(nameof(SelectedProviderStatusText));
        OnPropertyChanged(nameof(SelectedProviderInstalled));
        OnPropertyChanged(nameof(HasSelectedProviderStatus));
        NotifyModelDiscoveryUi();
        OnPropertyChanged(nameof(AutoCompact));
        OnPropertyChanged(nameof(MaxTurnsText));
        OnPropertyChanged(nameof(IdleResetSecondsText));
        OnPropertyChanged(nameof(CompactAtTurnsText));
        OnPropertyChanged(nameof(CompactIdleSecondsText));
        OnPropertyChanged(nameof(CompactPrewarm));
        OnPropertyChanged(nameof(TtsEngine));
        OnPropertyChanged(nameof(SelectedTtsEngineDescriptor));
        OnPropertyChanged(nameof(IsPocketTtsSelected));
        OnPropertyChanged(nameof(IsSupertonicSelected));
        OnPropertyChanged(nameof(IsZonosSelected));
        OnPropertyChanged(nameof(IsKokoroTtsSelected));
        OnPropertyChanged(nameof(IsCuratedVoiceEngineSelected));
        OnPropertyChanged(nameof(CuratedVoiceAutomationName));
        OnPropertyChanged(nameof(CuratedVoiceToolTip));
        OnPropertyChanged(nameof(SelectedTtsEngineSystemUsageSummary));
        OnPropertyChanged(nameof(TtsVoiceDescription));
        OnPropertyChanged(nameof(IsTtsSpeedEnabled));
        OnPropertyChanged(nameof(TtsSpeedDescription));
        OnPropertyChanged(nameof(IsTtsDeviceEnabled));
        OnPropertyChanged(nameof(TtsDeviceDescription));
        OnPropertyChanged(nameof(PocketTtsVoice));
        OnPropertyChanged(nameof(SupertonicVoice));
        OnPropertyChanged(nameof(SupertonicSteps));
        OnPropertyChanged(nameof(SupertonicStepsOptionValue));
        OnPropertyChanged(nameof(ZonosVoice));
        OnPropertyChanged(nameof(ZonosUseGpu));
        OnPropertyChanged(nameof(ZonosIdleUnloadMinutes));
        OnPropertyChanged(nameof(ZonosIdleUnloadOptionValue));
        OnPropertyChanged(nameof(IsZonosServerBinaryInstalled));
        OnPropertyChanged(nameof(AreZonosWeightsInstalled));
        OnPropertyChanged(nameof(ShowZonosOptionsCard));
        OnPropertyChanged(nameof(ActiveCuratedVoiceId));
        OnPropertyChanged(nameof(ActiveTtsVoice));
        OnPropertyChanged(nameof(ShowPocketTtsStatusPanel));
        RaiseTtsStatusProperties(TtsEngineCatalog.PocketTts);
        RaiseTtsStatusProperties(TtsEngineCatalog.Supertonic);
        RaiseTtsStatusProperties(TtsEngineCatalog.Zonos);
        OnPropertyChanged(nameof(TtsVoice));
        OnPropertyChanged(nameof(TtsSpeedText));
        OnPropertyChanged(nameof(TtsSpeedValue));
        OnPropertyChanged(nameof(TtsSpeedLabel));
        OnPropertyChanged(nameof(TtsSpeedSliderMinimum));
        OnPropertyChanged(nameof(TtsSpeedSliderMaximum));
        OnPropertyChanged(nameof(TtsSpeedOutOfRangeHint));
        OnPropertyChanged(nameof(HasTtsSpeedOutOfRangeHint));
        OnPropertyChanged(nameof(SttDevice));
        OnPropertyChanged(nameof(TtsDevice));
        OnPropertyChanged(nameof(SttActiveDeviceCaption));
        OnPropertyChanged(nameof(TtsActiveDeviceCaption));
        OnPropertyChanged(nameof(EngineSttDescription));
        OnPropertyChanged(nameof(EngineTtsDescription));
        OnPropertyChanged(nameof(EngineLlmProviderLabel));
        OnPropertyChanged(nameof(EngineComputeDevicesText));
        OnPropertyChanged(nameof(AiModelSummaryText));
        OnPropertyChanged(nameof(SoulSummaryText));
        OnPropertyChanged(nameof(VoiceAudioSummaryText));
        OnPropertyChanged(nameof(HotkeysSummaryText));
        OnPropertyChanged(nameof(ControllerEnabled));
        OnPropertyChanged(nameof(ControllerDeviceMode));
        OnPropertyChanged(nameof(ControllerDeviceSlot));
        OnPropertyChanged(nameof(ControllerDeviceOptionValue));
        OnPropertyChanged(nameof(ControllerGlyphStyle));
        OnPropertyChanged(nameof(ControllerActivationMode));
        OnPropertyChanged(nameof(IsControllerLongPress));
        OnPropertyChanged(nameof(ControllerHoldThresholdMs));
        OnPropertyChanged(nameof(ControllerHoldThresholdLabel));
        OnPropertyChanged(nameof(ControllerVoiceTriggerMode));
        OnPropertyChanged(nameof(HasConnectedController));
        OnPropertyChanged(nameof(ControllerStatusDotState));
        OnPropertyChanged(nameof(ControllerStatusText));
        OnPropertyChanged(nameof(HasAnyControllerBinding));
        OnPropertyChanged(nameof(GamesProfilesSummaryText));
        OnPropertyChanged(nameof(SystemHealthOverviewText));
        OnPropertyChanged(nameof(MuteVoiceReplies));
        OnPropertyChanged(nameof(MemoryAutoCapture));
        OnPropertyChanged(nameof(MemoryConfirmMassChanges));
        OnPropertyChanged(nameof(Poe2Enabled));
        OnPropertyChanged(nameof(CanEditAutoStageCopiedItems));
        OnPropertyChanged(nameof(AutoStageCopiedItems));
        OnPropertyChanged(nameof(CanEditWikiLookupEnabled));
        OnPropertyChanged(nameof(WikiLookupEnabled));
        OnPropertyChanged(nameof(CanEditWikiCacheIcons));
        OnPropertyChanged(nameof(WikiCacheIcons));
        OnPropertyChanged(nameof(CanEditRequirePoe2ItemOnF10));
        OnPropertyChanged(nameof(RequirePoe2ItemOnF10));
        OnPropertyChanged(nameof(Pob2BuildPath));
        OnPropertyChanged(nameof(ClientLogPath));
        OnPropertyChanged(nameof(TradeLeague));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowLoadError));
        OnPropertyChanged(nameof(ShowContent));
    }

    // ----- Live updates -----

    public void Update(UiSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => Update(snapshot));
            return;
        }

        NotifyTtsReadyIfChanged(snapshot.Engine);
        NotifyVadReadyIfChanged();
        Profiles.SetActiveProfile(snapshot.ActiveProfile);
        if (!string.Equals(
                _lastSoulProfileKey,
                snapshot.ActiveProfile,
                StringComparison.OrdinalIgnoreCase))
        {
            _lastSoulProfileKey = snapshot.ActiveProfile;
            Soul.RefreshActiveProfile();
            RefreshFeedbackPreviewIfOpen();
        }

        UpdateLive(snapshot.ClientLog, snapshot.Engine);
        if (snapshot.State == UiState.Listening)
        {
            StopMicTest();
            StopVoicePreview();
        }

        if (snapshot.Ui is { } ui)
        {
            RefreshUiSettings(ui);
        }

        if (snapshot.Engine is { } engine)
        {
            RefreshEngineLlmSettings(engine);
        }
    }

    private void RefreshEngineLlmSettings(EngineStatus engine)
    {
        if (IsLoading || IsDirty || IsAnyHotkeyRecording || Draft is null || Baseline is null)
        {
            return;
        }

        string provider = LlmProviderCatalog.NormalizeKey(engine.LlmProvider);
        string model = (engine.LlmModel ?? string.Empty).Trim();
        string effort = (engine.LlmEffort ?? string.Empty).Trim().ToLowerInvariant();
        if (string.Equals(LlmProviderCatalog.NormalizeKey(Draft.Llm.Provider), provider, StringComparison.Ordinal)
            && string.Equals(Draft.Llm.Model, model, StringComparison.Ordinal)
            && string.Equals(Draft.Llm.Effort, effort, StringComparison.Ordinal)
            && string.Equals(LlmProviderCatalog.NormalizeKey(Baseline.Llm.Provider), provider, StringComparison.Ordinal)
            && string.Equals(Baseline.Llm.Model, model, StringComparison.Ordinal)
            && string.Equals(Baseline.Llm.Effort, effort, StringComparison.Ordinal))
        {
            return;
        }

        string previousProvider = LlmProviderCatalog.NormalizeKey(Draft.Llm.Provider);
        bool providerChanged = !string.Equals(previousProvider, provider, StringComparison.Ordinal);
        if (providerChanged)
        {
            ResetModelDiscoveryForScopeChange();
            _localEndpointRefreshPendingAfterSave = false;
        }

        Draft.Llm.Provider = provider;
        Draft.Llm.Model = model;
        Draft.Llm.Effort = effort;
        Baseline.Llm.Provider = provider;
        Baseline.Llm.Model = model;
        Baseline.Llm.Effort = effort;
        ResolveAndStoreModelDiscoverySnapshot(provider);
        SyncModelPresetOptions();
        OnPropertyChanged(nameof(Provider));
        OnPropertyChanged(nameof(ModelPresetOptions));
        OnPropertyChanged(nameof(ModelPresets));
        OnPropertyChanged(nameof(DefaultModelPlaceholder));
        OnPropertyChanged(nameof(Model));
        OnPropertyChanged(nameof(SelectedModelPreset));
        OnPropertyChanged(nameof(SelectedModelPresetOption));
        OnPropertyChanged(nameof(ModelDisplayText));
        OnPropertyChanged(nameof(IsModelDefaultPlaceholder));
        OnPropertyChanged(nameof(Effort));
        OnPropertyChanged(nameof(IsEffortEditable));
        OnPropertyChanged(nameof(ScreenMaxWidth));
        OnPropertyChanged(nameof(ScreenResolutionGuidance));
        OnPropertyChanged(nameof(ScreenResolutionSummaryText));
        NotifyModelDiscoveryUi();
        OnPropertyChanged(nameof(SelectedProviderStatusText));
        OnPropertyChanged(nameof(SelectedProviderInstalled));
        OnPropertyChanged(nameof(HasSelectedProviderStatus));
        OnPropertyChanged(nameof(AiModelSummaryText));
        OnPropertyChanged(nameof(EngineLlmProviderLabel));
        RefreshApiKeyStatusForCurrentProvider();
        NotifyAiProviderModeChanged();
        RefreshErrors();
    }

    private ProviderAvailability? TryDetectProvider(string provider)
    {
        if (_providerDetector is null)
        {
            return null;
        }

        string key = LlmProviderCatalog.NormalizeKey(provider);
        if (!LlmProviderCatalog.IsKnown(key))
        {
            key = LlmProviderCatalog.DefaultProviderKey;
        }

        _availabilityByProvider ??= new Dictionary<string, ProviderAvailability>(StringComparer.Ordinal);
        if (!_availabilityByProvider.TryGetValue(key, out ProviderAvailability? availability))
        {
            availability = _providerDetector.Detect(key);
            _availabilityByProvider[key] = availability;
        }

        return availability;
    }

    private void RefreshUiSettings(UiSettingsView ui)
    {
        if (IsLoading || IsDirty || IsAnyHotkeyRecording || Draft is null || Baseline is null)
        {
            return;
        }

        bool changed = false;
        bool recordingModeChanged = false;
        bool detectorChanged = false;
        bool vadThresholdChanged = false;

        if (ui.RecordingMode is "hold" or "tap_silence" or "open_mic"
            && (!string.Equals(Draft.Audio.RecordingMode, ui.RecordingMode, StringComparison.Ordinal)
                || !string.Equals(Baseline.Audio.RecordingMode, ui.RecordingMode, StringComparison.Ordinal)))
        {
            Draft.Audio.RecordingMode = ui.RecordingMode;
            Baseline.Audio.RecordingMode = ui.RecordingMode;
            recordingModeChanged = true;
            changed = true;
        }

        if (Draft.Ui.SpeakTypedReplies != ui.SpeakTypedReplies
            || Baseline.Ui.SpeakTypedReplies != ui.SpeakTypedReplies)
        {
            Draft.Ui.SpeakTypedReplies = ui.SpeakTypedReplies;
            Baseline.Ui.SpeakTypedReplies = ui.SpeakTypedReplies;
            changed = true;
            OnPropertyChanged(nameof(SpeakTypedReplies));
        }

        if (Draft.Ui.MinimizeToTray != ui.MinimizeToTray
            || Baseline.Ui.MinimizeToTray != ui.MinimizeToTray)
        {
            Draft.Ui.MinimizeToTray = ui.MinimizeToTray;
            Baseline.Ui.MinimizeToTray = ui.MinimizeToTray;
            changed = true;
            OnPropertyChanged(nameof(MinimizeToTray));
        }

        if (Draft.Ui.CloseToTray != ui.CloseToTray
            || Baseline.Ui.CloseToTray != ui.CloseToTray)
        {
            Draft.Ui.CloseToTray = ui.CloseToTray;
            Baseline.Ui.CloseToTray = ui.CloseToTray;
            changed = true;
            OnPropertyChanged(nameof(CloseToTray));
        }

        if (Draft.Audio.TtsMuted != ui.TtsMuted || Baseline.Audio.TtsMuted != ui.TtsMuted)
        {
            Draft.Audio.TtsMuted = ui.TtsMuted;
            Baseline.Audio.TtsMuted = ui.TtsMuted;
            changed = true;
            OnPropertyChanged(nameof(MuteVoiceReplies));
        }

        string uiDetector = (ui.SilenceDetector ?? string.Empty).Trim().ToLowerInvariant();
        if (uiDetector is "vad" or "rms"
            && (!string.Equals(Draft.Audio.SilenceDetector, uiDetector, StringComparison.Ordinal)
                || !string.Equals(Baseline.Audio.SilenceDetector, uiDetector, StringComparison.Ordinal)))
        {
            Draft.Audio.SilenceDetector = uiDetector;
            Baseline.Audio.SilenceDetector = uiDetector;
            detectorChanged = true;
            changed = true;
        }

        if (double.IsFinite(ui.VadThreshold)
            && (Math.Abs(Draft.Audio.VadThreshold - ui.VadThreshold) > 1e-12
                || Math.Abs(Baseline.Audio.VadThreshold - ui.VadThreshold) > 1e-12))
        {
            Draft.Audio.VadThreshold = ui.VadThreshold;
            Baseline.Audio.VadThreshold = ui.VadThreshold;
            _vadThresholdParseError = null;
            _vadThresholdText = ui.VadThreshold.ToString(CultureInfo.InvariantCulture);
            vadThresholdChanged = true;
            changed = true;
        }

        if (recordingModeChanged)
        {
            OnPropertyChanged(nameof(RecordingMode));
            OnPropertyChanged(nameof(RecordingModeDescription));
            OnPropertyChanged(nameof(ShowSilenceSettings));
            OnPropertyChanged(nameof(ShowSilenceThresholdMarker));
            OnPropertyChanged(nameof(SilenceThresholdMarkerFraction));
        }

        if (recordingModeChanged || detectorChanged)
        {
            OnPropertyChanged(nameof(SilenceDetector));
            OnPropertyChanged(nameof(SilenceDetectorToolTip));
            OnPropertyChanged(nameof(ShowRmsThresholdSettings));
            OnPropertyChanged(nameof(ShowVadThresholdSettings));
            OnPropertyChanged(nameof(ShowVadThresholdMarker));
            OnPropertyChanged(nameof(ShowSilenceThresholdMarker));
            OnPropertyChanged(nameof(ShowSpeechProbabilityMeter));
            OnPropertyChanged(nameof(SilenceThresholdMarkerFraction));
            OnPropertyChanged(nameof(VadThresholdMarkerFraction));
            NotifyVadStatusIfChanged(force: true);
        }

        if (vadThresholdChanged)
        {
            OnPropertyChanged(nameof(VadThresholdText));
            OnPropertyChanged(nameof(VadThresholdValue));
            OnPropertyChanged(nameof(VadThresholdLabel));
            OnPropertyChanged(nameof(VadThresholdMarkerFraction));
        }

        if (changed)
        {
            UpdateComputedState();
        }
    }

    // ----- Audio test -----

    public void ToggleMicTest()
    {
        if (IsMicTesting)
        {
            StopMicTest();
            return;
        }

        if (_audioTest is null || Draft is null)
        {
            return;
        }

        RequestAudioTestFlush();
        StopVoicePreview();
        AudioTestError = null;
        IsMicTesting = true;
        MicTestLevel = 0;
        MicTestLevelText = "0.000";
        SetMicTestSpeechProbability(null);
        TriggerVadWarmup();
        int session = ++_micTestSession;
        try
        {
            _audioTest.StartMicTest(
                Draft.Audio.InputDevice,
                level => _dispatcher.BeginInvoke(() => OnMicTestLevel(session, level)),
                error => _dispatcher.BeginInvoke(() => OnMicTestError(session, error)),
                probability => _dispatcher.BeginInvoke(() => OnMicTestSpeechProbability(session, probability)));
        }
        catch (Exception ex)
        {
            OnMicTestError(session, ex.Message);
        }
    }

    public void StopMicTest()
    {
        _micTestSession++;
        if (_audioTest is not null)
        {
            try
            {
                _audioTest.StopMicTest();
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Failed to stop microphone test: {ex}");
            }
        }

        IsMicTesting = false;
        MicTestLevel = 0;
        MicTestLevelText = "--";
        SetMicTestSpeechProbability(null);
    }

    private void OnMicTestLevel(int session, float level)
    {
        if (session != _micTestSession || !IsMicTesting)
        {
            return;
        }

        double clamped = float.IsFinite(level) ? Math.Clamp(level, 0f, 1f) : 0;
        MicTestLevel = clamped;
        MicTestLevelText = clamped.ToString("0.000", CultureInfo.InvariantCulture);
    }

    private void OnMicTestSpeechProbability(int session, float? probability)
    {
        if (session != _micTestSession || !IsMicTesting)
        {
            return;
        }

        SetMicTestSpeechProbability(probability);
    }

    private void SetMicTestSpeechProbability(float? probability)
    {
        float? next = probability is float value && float.IsFinite(value)
            ? Math.Clamp(value, 0f, 1f)
            : null;
        _micTestSpeechProbability = next;
        OnPropertyChanged(nameof(MicTestSpeechProbabilityText));
        OnPropertyChanged(nameof(SpeechProbabilityBarFraction));
        OnPropertyChanged(nameof(HasMicTestSpeechProbability));
        OnPropertyChanged(nameof(ShowSpeechProbabilityMeter));
    }

    private void OnMicTestError(int session, string error)
    {
        if (session != _micTestSession || !IsMicTesting)
        {
            return;
        }

        IsMicTesting = false;
        MicTestLevel = 0;
        MicTestLevelText = "--";
        SetMicTestSpeechProbability(null);
        AudioTestError = string.IsNullOrWhiteSpace(error) ? "Microphone test failed." : error;
    }

    public async Task ToggleVoicePreviewAsync()
    {
        if (IsTestingVoice)
        {
            StopVoicePreview();
            return;
        }

        if (!CanTestVoice || _voicePreview is null || Draft is null || _disposed)
        {
            if (IsZonosSelected && IsZonosSidecarMissing)
            {
                HandleZonosSidecarMissing(TtsEngineCatalog.Zonos);
            }

            return;
        }

        await FlushPendingSaveAsync().ConfigureAwait(true);
        if (_disposed || !CanTestVoice || _voicePreview is null || Draft is null)
        {
            return;
        }

        StopMicTest();
        VoicePreviewError = null;
        VoicePreviewStatus = string.Empty;
        IsTestingVoice = true;
        VoicePreviewStatus = "Playing voice preview";
        int session = ++_voicePreviewSession;
        _voicePreviewCts?.Dispose();
        var cts = new CancellationTokenSource();
        _voicePreviewCts = cts;

        string engine = TtsEngine;
        string voice = ActiveTtsVoice.Trim();
        double speed = Draft.Tts.Speed;
        double volume = Draft.Tts.Volume;
        string? output = Draft.Audio.OutputDevice;
        try
        {
            if (_downloadableEngines.TryGetValue(engine, out DownloadableEngineState? state)
                && state.Manager is not null)
            {
                TtsEngineDownloadStatus status = ReadEngineStatusOrDefault(state);
                bool voiceInstalled = status.InstalledVoices.Any(
                    installed => string.Equals(installed, voice, StringComparison.OrdinalIgnoreCase));
                if (!voiceInstalled)
                {
                    VoicePreviewStatus = "Downloading voice...";
                    await state.Manager
                        .EnsureVoiceAsync(voice, null, cts.Token)
                        .ConfigureAwait(true);
                    if (session != _voicePreviewSession || _disposed)
                    {
                        return;
                    }

                    RefreshEngineModelStatus(engine);
                    VoicePreviewStatus = "Playing voice preview";
                }
            }

            VoicePreviewResult result = await _voicePreview
                .PlayPreviewAsync(
                    new VoicePreviewRequest(
                        VoicePreviewDefaults.SampleText,
                        voice,
                        speed,
                        output,
                        engine,
                        volume),
                    cts.Token)
                .ConfigureAwait(true);
            if (session != _voicePreviewSession || _disposed)
            {
                return;
            }

            IsTestingVoice = false;
            if (result.Cancelled)
            {
                VoicePreviewStatus = string.Empty;
            }
            else if (result.Ok)
            {
                VoicePreviewStatus = "Preview complete";
                VoicePreviewError = null;
            }
            else
            {
                string error = string.IsNullOrWhiteSpace(result.Error)
                    ? "Could not play voice preview."
                    : result.Error;
                VoicePreviewError = error;
                VoicePreviewStatus = string.Empty;
                _toasts.ShowError(error);
            }
        }
        catch (OperationCanceledException)
        {
            if (session == _voicePreviewSession && !_disposed)
            {
                IsTestingVoice = false;
                VoicePreviewStatus = string.Empty;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (session == _voicePreviewSession && !_disposed)
            {
                string detail = RelativeTimeFormatter.ErrorText(ex);
                string error = detail.Length > 0
                    ? $"Could not play voice preview: {detail}"
                    : "Could not play voice preview.";
                IsTestingVoice = false;
                VoicePreviewStatus = string.Empty;
                VoicePreviewError = error;
                _toasts.ShowError(error);
            }
        }
        finally
        {
            if (session == _voicePreviewSession)
            {
                IsTestingVoice = false;
                if (ReferenceEquals(_voicePreviewCts, cts))
                {
                    _voicePreviewCts = null;
                    cts.Dispose();
                }
            }
        }
    }

    public void StopVoicePreview()
    {
        _voicePreviewSession++;
        CancellationTokenSource? cts = _voicePreviewCts;
        _voicePreviewCts = null;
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

        if (_voicePreview is not null)
        {
            try
            {
                _voicePreview.StopPreview();
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Failed to stop voice preview: {ex}");
            }
        }

        IsTestingVoice = false;
        VoicePreviewStatus = string.Empty;
    }

    private async Task PlayTestChimeAsync()
    {
        if (_audioTest is null || Draft is null || IsPlayingTestChime)
        {
            return;
        }

        AudioTestError = null;
        IsPlayingTestChime = true;
        try
        {
            await FlushPendingSaveAsync().ConfigureAwait(true);
            if (_disposed || Draft is null)
            {
                return;
            }

            await _audioTest
                .PlayTestChimeAsync(Draft.Audio.OutputDevice, Draft.Audio.ChimesVolume, CancellationToken.None)
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            string detail = RelativeTimeFormatter.ErrorText(ex);
            AudioTestError = detail.Length > 0 ? detail : "Could not play test chime.";
            _toasts.ShowError(detail.Length > 0 ? $"Could not play test chime: {detail}" : "Could not play test chime");
        }
        finally
        {
            IsPlayingTestChime = false;
        }
    }

    private sealed class DownloadableEngineState
    {
        public DownloadableEngineState(
            TtsEngineRowViewModel row,
            ITtsModelManager? manager,
            long defaultCoreBytes)
        {
            Row = row;
            Manager = manager;
            DefaultCoreBytes = defaultCoreBytes;
        }

        public TtsEngineRowViewModel Row { get; }

        public ITtsModelManager? Manager { get; }

        public long DefaultCoreBytes { get; }

        public int DownloadSession { get; set; }

        public CancellationTokenSource? DownloadCts { get; set; }
    }

    private sealed class PocketTtsModelManagerAdapter(IPocketTtsModelManager inner) : ITtsModelManager
    {
        public string EngineKey => TtsEngineCatalog.PocketTts;

        public TtsEngineDownloadStatus GetStatus() => ConvertPocketStatus(inner.GetStatus());

        public async Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default) =>
            ConvertPocketStatus(await inner.EnsureCoreModelsAsync(progress, ct).ConfigureAwait(false));

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default) =>
            inner.EnsureVoiceAsync(voiceId, progress, ct);

        public void CancelActiveDownload() => inner.CancelActiveDownload();

        private static TtsEngineDownloadStatus ConvertPocketStatus(PocketTtsModelStatus? status)
        {
            if (status is null)
            {
                return CreateDefaultEngineStatus(DefaultPocketTtsCoreBytes);
            }

            TtsEngineDownloadState mappedState = status.State switch
            {
                Backseat.Core.Contracts.PocketTtsDownloadState.Downloading => TtsEngineDownloadState.Downloading,
                Backseat.Core.Contracts.PocketTtsDownloadState.Ready => TtsEngineDownloadState.Ready,
                Backseat.Core.Contracts.PocketTtsDownloadState.Error => TtsEngineDownloadState.Error,
                _ => TtsEngineDownloadState.NotDownloaded,
            };
            return new TtsEngineDownloadStatus(
                mappedState,
                status.CoreFilesPresent,
                status.DownloadedBytes,
                status.TotalCoreBytes,
                status.ProgressFraction,
                status.InstalledVoices,
                status.ErrorMessage);
        }
    }

    private void InitializeTtsEngineRows()
    {
        ITtsModelManager? pocketAdapter = _pocketTtsModelManager is not null
            ? new PocketTtsModelManagerAdapter(_pocketTtsModelManager)
            : null;
        string selectedEngine = TtsEngine;

        for (int index = 0; index < TtsEngineCatalog.Engines.Count; index++)
        {
            TtsEngineDescriptor descriptor = TtsEngineCatalog.Engines[index];
            ITtsModelManager? manager = descriptor.Key switch
            {
                TtsEngineCatalog.PocketTts => pocketAdapter,
                TtsEngineCatalog.Supertonic => _supertonicModelManager,
                TtsEngineCatalog.Zonos => _zonosModelManager,
                _ => null,
            };
            long defaultBytes = descriptor.Key switch
            {
                TtsEngineCatalog.PocketTts => DefaultPocketTtsCoreBytes,
                TtsEngineCatalog.Supertonic => DefaultSupertonicCoreBytes,
                TtsEngineCatalog.Zonos => DefaultZonosCoreBytes,
                _ => 0,
            };

            var row = new TtsEngineRowViewModel(
                descriptor,
                showTopDivider: index > 0,
                defaultCoreBytes: defaultBytes,
                onSelect: key => TtsEngine = key,
                onDownload: DownloadEngineAsync,
                onCancelDownload: CancelEngineDownload,
                onDownloadError: ex => OnEngineDownloadCommandError(descriptor.Key, ex),
                canSelectEngine: () => Draft is not null,
                hasModelManager: () => manager is not null,
                onSidecarMissing: TtsEngineCatalog.IsZonos(descriptor.Key) ? HandleZonosSidecarMissing : null,
                isSidecarInstalled: TtsEngineCatalog.IsZonos(descriptor.Key)
                    ? () => _zonosModelManager?.IsServerBinaryInstalled == true
                    : null);

            if (TtsEngineCatalog.IsZonos(descriptor.Key))
            {
                row.SetUseGpu(ZonosUseGpu);
            }

            row.UpdateSelection(string.Equals(selectedEngine, descriptor.Key, StringComparison.Ordinal));
            TtsEngineRows.Add(row);
            _ttsEngineRowsByKey[descriptor.Key] = row;

            if (descriptor.RequiresDownload)
            {
                var state = new DownloadableEngineState(row, manager, defaultBytes);
                _downloadableEngines[descriptor.Key] = state;
                row.UpdateStatus(ReadEngineStatusOrDefault(state));
            }
        }
    }

    private void SyncTtsEngineRowSelections()
    {
        string selected = TtsEngine;
        foreach (TtsEngineRowViewModel row in TtsEngineRows)
        {
            if (TtsEngineCatalog.IsZonos(row.EngineKey))
            {
                row.SetUseGpu(ZonosUseGpu);
                if (_zonosModelManager is not null)
                {
                    row.SetSidecarInstalled(_zonosModelManager.IsServerBinaryInstalled);
                }
            }

            row.UpdateSelection(string.Equals(row.EngineKey, selected, StringComparison.Ordinal));
        }
    }

    private void SyncZonosIdleUnloadOptions()
    {
        int current = ZonosIdleUnloadMinutes;
        var desired = new List<SettingOption>(DefaultZonosIdleUnloadOptionList);
        string currentValue = current.ToString(CultureInfo.InvariantCulture);
        if (!desired.Any(option => string.Equals(option.Value, currentValue, StringComparison.Ordinal)))
        {
            desired.Add(new SettingOption(currentValue, $"{currentValue} min (custom)"));
        }

        if (_zonosIdleUnloadOptions.Count == desired.Count
            && _zonosIdleUnloadOptions.Zip(desired).All(pair =>
                string.Equals(pair.First.Value, pair.Second.Value, StringComparison.Ordinal)
                && string.Equals(pair.First.Label, pair.Second.Label, StringComparison.Ordinal)))
        {
            return;
        }

        _zonosIdleUnloadOptions.Clear();
        foreach (SettingOption option in desired)
        {
            _zonosIdleUnloadOptions.Add(option);
        }
    }

    private void CopyZonosBuildCommand()
    {
        string command = TtsEngineCatalog.ZonosBuildCommand;
        try
        {
            if (_copyToClipboard is not null)
            {
                _copyToClipboard(command);
            }
            else
            {
                System.Windows.Clipboard.SetText(command);
            }

            _zonosBuildCommandCopied = true;
            OnPropertyChanged(nameof(ZonosCopyBuildCommandLabel));
            _toasts.ShowSuccess("Copied ZONOS3-Mini build command.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _toasts.ShowError($"Could not copy command: {RelativeTimeFormatter.ErrorText(ex)}");
        }
    }

    public void RefreshFeedbackPreview()
    {
        FeedbackDebugInfoPreview = BuildFeedbackDebugInfo();
    }

    private void RefreshFeedbackPreviewIfOpen()
    {
        if (_isFeedbackPreviewOpen)
        {
            RefreshFeedbackPreview();
        }
    }

    private string BuildFeedbackDebugInfo()
    {
        ConfigView? draft = Draft;
        string profileKey = (draft?.ActiveProfile ?? _config.Config.ActiveProfileKey ?? string.Empty).Trim();
        string ttsEngineKey = TtsEngineCatalog.NormalizeKey(draft?.Tts.Engine);
        string ttsEngineName = TtsEngineCatalog.DisplayName(ttsEngineKey);
        string ttsVoice = ttsEngineKey switch
        {
            TtsEngineCatalog.PocketTts => TtsEngineCatalog.NormalizePocketVoice(draft?.Tts.PocketVoice),
            TtsEngineCatalog.Supertonic => TtsEngineCatalog.NormalizeSupertonicVoice(draft?.Tts.SupertonicVoice),
            TtsEngineCatalog.Zonos => TtsEngineCatalog.NormalizeZonosVoice(draft?.Tts.ZonosVoice),
            _ => (draft?.Tts.Voice ?? string.Empty).Trim(),
        };
        string sttModel = (draft?.Stt.Model ?? Engine?.SttModel ?? string.Empty).Trim();
        string themeLabel = ThemeCatalog.GetDescriptor(draft?.Ui.Theme).Label;

        return SanitizedDebugInfoBuilder.Build(new SanitizedDebugInfoInput
        {
            InstallMode = ResolveInstallModeLabel(),
            GameName = Soul.ActiveGameDisplayName,
            ProfileKey = profileKey,
            ProviderId = draft?.Llm.Provider ?? LlmProviderCatalog.DefaultProviderKey,
            Model = draft?.Llm.Model ?? string.Empty,
            SttEngine = "Whisper",
            SttModel = sttModel,
            TtsEngine = ttsEngineName,
            TtsVoice = ttsVoice,
            Theme = themeLabel,
            AutoCompact = draft?.Llm.AutoCompact ?? true,
        });
    }

    private string ResolveInstallModeLabel()
    {
        try
        {
            UpdateInstallMode mode = _updateService is not null
                ? _updateService.InstallMode
                : (_installModeDetector ?? new InstallModeDetector()).Detect();
            return mode == UpdateInstallMode.InnoSetupPerUser
                ? "Installer"
                : "Portable / Development";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Could not resolve install mode for feedback: {ex.Message}");
            return string.Empty;
        }
    }

    private void CopyFeedbackDebugInfo()
    {
        string debugInfo = BuildFeedbackDebugInfo();
        FeedbackDebugInfoPreview = debugInfo;
        try
        {
            if (_copyToClipboard is not null)
            {
                _copyToClipboard(debugInfo);
            }
            else
            {
                System.Windows.Clipboard.SetText(debugInfo);
            }

            SetFeedbackStatus("Copied safe debug info to clipboard.", isError: false);
            _toasts.ShowSuccess("Copied safe debug info to clipboard.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetFeedbackStatus("Could not copy debug info. Please try again.", isError: true);
            _toasts.ShowError("Could not copy debug info. Please try again.");
        }
    }

    private void OpenFeedbackLink(string? rawUrl, string label)
    {
        if (!FeedbackLinks.TryParseExternalHttpsUri(rawUrl, out Uri? uri) || uri is null)
        {
            string message = $"Could not open the {label} link because it is not a valid HTTPS address.";
            SetFeedbackStatus(message, isError: true);
            _toasts.ShowError(message);
            return;
        }

        try
        {
            _openExternalUri(uri);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string message = $"Could not open the {label} link in your browser.";
            SetFeedbackStatus(message, isError: true);
            _toasts.ShowError(message);
        }
    }

    private void SetFeedbackStatus(string message, bool isError)
    {
        FeedbackStatusIsError = isError;
        FeedbackStatusText = message;
    }

    private static void DefaultFeedbackOpenExternalUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!FeedbackLinks.TryParseExternalHttpsUri(uri.AbsoluteUri, out Uri? validated) || validated is null)
        {
            return;
        }

        using Process? process = Process.Start(new ProcessStartInfo(validated.AbsoluteUri)
        {
            UseShellExecute = true,
        });
    }

    private void HandleZonosSidecarMissing(string engineKey)
    {
        _ = engineKey;
        string message = "Studio Natural weights are ready, but zonos3-server.exe is not built yet. Open Setup steps on its engine row once.";
        VoicePreviewStatus = message;
        _toasts.ShowError(message);
    }

    private void CancelZonosVoiceEnsure(bool clearDownloadingStatus)
    {
        Interlocked.Increment(ref _zonosVoiceEnsureSession);
        CancelPendingZonosVoiceEnsureCts();
        if (clearDownloadingStatus
            && VoicePreviewStatus.StartsWith("Downloading voice ", StringComparison.Ordinal))
        {
            VoicePreviewStatus = string.Empty;
        }
    }

    private void CancelPendingZonosVoiceEnsureCts()
    {
        CancellationTokenSource? previous = Interlocked.Exchange(ref _zonosVoiceEnsureCts, null);
        if (previous is null)
        {
            return;
        }

        try
        {
            previous.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void EnsureZonosVoiceDownloadedInBackground(string voiceId)
    {
        if (Volatile.Read(ref _disposed) || _zonosModelManager is null || string.IsNullOrWhiteSpace(voiceId))
        {
            return;
        }

        int session = Interlocked.Increment(ref _zonosVoiceEnsureSession);
        CancelPendingZonosVoiceEnsureCts();

        TtsEngineDownloadStatus status;
        try
        {
            status = _zonosModelManager.GetStatus();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ClearStaleZonosDownloadingStatus();
            Trace.TraceWarning($"Failed to inspect ZONOS3-Mini status before voice ensure: {ex.Message}");
            return;
        }

        if (status.InstalledVoices.Any(installed => string.Equals(installed, voiceId, StringComparison.OrdinalIgnoreCase)))
        {
            ClearStaleZonosDownloadingStatus();
            return;
        }

        var cts = new CancellationTokenSource();
        CancellationTokenSource? overwritten = Interlocked.Exchange(ref _zonosVoiceEnsureCts, cts);
        if (overwritten is not null)
        {
            try
            {
                overwritten.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (Volatile.Read(ref _disposed) || Volatile.Read(ref _zonosVoiceEnsureSession) != session)
        {
            Interlocked.CompareExchange(ref _zonosVoiceEnsureCts, null, cts);
            cts.Dispose();
            return;
        }

        VoicePreviewStatus = $"Downloading voice {voiceId}...";
        VoicePreviewError = null;
        IZonosModelManager manager = _zonosModelManager;
        _ = Task.Run(async () =>
        {
            try
            {
                await manager.EnsureVoiceAsync(voiceId, null, cts.Token).ConfigureAwait(false);
                if (Volatile.Read(ref _zonosVoiceEnsureSession) != session || Volatile.Read(ref _disposed))
                {
                    return;
                }

                void OnReady()
                {
                    if (Volatile.Read(ref _zonosVoiceEnsureSession) != session || Volatile.Read(ref _disposed))
                    {
                        return;
                    }

                    RefreshEngineModelStatus(TtsEngineCatalog.Zonos);
                    VoicePreviewStatus = $"Voice {voiceId} ready";
                }

                if (_dispatcher.CheckAccess())
                {
                    OnReady();
                }
                else
                {
                    _dispatcher.BeginInvoke(OnReady);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (Volatile.Read(ref _zonosVoiceEnsureSession) != session || Volatile.Read(ref _disposed))
                {
                    return;
                }

                void OnError()
                {
                    if (Volatile.Read(ref _zonosVoiceEnsureSession) != session || Volatile.Read(ref _disposed))
                    {
                        return;
                    }

                    string detail = RelativeTimeFormatter.ErrorText(ex);
                    string message = detail.Length > 0
                        ? $"Could not download voice '{voiceId}': {detail}"
                        : $"Could not download voice '{voiceId}'.";
                    VoicePreviewStatus = string.Empty;
                    VoicePreviewError = message;
                    _toasts.ShowError(message);
                }

                if (_dispatcher.CheckAccess())
                {
                    OnError();
                }
                else
                {
                    _dispatcher.BeginInvoke(OnError);
                }
            }
            finally
            {
                Interlocked.CompareExchange(ref _zonosVoiceEnsureCts, null, cts);
                cts.Dispose();
            }
        });
    }

    private void ClearStaleZonosDownloadingStatus()
    {
        if (VoicePreviewStatus.StartsWith("Downloading voice ", StringComparison.Ordinal))
        {
            VoicePreviewStatus = string.Empty;
        }
    }

    private void SyncSupertonicStepOptions()
    {
        int current = SupertonicSteps;
        var desired = new List<SettingOption>(DefaultSupertonicStepOptionList);
        string currentValue = current.ToString(CultureInfo.InvariantCulture);
        if (!desired.Any(option => string.Equals(option.Value, currentValue, StringComparison.Ordinal)))
        {
            desired.Add(new SettingOption(currentValue, $"{currentValue} steps (custom)"));
        }

        if (_supertonicStepOptions.Count == desired.Count
            && _supertonicStepOptions.Zip(desired).All(pair =>
                string.Equals(pair.First.Value, pair.Second.Value, StringComparison.Ordinal)
                && string.Equals(pair.First.Label, pair.Second.Label, StringComparison.Ordinal)))
        {
            return;
        }

        _supertonicStepOptions.Clear();
        foreach (SettingOption option in desired)
        {
            _supertonicStepOptions.Add(option);
        }
    }

    private void RefreshEngineModelStatus(string engineKey)
    {
        if (Volatile.Read(ref _disposed)
            || !_downloadableEngines.TryGetValue(engineKey, out DownloadableEngineState? state)
            || state.Manager is null)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (Volatile.Read(ref _disposed))
                {
                    return;
                }

                RefreshEngineModelStatus(engineKey);
            });
            return;
        }

        if (Volatile.Read(ref _disposed))
        {
            return;
        }

        ApplyEngineStatus(engineKey, ReadEngineStatusOrDefault(state));
    }

    private async Task DownloadEngineAsync(string engineKey)
    {
        if (_disposed
            || !_downloadableEngines.TryGetValue(engineKey, out DownloadableEngineState? state)
            || state.Manager is null
            || state.Row.IsDownloading)
        {
            return;
        }

        int session = ++state.DownloadSession;
        CancellationTokenSource? previousCts = state.DownloadCts;
        var cts = new CancellationTokenSource();
        state.DownloadCts = cts;
        if (previousCts is not null)
        {
            try
            {
                previousCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            previousCts.Dispose();
        }

        TtsEngineDownloadStatus initial = ReadEngineStatusOrDefault(state);
        long totalBytes = initial.TotalCoreBytes > 0 ? initial.TotalCoreBytes : state.DefaultCoreBytes;
        ApplyEngineStatus(engineKey, new TtsEngineDownloadStatus(
            TtsEngineDownloadState.Downloading,
            false,
            Math.Clamp(initial.DownloadedBytes, 0, totalBytes),
            totalBytes,
            Math.Clamp(initial.ProgressFraction, 0.0, 1.0),
            initial.InstalledVoices));

        var progress = new CallbackProgress<double>(fraction =>
        {
            double clamped = double.IsFinite(fraction) ? Math.Clamp(fraction, 0.0, 1.0) : 0.0;
            void Report()
            {
                if (_disposed || session != state.DownloadSession || !state.Row.IsDownloading)
                {
                    return;
                }

                long currentTotal = state.Row.Status.TotalCoreBytes > 0
                    ? state.Row.Status.TotalCoreBytes
                    : totalBytes;
                long currentBytes = (long)Math.Round(clamped * currentTotal, MidpointRounding.AwayFromZero);
                ApplyEngineStatus(engineKey, state.Row.Status with
                {
                    State = TtsEngineDownloadState.Downloading,
                    DownloadedBytes = Math.Clamp(currentBytes, 0, currentTotal),
                    TotalCoreBytes = currentTotal,
                    ProgressFraction = clamped,
                    ErrorMessage = string.Empty,
                });
            }

            if (_dispatcher.CheckAccess())
            {
                Report();
            }
            else
            {
                _dispatcher.BeginInvoke(Report);
            }
        });

        try
        {
            TtsEngineDownloadStatus completed = await state.Manager
                .EnsureCoreModelsAsync(progress, cts.Token)
                .ConfigureAwait(true);
            if (session != state.DownloadSession || _disposed)
            {
                return;
            }

            ApplyEngineStatus(engineKey, completed);
        }
        catch (OperationCanceledException)
        {
            if (session != state.DownloadSession || _disposed)
            {
                return;
            }

            TtsEngineDownloadStatus refreshed = ReadEngineStatusOrDefault(state);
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

            ApplyEngineStatus(engineKey, refreshed);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (session != state.DownloadSession || _disposed)
            {
                return;
            }

            string detail = RelativeTimeFormatter.ErrorText(ex);
            string message = detail.Length > 0
                ? detail
                : "Download failed. Check your connection and retry.";
            TtsEngineDownloadStatus refreshed = ReadEngineStatusOrDefault(state);
            ApplyEngineStatus(engineKey, refreshed with
            {
                State = TtsEngineDownloadState.Error,
                CoreFilesPresent = false,
                ErrorMessage = message,
            });
            _toasts.ShowError($"{ShortEngineLabel(engineKey)} download failed: {message}");
        }
        finally
        {
            if (ReferenceEquals(state.DownloadCts, cts))
            {
                state.DownloadCts = null;
                cts.Dispose();
            }
        }
    }

    private void CancelEngineDownload(string engineKey)
    {
        if (!_downloadableEngines.TryGetValue(engineKey, out DownloadableEngineState? state)
            || !state.Row.IsDownloading)
        {
            return;
        }

        state.DownloadSession++;
        CancellationTokenSource? cts = state.DownloadCts;
        state.DownloadCts = null;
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

        try
        {
            state.Manager?.CancelActiveDownload();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Failed to cancel {ShortEngineLabel(engineKey)} download: {ex}");
        }

        TtsEngineDownloadStatus refreshed = ReadEngineStatusOrDefault(state);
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

        ApplyEngineStatus(engineKey, refreshed);
    }

    private void OnEngineDownloadCommandError(string engineKey, Exception ex)
    {
        if (!_downloadableEngines.TryGetValue(engineKey, out DownloadableEngineState? state))
        {
            return;
        }

        string detail = RelativeTimeFormatter.ErrorText(ex);
        string message = detail.Length > 0
            ? detail
            : "Download failed. Check your connection and retry.";
        ApplyEngineStatus(engineKey, state.Row.Status with
        {
            State = TtsEngineDownloadState.Error,
            CoreFilesPresent = false,
            ErrorMessage = message,
        });
        _toasts.ShowError($"{ShortEngineLabel(engineKey)} download failed: {message}");
    }

    private static TtsEngineDownloadStatus ReadEngineStatusOrDefault(DownloadableEngineState state)
    {
        if (state.Manager is null)
        {
            return CreateDefaultEngineStatus(state.DefaultCoreBytes);
        }

        try
        {
            return state.Manager.GetStatus() ?? CreateDefaultEngineStatus(state.DefaultCoreBytes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Failed to read {state.Row.DisplayName} model status: {ex}");
            return CreateDefaultEngineStatus(state.DefaultCoreBytes);
        }
    }

    private static TtsEngineDownloadStatus CreateDefaultEngineStatus(long defaultCoreBytes) =>
        new(
            TtsEngineDownloadState.NotDownloaded,
            false,
            0,
            defaultCoreBytes,
            0.0,
            []);

    private void ApplyEngineStatus(string engineKey, TtsEngineDownloadStatus status)
    {
        if (!_downloadableEngines.TryGetValue(engineKey, out DownloadableEngineState? state))
        {
            return;
        }

        if (string.Equals(engineKey, TtsEngineCatalog.Zonos, StringComparison.Ordinal)
            && _zonosModelManager is not null)
        {
            state.Row.SetSidecarInstalled(_zonosModelManager.IsServerBinaryInstalled);
        }

        state.Row.UpdateStatus(status);
        RaiseTtsStatusProperties(engineKey);
        OnPropertyChanged(nameof(CanTestVoice));
        OnPropertyChanged(nameof(VoicePreviewHint));
        _toggleVoiceTestCommand?.NotifyCanExecuteChanged();
    }

    private void RaiseTtsStatusProperties(string engineKey)
    {
        if (string.Equals(engineKey, TtsEngineCatalog.PocketTts, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(PocketTtsDownloadState));
            OnPropertyChanged(nameof(IsPocketTtsNotDownloaded));
            OnPropertyChanged(nameof(IsPocketTtsDownloading));
            OnPropertyChanged(nameof(IsPocketTtsReady));
            OnPropertyChanged(nameof(IsPocketTtsError));
            OnPropertyChanged(nameof(PocketTtsDownloadProgressFraction));
            OnPropertyChanged(nameof(PocketTtsDownloadPercent));
            OnPropertyChanged(nameof(PocketTtsDownloadButtonLabel));
            OnPropertyChanged(nameof(PocketTtsStatusText));
            OnPropertyChanged(nameof(CanDownloadPocketTts));
            OnPropertyChanged(nameof(CanCancelPocketTtsDownload));
            _cancelPocketTtsDownloadCommand?.NotifyCanExecuteChanged();
        }
        else if (string.Equals(engineKey, TtsEngineCatalog.Supertonic, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(SupertonicDownloadState));
            OnPropertyChanged(nameof(IsSupertonicNotDownloaded));
            OnPropertyChanged(nameof(IsSupertonicDownloading));
            OnPropertyChanged(nameof(IsSupertonicReady));
            OnPropertyChanged(nameof(IsSupertonicError));
            OnPropertyChanged(nameof(SupertonicDownloadProgressFraction));
            OnPropertyChanged(nameof(SupertonicDownloadPercent));
            OnPropertyChanged(nameof(SupertonicDownloadButtonLabel));
            OnPropertyChanged(nameof(SupertonicStatusText));
            OnPropertyChanged(nameof(CanDownloadSupertonic));
            OnPropertyChanged(nameof(CanCancelSupertonicDownload));
            _cancelSupertonicDownloadCommand?.NotifyCanExecuteChanged();
        }

        else if (string.Equals(engineKey, TtsEngineCatalog.Zonos, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(ZonosDownloadState));
            OnPropertyChanged(nameof(IsZonosNotDownloaded));
            OnPropertyChanged(nameof(IsZonosDownloading));
            OnPropertyChanged(nameof(IsZonosReady));
            OnPropertyChanged(nameof(IsZonosError));
            OnPropertyChanged(nameof(IsZonosSidecarMissing));
            OnPropertyChanged(nameof(IsZonosServerBinaryInstalled));
            OnPropertyChanged(nameof(AreZonosWeightsInstalled));
            OnPropertyChanged(nameof(ShowZonosOptionsCard));
            OnPropertyChanged(nameof(ZonosDownloadProgressFraction));
            OnPropertyChanged(nameof(ZonosDownloadPercent));
            OnPropertyChanged(nameof(ZonosDownloadButtonLabel));
            OnPropertyChanged(nameof(ZonosStatusText));
            OnPropertyChanged(nameof(CanDownloadZonos));
            OnPropertyChanged(nameof(CanCancelZonosDownload));
            _cancelZonosDownloadCommand?.NotifyCanExecuteChanged();
        }

        _selectKokoroEngineCommand?.NotifyCanExecuteChanged();
        _selectPocketTtsEngineCommand?.NotifyCanExecuteChanged();
        _selectSupertonicEngineCommand?.NotifyCanExecuteChanged();
        _selectZonosEngineCommand?.NotifyCanExecuteChanged();
    }

    private static string ShortEngineLabel(string engineKey) => engineKey switch
    {
        TtsEngineCatalog.PocketTts => "Pocket TTS",
        TtsEngineCatalog.Supertonic => "Supertonic 3",
        TtsEngineCatalog.Zonos => "ZONOS3-Mini",
        _ => "Kokoro-82M",
    };

    private void RaiseTtsEngineDependentProperties()
    {
        SyncTtsEngineRowSelections();
        OnPropertyChanged(nameof(TtsEngine));
        OnPropertyChanged(nameof(SelectedTtsEngineDescriptor));
        OnPropertyChanged(nameof(IsPocketTtsSelected));
        OnPropertyChanged(nameof(IsSupertonicSelected));
        OnPropertyChanged(nameof(IsZonosSelected));
        OnPropertyChanged(nameof(IsKokoroTtsSelected));
        OnPropertyChanged(nameof(IsCuratedVoiceEngineSelected));
        OnPropertyChanged(nameof(CuratedVoiceAutomationName));
        OnPropertyChanged(nameof(CuratedVoiceToolTip));
        OnPropertyChanged(nameof(SelectedTtsEngineSystemUsageSummary));
        OnPropertyChanged(nameof(TtsVoiceDescription));
        OnPropertyChanged(nameof(IsTtsSpeedEnabled));
        OnPropertyChanged(nameof(TtsSpeedDescription));
        OnPropertyChanged(nameof(IsTtsDeviceEnabled));
        OnPropertyChanged(nameof(TtsDeviceDescription));
        OnPropertyChanged(nameof(TtsActiveDeviceCaption));
        OnPropertyChanged(nameof(TtsVoice));
        OnPropertyChanged(nameof(PocketTtsVoice));
        OnPropertyChanged(nameof(SupertonicVoice));
        OnPropertyChanged(nameof(SupertonicSteps));
        OnPropertyChanged(nameof(SupertonicStepsOptionValue));
        OnPropertyChanged(nameof(ZonosVoice));
        OnPropertyChanged(nameof(ZonosUseGpu));
        OnPropertyChanged(nameof(ZonosIdleUnloadMinutes));
        OnPropertyChanged(nameof(ZonosIdleUnloadOptionValue));
        OnPropertyChanged(nameof(IsZonosServerBinaryInstalled));
        OnPropertyChanged(nameof(AreZonosWeightsInstalled));
        OnPropertyChanged(nameof(ShowZonosOptionsCard));
        OnPropertyChanged(nameof(ActiveCuratedVoiceId));
        OnPropertyChanged(nameof(ActiveTtsVoice));
        OnPropertyChanged(nameof(VoiceAudioSummaryText));
        OnPropertyChanged(nameof(EngineTtsDescription));
        OnPropertyChanged(nameof(EngineComputeDevicesText));
        OnPropertyChanged(nameof(EngineHealthSummaryText));
        OnPropertyChanged(nameof(ShowPocketTtsStatusPanel));
        RaiseTtsStatusProperties(TtsEngineCatalog.PocketTts);
        RaiseTtsStatusProperties(TtsEngineCatalog.Supertonic);
        RaiseTtsStatusProperties(TtsEngineCatalog.Zonos);
        OnPropertyChanged(nameof(CanTestVoice));
        OnPropertyChanged(nameof(VoicePreviewHint));
        _toggleVoiceTestCommand?.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        Volatile.Write(ref _disposed, true);
        Interlocked.Increment(ref _vadStatusGeneration);
        IsConfirmingClearChat = false;
        CancelDebounce();
        CancelZonosVoiceEnsure(clearDownloadingStatus: false);
        CancelPendingCodexAuth();

        foreach (DownloadableEngineState state in _downloadableEngines.Values)
        {
            state.DownloadSession++;
            CancellationTokenSource? downloadCts = state.DownloadCts;
            state.DownloadCts = null;
            if (downloadCts is not null)
            {
                try
                {
                    downloadCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                downloadCts.Dispose();
            }
        }

        try
        {
            _vadWarmupCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        CancellationTokenSource? vadRetryCts;
        lock (_vadRetryGate)
        {
            vadRetryCts = _vadRetryCts;
            _vadRetryCts = null;
        }

        if (vadRetryCts is not null)
        {
            try
            {
                vadRetryCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (_modelDiscovery is not null)
        {
            _modelDiscovery.ModelsChanged -= OnModelsChanged;
        }

        if (_controllerHotkeys is not null)
        {
            _controllerHotkeys.StatusChanged -= OnControllerStatusChanged;
        }

        _controllerRecorder.PropertyChanged -= OnControllerRecorderPropertyChanged;
        CloseControllerDiagnosticsWindow();
        _controllerRecorder.Dispose();

        Profiles.Profiles.CollectionChanged -= OnProfilesCollectionChanged;
        Soul.PropertyChanged -= OnSoulPropertyChanged;
        SoulEditor.Dispose();
        if (_ownsSoul)
        {
            Soul.Dispose();
        }

        Updates.PropertyChanged -= OnUpdatePropertyChanged;
        Updates.Dispose();

        _modelRefreshVersion++;
        _apiKeyTestVersion++;
        Interlocked.Increment(ref _codexStatusVersion);
        _vadWarmupCts.Dispose();
        StopVoicePreview();
        StopMicTest();
        GC.SuppressFinalize(this);
    }

    private void TriggerVadWarmup()
    {
        if (_disposed
            || _vad is null
            || _vad.IsReady
            || _vadWarmupInFlight
            || _vadRetryInFlight
            || Draft is null
            || !(string.Equals(Draft.Audio.RecordingMode, "tap_silence", StringComparison.Ordinal)
                || string.Equals(Draft.Audio.RecordingMode, "open_mic", StringComparison.Ordinal))
            || !string.Equals(Draft.Audio.SilenceDetector, "vad", StringComparison.Ordinal))
        {
            return;
        }

        CancellationToken ct;
        try
        {
            ct = _vadWarmupCts.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        _vadWarmupInFlight = true;
        _localVadError = null;
        long generation = Interlocked.Increment(ref _vadStatusGeneration);
        NotifyVadStatusIfChanged(force: true);
        _ = WarmVadAsync(ct, generation);
    }

    private async Task WarmVadAsync(CancellationToken ct, long generation)
    {
        bool ok = false;
        bool cancelled = false;
        string? failure = null;
        try
        {
            ok = await _vad!.EnsureReadyAsync(null, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Silero VAD warmup failed: {ex}");
            failure = string.IsNullOrWhiteSpace(ex.Message) ? VadDefaultFailureText : ex.Message;
        }
        finally
        {
            _vadWarmupInFlight = false;
            if (!_disposed && !cancelled && !ct.IsCancellationRequested)
            {
                DispatchVadStatusUpdate(() =>
                {
                    _localVadError = ok ? null : failure ?? VadDefaultFailureText;
                    NotifyVadStatusIfChanged(force: true);
                }, generation);
            }
        }
    }

    public async Task RetryVadWarmupAsync()
    {
        if (_disposed || _vadRetryInFlight || _vadWarmupInFlight)
        {
            return;
        }

        if (_vad is null && _orchestrator is null)
        {
            return;
        }

        CancellationTokenSource cts;
        lock (_vadRetryGate)
        {
            if (_disposed || _vadRetryInFlight || _vadWarmupInFlight)
            {
                return;
            }

            cts = new CancellationTokenSource();
            _vadRetryCts = cts;
            _vadRetryInFlight = true;
        }

        _localVadError = null;
        long generation = Interlocked.Increment(ref _vadStatusGeneration);
        NotifyVadStatusIfChanged(force: true);

        CancellationToken token = cts.Token;
        bool ok = false;
        bool cancelled = false;
        string? failure = null;
        try
        {
            if (_orchestrator is not null)
            {
                await _orchestrator.RetryVadWarmupAsync(token).ConfigureAwait(false);
            }
            else
            {
                ok = await _vad!.EnsureReadyAsync(null, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Silero VAD retry failed: {ex}");
            failure = string.IsNullOrWhiteSpace(ex.Message) ? VadDefaultFailureText : ex.Message;
        }
        finally
        {
            bool disposed;
            lock (_vadRetryGate)
            {
                _vadRetryInFlight = false;
                if (ReferenceEquals(_vadRetryCts, cts))
                {
                    _vadRetryCts = null;
                }

                disposed = _disposed;
            }

            cancelled = cancelled || token.IsCancellationRequested;
            cts.Dispose();
            if (!disposed && !cancelled)
            {
                DispatchVadStatusUpdate(() =>
                {
                    if (_orchestrator is null)
                    {
                        _localVadError = ok ? null : failure ?? VadDefaultFailureText;
                    }
                    else
                    {
                        string? orchestratorError = _orchestrator.LastError;
                        _localVadError = IsVadReady || !string.IsNullOrWhiteSpace(orchestratorError)
                            ? null
                            : failure;
                    }

                    NotifyVadStatusIfChanged(force: true);
                }, generation);
            }
        }
    }

    private void DispatchVadStatusUpdate(Action update, long generation)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _dispatcher.BeginInvoke(() =>
            {
                if (_disposed || Volatile.Read(ref _vadStatusGeneration) != generation)
                {
                    return;
                }

                update();
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Failed to dispatch VAD status update: {ex}");
        }
    }

    public void UpdateLive(ClientLogState? clientLog, EngineStatus? engine)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ApplyLive(clientLog, engine));
            return;
        }

        ApplyLive(clientLog, engine);
    }

    public void UpdateClientLog(ClientLogState? clientLog)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => UpdateClientLog(clientLog));
            return;
        }

        if (!Equals(clientLog, ClientLog))
        {
            ClientLog = clientLog;
        }
    }

    private void ApplyLive(ClientLogState? clientLog, EngineStatus? engine)
    {
        if (!Equals(clientLog, ClientLog))
        {
            ClientLog = clientLog;
        }

        if (!Equals(engine, Engine))
        {
            Engine = engine;
        }

        NotifyTtsReadyIfChanged(engine);
    }

    private sealed class CallbackProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    private void NotifyTtsReadyIfChanged(EngineStatus? engine)
    {
        bool ready = engine?.TtsReady == true;
        string engineKey = engine is null ? string.Empty : TtsEngineCatalog.NormalizeKey(engine.TtsEngine);
        string warmupError = engine?.TtsWarmupError ?? string.Empty;
        bool readyChanged = ready != _lastTtsReady;
        bool engineChanged = !string.Equals(engineKey, _lastTtsEngineKey, StringComparison.Ordinal);
        bool errorChanged = !string.Equals(warmupError, _lastTtsWarmupError, StringComparison.Ordinal);
        if (!readyChanged && !engineChanged && !errorChanged)
        {
            return;
        }

        _lastTtsReady = ready;
        _lastTtsEngineKey = engineKey;
        _lastTtsWarmupError = warmupError;
        if (ready)
        {
            RefreshVoiceOptions(reloadCatalog: true);
            foreach (KeyValuePair<string, DownloadableEngineState> pair in _downloadableEngines)
            {
                if (!pair.Value.Row.IsDownloading)
                {
                    RefreshEngineModelStatus(pair.Key);
                }
            }
        }

        OnPropertyChanged(nameof(CanTestVoice));
        OnPropertyChanged(nameof(VoicePreviewHint));
        _toggleVoiceTestCommand?.NotifyCanExecuteChanged();
    }

    private void NotifyVadReadyIfChanged()
    {
        NotifyVadStatusIfChanged();
    }

    private void NotifyVadStatusIfChanged(bool force = false)
    {
        bool ready = IsVadReady;
        bool downloading = IsVadDownloading;
        string? error = VadLastError;
        if (!force
            && ready == _lastVadReady
            && downloading == _lastVadDownloading
            && string.Equals(error, _lastVadError, StringComparison.Ordinal))
        {
            return;
        }

        _lastVadReady = ready;
        _lastVadDownloading = downloading;
        _lastVadError = error;
        OnPropertyChanged(nameof(IsVadReady));
        OnPropertyChanged(nameof(IsVadDownloading));
        OnPropertyChanged(nameof(IsVadUnavailable));
        OnPropertyChanged(nameof(ShowVadRetryButton));
        OnPropertyChanged(nameof(CanRetryVadWarmup));
        OnPropertyChanged(nameof(VadStatusText));
        OnPropertyChanged(nameof(VadStatusDotState));
        OnPropertyChanged(nameof(VadLastError));
        RetryVadWarmupCommand?.NotifyCanExecuteChanged();
    }

    private static string? SanitizeVadError(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string text;
        try
        {
            text = ScrubVadText(SecretRedactor.Shared.Redact(raw));
            text = VadWhitespaceRegex.Replace(text, " ").Trim();
        }
        catch (RegexMatchTimeoutException)
        {
            return "Voice detector error details could not be shown.";
        }

        if (text.Length > 180)
        {
            text = string.Concat(text.AsSpan(0, 177), "...");
        }

        return text.Length == 0 ? null : text;
    }

    private static string ScrubVadText(string text)
    {
        text = VadFileUriRegex.Replace(text, "a local file");
        text = VadUrlRegex.Replace(text, "a web link");
        text = VadDrivePathRegex.Replace(text, "a local file");
        text = VadUncPathRegex.Replace(text, "a local file");
        text = VadPosixHomePathRegex.Replace(text, "a local file");
        text = VadTildeHomePathRegex.Replace(text, "a local file");
        text = VadAuthorizationHeaderRegex.Replace(text, "[REDACTED]");
        text = VadGoogleApiKeyHeaderRegex.Replace(text, "[REDACTED]");
        text = VadBearerTokenRegex.Replace(text, "[REDACTED]");
        text = VadSkKeyRegex.Replace(text, "[REDACTED]");
        text = VadGeminiKeyRegex.Replace(text, "[REDACTED]");
        text = VadSensitiveAssignmentRegex.Replace(text, "[REDACTED]");
        return ScrubVadIdentity(text);
    }

    private static string ScrubVadIdentity(string text)
    {
        try
        {
            return ScrubVadIdentityText(text, Environment.UserName, Environment.MachineName);
        }
        catch (Exception ex) when (
            ex is PlatformNotSupportedException
                or InvalidOperationException
                or System.Security.SecurityException)
        {
            return text;
        }
    }

    internal static string ScrubVadIdentityText(string text, string? userName, string? machineName)
    {
        var tokens = new List<string>(2);
        AddVadIdentityToken(tokens, machineName);
        AddVadIdentityToken(tokens, userName);
        if (tokens.Count == 0)
        {
            return text;
        }

        tokens.Sort(static (left, right) => right.Length.CompareTo(left.Length));
        var pattern = new StringBuilder();
        foreach (string token in tokens)
        {
            if (pattern.Length > 0)
            {
                pattern.Append('|');
            }

            string escaped = Regex.Escape(token);
            if (token.Length >= 3)
            {
                pattern.Append(escaped);
            }
            else
            {
                pattern.Append(@"(?<![A-Za-z0-9])")
                    .Append(escaped)
                    .Append(@"(?![A-Za-z0-9])");
            }
        }

        return Regex.Replace(
            text,
            pattern.ToString(),
            "[REDACTED]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            VadRegexTimeout);
    }

    private static void AddVadIdentityToken(List<string> tokens, string? rawToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return;
        }

        string token = rawToken.Trim();
        if (token.Length == 0)
        {
            return;
        }

        foreach (string existing in tokens)
        {
            if (string.Equals(existing, token, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        tokens.Add(token);
    }

    // ----- Hotkey recording -----

    public bool HandleKeyInput(string? keyName, bool ctrl, bool shift, bool alt, bool isRepeat = false)
    {
        return Recorder.HandleKeyDown(keyName, ctrl, shift, alt, isRepeat);
    }

    public bool HandleMouseDown(int button, bool ctrl, bool shift, bool alt, bool onKeybindControl = false)
    {
        return Recorder.HandleMouseDown(button, ctrl, shift, alt, onKeybindControl);
    }

    public bool HandleEscape()
    {
        if (ControllerRecorder.HandleEscape())
        {
            return true;
        }

        if (Recorder.HandleEscape())
        {
            return true;
        }

        if (IsConfirmingClearChat)
        {
            IsConfirmingClearChat = false;
            return true;
        }

        if (_activeSection == SettingsSection.Soul && Soul.IsConfirmingResetSoul)
        {
            Soul.CancelResetSoulCommand.Execute(null);
            return true;
        }

        if (_activeSection == SettingsSection.Soul && Soul.IsConfirmingResetGlobalSoul)
        {
            Soul.CancelResetGlobalSoulCommand.Execute(null);
            return true;
        }

        if (_activeSection == SettingsSection.Soul && Soul.IsConfirmingResetGameCoaching)
        {
            Soul.CancelResetGameCoachingCommand.Execute(null);
            return true;
        }

        if (_activeSection == SettingsSection.GamesAndProfiles)
        {
            ProfileRowViewModel? confirmingProfile = Profiles.Profiles.FirstOrDefault(row => row.IsConfirmingDelete);
            if (confirmingProfile is not null)
            {
                Profiles.CancelDelete(confirmingProfile);
                return true;
            }
        }

        if (!IsOverview)
        {
            ActiveSection = SettingsSection.Overview;
            return true;
        }

        return false;
    }

    private string? TryCommitHotkey(string field, string candidate)
    {
        if (Draft is null || Baseline is null)
        {
            return "Settings are not loaded.";
        }

        KeybindFieldViewModel? row = Recorder.FindField(field);
        string label = row?.Label ?? field;
        try
        {
            HotkeyBindingParser.Parse(candidate);
        }
        catch (ArgumentException ex)
        {
            return $"{label}: {ex.Message}";
        }

        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (HotkeyDefinition definition in HotkeyDefinitions)
        {
            if (!string.Equals(definition.Field, field, StringComparison.Ordinal))
            {
                bindings[definition.Field] = GetHotkey(Draft.Hotkeys, definition.Field);
            }
        }

        // Validate the edited row last so conflict messages always name it first.
        bindings[field] = candidate;
        try
        {
            HotkeyValidation.ValidateHotkeyBindings(bindings);
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }

        SetHotkey(Draft.Hotkeys, field, candidate);
        OnPropertyChanged(nameof(HotkeysSummaryText));
        _pendingHotkeyAutoSave = true;
        return null;
    }

    private void ClearHotkey(string field)
    {
        if (Draft is null)
        {
            return;
        }

        if (string.Equals(Recorder.RecordingField, field, StringComparison.Ordinal))
        {
            Recorder.Cancel();
        }

        SetHotkey(Draft.Hotkeys, field, string.Empty);
        KeybindFieldViewModel? row = Recorder.FindField(field);
        if (row is not null)
        {
            row.SetError(null);
            row.Binding = string.Empty;
        }

        OnPropertyChanged(nameof(HotkeysSummaryText));
        _pendingHotkeyAutoSave = true;
        UpdateComputedState();
    }

    // ----- Validation -----

    private void RefreshErrors()
    {
        MaxTurnsError = NormalizeError(_maxTurnsParseError) ?? NormalizeError(_serverMaxTurnsError);
        IdleResetError = NormalizeError(_idleResetParseError) ?? NormalizeError(_serverIdleResetError);
        CompactAtTurnsError = NormalizeError(_compactAtParseError) ?? NormalizeError(_serverCompactAtError);
        CompactIdleError = NormalizeError(_compactIdleParseError) ?? NormalizeError(_serverCompactIdleError);
        TtsSpeedError = NormalizeError(_ttsSpeedParseError) ?? NormalizeError(_serverTtsSpeedError);
        RecordingModeError = NormalizeError(_serverRecordingModeError);
        SilenceDetectorError = NormalizeError(_serverSilenceDetectorError);
        VadThresholdError = NormalizeError(_vadThresholdParseError) ?? NormalizeError(_serverVadThresholdError);
        SilenceStopMsError = NormalizeError(_silenceStopParseError) ?? NormalizeError(_serverSilenceStopError);
        SilenceThresholdRmsError = NormalizeError(_silenceThresholdParseError)
            ?? NormalizeError(_serverSilenceThresholdError);
        MinSpeechMsError = NormalizeError(_minSpeechParseError) ?? NormalizeError(_serverMinSpeechError);
        NoSpeechTimeoutMsError = NormalizeError(_noSpeechTimeoutParseError)
            ?? NormalizeError(_serverNoSpeechError);
        SpeakTypedRepliesError = NormalizeError(_serverSpeakTypedRepliesError);
        MinimizeToTrayError = NormalizeError(_serverMinimizeToTrayError);
        CloseToTrayError = NormalizeError(_serverCloseToTrayError);
        MuteVoiceRepliesError = NormalizeError(_serverTtsMutedError);
        TtsEngineError = NormalizeError(_serverTtsEngineError);
        TtsVoiceError = TtsEngine switch
        {
            TtsEngineCatalog.PocketTts => NormalizeError(_serverPocketTtsVoiceError) ?? NormalizeError(_serverTtsVoiceError),
            TtsEngineCatalog.Supertonic => NormalizeError(_serverSupertonicVoiceError) ?? NormalizeError(_serverTtsVoiceError),
            TtsEngineCatalog.Zonos => NormalizeError(_serverZonosVoiceError) ?? NormalizeError(_serverTtsVoiceError),
            _ => NormalizeError(_serverTtsVoiceError),
        };
        SupertonicStepsError = NormalizeError(_serverSupertonicStepsError);
        ZonosIdleUnloadError = NormalizeError(_serverZonosIdleUnloadError);
        SttDeviceError = NormalizeError(_serverSttDeviceError);
        TtsDeviceError = NormalizeError(_serverTtsDeviceError);
        ModelError = NormalizeError(_serverModelError);
        string? effortConflict = Draft is not null
            && IsAgyProvider
            && LlmModelCatalog.HasEffortSuffix(Draft.Llm.Model)
            && !string.IsNullOrWhiteSpace(Draft.Llm.Effort)
            ? "Reasoning effort is not allowed when the selected model already includes an effort suffix."
            : null;
        EffortError = NormalizeError(effortConflict) ?? NormalizeError(_serverEffortError);
        ScreenMaxWidthError = NormalizeError(_serverScreenMaxWidthError);
        ApiBaseUrlError = NormalizeError(_apiBaseUrlParseError) ?? NormalizeError(_serverApiBaseUrlError);
        TradeLeagueError = NormalizeError(_tradeLeagueParseError) ?? NormalizeError(_serverTradeLeagueError);

        UpdateComputedState();
    }

    private void UpdateComputedState()
    {
        HasValidationErrors = HasClientValidationErrors();
        IsDirty = BuildPatch() is not null;
        CanSave = Draft is not null
            && Baseline is not null
            && !IsLoading
            && !HasLoadError
            && !IsSaving
            && IsDirty
            && !HasValidationErrors
            && !IsAnyHotkeyRecording;

        SaveCommand?.NotifyCanExecuteChanged();
        RetryCommand?.NotifyCanExecuteChanged();
        RetrySaveCommand?.NotifyCanExecuteChanged();
        RevertCommand?.NotifyCanExecuteChanged();
        RestartAppCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanResetAiAndModel));
        OnPropertyChanged(nameof(CanResetVoiceAndAudio));
        OnPropertyChanged(nameof(CanResetHotkeys));
        OnPropertyChanged(nameof(CanResetGamesAndProfiles));
        OnPropertyChanged(nameof(CanResetSystemAndHealth));
        _resetAiAndModelCommand?.NotifyCanExecuteChanged();
        _resetVoiceAndAudioCommand?.NotifyCanExecuteChanged();
        _resetHotkeysCommand?.NotifyCanExecuteChanged();
        _resetGamesAndProfilesCommand?.NotifyCanExecuteChanged();
        _resetSystemAndHealthCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanTestVoice));
        OnPropertyChanged(nameof(VoicePreviewHint));
        OnPropertyChanged(nameof(IsEffortEditable));
        _playTestChimeCommand?.NotifyCanExecuteChanged();
        _testHotkeysCommand?.NotifyCanExecuteChanged();
        _applySafeControllerPresetCommand?.NotifyCanExecuteChanged();
        _testControllerCommand?.NotifyCanExecuteChanged();
        _toggleVoiceTestCommand?.NotifyCanExecuteChanged();
        _selectKokoroEngineCommand?.NotifyCanExecuteChanged();
        _selectPocketTtsEngineCommand?.NotifyCanExecuteChanged();
        _selectSupertonicEngineCommand?.NotifyCanExecuteChanged();
        foreach (TtsEngineRowViewModel row in TtsEngineRows)
        {
            row.NotifyCanExecuteChanged();
        }
        RaiseSaveStatusProperties();

        if (_pendingHotkeyAutoSave && !_isAdoptingConfig && !IsAnyHotkeyRecording && !_disposed)
        {
            _pendingHotkeyAutoSave = false;
            RequestAutoSave(immediate: true);
        }
    }

    private bool HasClientValidationErrors()
    {
        if (!string.IsNullOrEmpty(_maxTurnsParseError)
            || !string.IsNullOrEmpty(_idleResetParseError)
            || !string.IsNullOrEmpty(_compactAtParseError)
            || !string.IsNullOrEmpty(_compactIdleParseError)
            || !string.IsNullOrEmpty(_ttsSpeedParseError)
            || !string.IsNullOrEmpty(_silenceStopParseError)
            || !string.IsNullOrEmpty(_silenceThresholdParseError)
            || !string.IsNullOrEmpty(_minSpeechParseError)
            || !string.IsNullOrEmpty(_noSpeechTimeoutParseError)
            || !string.IsNullOrEmpty(_vadThresholdParseError)
            || !string.IsNullOrEmpty(_apiBaseUrlParseError)
            || !string.IsNullOrEmpty(_tradeLeagueParseError))
        {
            return true;
        }

        if (Draft is not null
            && IsAgyProvider
            && LlmModelCatalog.HasEffortSuffix(Draft.Llm.Model)
            && !string.IsNullOrWhiteSpace(Draft.Llm.Effort))
        {
            return true;
        }

        foreach (KeybindFieldViewModel row in HotkeyRows)
        {
            if (row.HasError && !row.IsServerError)
            {
                return true;
            }
        }

        return false;
    }

    private static string? NormalizeError(string? error)
    {
        return string.IsNullOrWhiteSpace(error) ? null : error;
    }

    private static bool TryParseWholeNumber(string? raw, int min, out int value)
    {
        value = min;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            || !double.IsFinite(number))
        {
            return false;
        }

        double truncated = Math.Truncate(number);
        if (truncated < min)
        {
            value = min;
        }
        else if (truncated > int.MaxValue)
        {
            value = int.MaxValue;
        }
        else
        {
            value = (int)truncated;
        }

        return true;
    }

    private static bool TryParseBoundedInt(string? raw, int min, int max, out int value)
    {
        value = min;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            || parsed < min
            || parsed > max)
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryParseInvariantDouble(string? raw, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            || !double.IsFinite(parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    // ----- Patch building -----

    public ConfigPatch? BuildPatch()
    {
        ConfigView? draft = Draft;
        ConfigView? baseline = Baseline;
        if (draft is null || baseline is null)
        {
            return null;
        }

        HotkeysConfigPatch? hotkeys = BuildHotkeysPatch(draft.Hotkeys, baseline.Hotkeys);
        ControllerHotkeysConfigPatch? controllerHotkeys = BuildControllerHotkeysPatch(draft.ControllerHotkeys, baseline.ControllerHotkeys);
        AudioConfigPatch? audio = BuildAudioPatch(draft.Audio, baseline.Audio);
        ScreenConfigPatch? screen = BuildScreenPatch(draft.Screen, baseline.Screen);
        LlmConfigPatch? llm = BuildLlmPatch(draft.Llm, baseline.Llm);
        MemoryConfigPatch? memory = BuildMemoryPatch(draft.Memory, baseline.Memory);
        SttConfigPatch? stt = BuildSttPatch(draft.Stt, baseline.Stt);
        TtsConfigPatch? tts = BuildTtsPatch(draft.Tts, baseline.Tts);
        Poe2ConfigPatch? poe2 = BuildPoe2Patch(draft.Poe2, baseline.Poe2);
        UiConfigPatch? ui = BuildUiPatch(draft.Ui, baseline.Ui);

        if (hotkeys is null
            && controllerHotkeys is null
            && audio is null
            && screen is null
            && llm is null
            && memory is null
            && stt is null
            && tts is null
            && poe2 is null
            && ui is null)
        {
            return null;
        }

        return new ConfigPatch
        {
            Hotkeys = hotkeys,
            ControllerHotkeys = controllerHotkeys,
            Audio = audio,
            Screen = screen,
            Llm = llm,
            Memory = memory,
            Stt = stt,
            Tts = tts,
            Poe2 = poe2,
            Ui = ui,
        };
    }

    private static ScreenConfigPatch? BuildScreenPatch(ScreenConfigView draft, ScreenConfigView baseline)
    {
        return draft.MaxWidth != baseline.MaxWidth
            ? new ScreenConfigPatch { MaxWidth = draft.MaxWidth }
            : null;
    }

    private static HotkeysConfigPatch? BuildHotkeysPatch(HotkeysConfigView draft, HotkeysConfigView baseline)
    {
        string? pttVision = DiffString(draft.PttVision, baseline.PttVision);
        string? pttClipboard = DiffString(draft.PttClipboard, baseline.PttClipboard);
        string? conversation = DiffString(draft.Conversation, baseline.Conversation);
        string? pttVoiceOnly = DiffString(draft.PttVoiceOnly, baseline.PttVoiceOnly);
        string? snapVision = DiffString(draft.SnapVision, baseline.SnapVision);
        string? snapClipboard = DiffString(draft.SnapClipboard, baseline.SnapClipboard);
        string? saveGear = DiffString(draft.SaveGear, baseline.SaveGear);
        string? switchProfile = DiffString(draft.SwitchProfile, baseline.SwitchProfile);
        string? resetMemory = DiffString(draft.ResetMemory, baseline.ResetMemory);
        string? stopSpeaking = DiffString(draft.StopSpeaking, baseline.StopSpeaking);
        string? compactSession = DiffString(draft.CompactSession, baseline.CompactSession);
        string? toggleMicMute = DiffString(draft.ToggleMicMute, baseline.ToggleMicMute);

        if (pttVision is null
            && pttClipboard is null
            && conversation is null
            && pttVoiceOnly is null
            && snapVision is null
            && snapClipboard is null
            && saveGear is null
            && switchProfile is null
            && resetMemory is null
            && stopSpeaking is null
            && compactSession is null
            && toggleMicMute is null)
        {
            return null;
        }

        return new HotkeysConfigPatch
        {
            PttVision = pttVision,
            PttClipboard = pttClipboard,
            Conversation = conversation,
            PttVoiceOnly = pttVoiceOnly,
            SnapVision = snapVision,
            SnapClipboard = snapClipboard,
            SaveGear = saveGear,
            SwitchProfile = switchProfile,
            ResetMemory = resetMemory,
            StopSpeaking = stopSpeaking,
            CompactSession = compactSession,
            ToggleMicMute = toggleMicMute,
        };
    }

    private static ControllerHotkeysConfigPatch? BuildControllerHotkeysPatch(
        ControllerHotkeysConfigView draft,
        ControllerHotkeysConfigView baseline)
    {
        bool? enabled = draft.Enabled != baseline.Enabled ? draft.Enabled : null;
        string? deviceMode = DiffString(
            NormalizeControllerDeviceMode(draft.DeviceMode),
            NormalizeControllerDeviceMode(baseline.DeviceMode));
        int? deviceSlot = draft.DeviceSlot != baseline.DeviceSlot ? draft.DeviceSlot : null;
        string? glyphStyle = DiffString(
            NormalizeControllerGlyphStyle(draft.GlyphStyle),
            NormalizeControllerGlyphStyle(baseline.GlyphStyle));
        string? activationMode = DiffString(
            NormalizeControllerActivationMode(draft.ActivationMode),
            NormalizeControllerActivationMode(baseline.ActivationMode));
        int? holdThresholdMs = draft.HoldThresholdMs != baseline.HoldThresholdMs ? draft.HoldThresholdMs : null;
        string? voiceTriggerMode = DiffString(
            NormalizeControllerVoiceTriggerMode(draft.VoiceTriggerMode),
            NormalizeControllerVoiceTriggerMode(baseline.VoiceTriggerMode));
        int? pollHz = draft.PollHz != baseline.PollHz ? draft.PollHz : null;
        string? conversation = DiffString(draft.Conversation, baseline.Conversation);
        string? pttVision = DiffString(draft.PttVision, baseline.PttVision);
        string? pttClipboard = DiffString(draft.PttClipboard, baseline.PttClipboard);
        string? pttVoiceOnly = DiffString(draft.PttVoiceOnly, baseline.PttVoiceOnly);
        string? stopSpeaking = DiffString(draft.StopSpeaking, baseline.StopSpeaking);
        string? toggleMute = DiffString(draft.ToggleMute, baseline.ToggleMute);
        string? snapVision = DiffString(draft.SnapVision, baseline.SnapVision);

        if (enabled is null
            && deviceMode is null
            && deviceSlot is null
            && glyphStyle is null
            && activationMode is null
            && holdThresholdMs is null
            && voiceTriggerMode is null
            && pollHz is null
            && conversation is null
            && pttVision is null
            && pttClipboard is null
            && pttVoiceOnly is null
            && stopSpeaking is null
            && toggleMute is null
            && snapVision is null)
        {
            return null;
        }

        return new ControllerHotkeysConfigPatch
        {
            Enabled = enabled,
            DeviceMode = deviceMode,
            DeviceSlot = deviceSlot,
            GlyphStyle = glyphStyle,
            ActivationMode = activationMode,
            HoldThresholdMs = holdThresholdMs,
            VoiceTriggerMode = voiceTriggerMode,
            PollHz = pollHz,
            Conversation = conversation,
            PttVision = pttVision,
            PttClipboard = pttClipboard,
            PttVoiceOnly = pttVoiceOnly,
            StopSpeaking = stopSpeaking,
            ToggleMute = toggleMute,
            SnapVision = snapVision,
        };
    }

    private static AudioConfigPatch? BuildAudioPatch(AudioConfigView draft, AudioConfigView baseline)
    {
        string? inputDevice = DiffString(draft.InputDevice, baseline.InputDevice);
        string? outputDevice = DiffString(draft.OutputDevice, baseline.OutputDevice);
        bool? chimesEnabled = draft.ChimesEnabled != baseline.ChimesEnabled ? draft.ChimesEnabled : null;
        double? chimesVolume = Math.Abs(draft.ChimesVolume - baseline.ChimesVolume) > 1e-9
            ? draft.ChimesVolume
            : null;
        string? recordingMode = DiffString(draft.RecordingMode, baseline.RecordingMode);
        string? silenceDetector = DiffString(draft.SilenceDetector, baseline.SilenceDetector);
        double? vadThreshold = Math.Abs(draft.VadThreshold - baseline.VadThreshold) > 1e-12
            ? draft.VadThreshold
            : null;
        int? silenceStopMs = draft.SilenceStopMs != baseline.SilenceStopMs ? draft.SilenceStopMs : null;
        double? silenceThresholdRms = Math.Abs(draft.SilenceThresholdRms - baseline.SilenceThresholdRms) > 1e-12
            ? draft.SilenceThresholdRms
            : null;
        int? minSpeechMs = draft.MinSpeechMs != baseline.MinSpeechMs ? draft.MinSpeechMs : null;
        int? noSpeechTimeoutMs = draft.NoSpeechTimeoutMs != baseline.NoSpeechTimeoutMs
            ? draft.NoSpeechTimeoutMs
            : null;
        bool? ttsMuted = draft.TtsMuted != baseline.TtsMuted ? draft.TtsMuted : null;

        if (inputDevice is null
            && outputDevice is null
            && chimesEnabled is null
            && chimesVolume is null
            && recordingMode is null
            && silenceDetector is null
            && vadThreshold is null
            && silenceStopMs is null
            && silenceThresholdRms is null
            && minSpeechMs is null
            && noSpeechTimeoutMs is null
            && ttsMuted is null)
        {
            return null;
        }

        return new AudioConfigPatch
        {
            InputDevice = inputDevice,
            OutputDevice = outputDevice,
            ChimesEnabled = chimesEnabled,
            ChimesVolume = chimesVolume,
            RecordingMode = recordingMode,
            SilenceDetector = silenceDetector,
            VadThreshold = vadThreshold,
            SilenceStopMs = silenceStopMs,
            SilenceThresholdRms = silenceThresholdRms,
            MinSpeechMs = minSpeechMs,
            NoSpeechTimeoutMs = noSpeechTimeoutMs,
            TtsMuted = ttsMuted,
        };
    }

    private static UiConfigPatch? BuildUiPatch(UiConfigView draft, UiConfigView baseline)
    {
        string draftTheme = ThemeCatalog.NormalizeTheme(draft.Theme);
        string baselineTheme = ThemeCatalog.NormalizeTheme(baseline.Theme);
        string? theme = !string.Equals(draftTheme, baselineTheme, StringComparison.Ordinal)
            ? draftTheme
            : null;
        bool? speakTypedReplies = draft.SpeakTypedReplies != baseline.SpeakTypedReplies
            ? draft.SpeakTypedReplies
            : null;
        bool? minimizeToTray = draft.MinimizeToTray != baseline.MinimizeToTray
            ? draft.MinimizeToTray
            : null;
        bool? closeToTray = draft.CloseToTray != baseline.CloseToTray
            ? draft.CloseToTray
            : null;

        if (theme is null && speakTypedReplies is null && minimizeToTray is null && closeToTray is null)
        {
            return null;
        }

        return new UiConfigPatch
        {
            Theme = theme,
            SpeakTypedReplies = speakTypedReplies,
            MinimizeToTray = minimizeToTray,
            CloseToTray = closeToTray,
        };
    }

    private static LlmConfigPatch? BuildLlmPatch(LlmConfigView draft, LlmConfigView baseline)
    {
        string? provider = DiffString(draft.Provider, baseline.Provider);
        string? model = DiffString(draft.Model, baseline.Model);
        string? effort = DiffString(draft.Effort, baseline.Effort);
        int effectiveMaxTurns = draft.MaxTurns;
        int effectiveIdleReset = draft.IdleResetSeconds;
        int effectiveCompactAtTurns = draft.CompactAtTurns;
        int effectiveCompactIdle = draft.CompactIdleSeconds;

        // Keep hidden counterpart limits valid for ConfigValidator in both modes
        // without changing values that are not in conflict.
        if (draft.AutoCompact)
        {
            if (effectiveMaxTurns > 2 && effectiveCompactAtTurns >= effectiveMaxTurns)
            {
                effectiveMaxTurns = effectiveCompactAtTurns + 1;
            }

            if (effectiveIdleReset > 0
                && effectiveCompactIdle > 0
                && effectiveCompactIdle >= effectiveIdleReset)
            {
                effectiveIdleReset = effectiveCompactIdle + 1;
            }
        }
        else
        {
            if (effectiveMaxTurns > 2 && effectiveCompactAtTurns >= effectiveMaxTurns)
            {
                effectiveCompactAtTurns = Math.Max(2, effectiveMaxTurns - 2);
            }

            if (effectiveIdleReset > 0
                && effectiveCompactIdle > 0
                && effectiveCompactIdle >= effectiveIdleReset)
            {
                effectiveCompactIdle = effectiveIdleReset / 2;
            }
        }

        int? maxTurns = effectiveMaxTurns != baseline.MaxTurns ? effectiveMaxTurns : null;
        int? idleReset = effectiveIdleReset != baseline.IdleResetSeconds ? effectiveIdleReset : null;
        bool? autoCompact = draft.AutoCompact != baseline.AutoCompact ? draft.AutoCompact : null;
        int? compactAtTurns = effectiveCompactAtTurns != baseline.CompactAtTurns ? effectiveCompactAtTurns : null;
        int? compactIdle = effectiveCompactIdle != baseline.CompactIdleSeconds ? effectiveCompactIdle : null;
        bool? compactPrewarm = draft.CompactPrewarm != baseline.CompactPrewarm ? draft.CompactPrewarm : null;
        bool? geminiSearchGrounding = draft.GeminiSearchGrounding != baseline.GeminiSearchGrounding
            ? draft.GeminiSearchGrounding
            : null;
        string? apiBaseUrl = DiffString(draft.ApiBaseUrl, baseline.ApiBaseUrl);

        if (provider is null
            && model is null
            && effort is null
            && maxTurns is null
            && idleReset is null
            && autoCompact is null
            && compactAtTurns is null
            && compactIdle is null
            && compactPrewarm is null
            && geminiSearchGrounding is null
            && apiBaseUrl is null)
        {
            return null;
        }

        return new LlmConfigPatch
        {
            Provider = provider,
            Model = model,
            Effort = effort,
            MaxTurns = maxTurns,
            IdleResetSeconds = idleReset,
            AutoCompact = autoCompact,
            CompactAtTurns = compactAtTurns,
            CompactIdleSeconds = compactIdle,
            CompactPrewarm = compactPrewarm,
            GeminiSearchGrounding = geminiSearchGrounding,
            ApiBaseUrl = apiBaseUrl,
        };
    }

    private static MemoryConfigPatch? BuildMemoryPatch(MemoryConfigView draft, MemoryConfigView baseline)
    {
        bool? autoCapture = draft.AutoCapture != baseline.AutoCapture ? draft.AutoCapture : null;
        bool? confirmMass = draft.ConfirmMassChanges != baseline.ConfirmMassChanges
            ? draft.ConfirmMassChanges
            : null;

        if (autoCapture is null && confirmMass is null)
        {
            return null;
        }

        return new MemoryConfigPatch
        {
            AutoCapture = autoCapture,
            ConfirmMassChanges = confirmMass,
        };
    }

    private static SttConfigPatch? BuildSttPatch(SttConfigView draft, SttConfigView baseline)
    {
        string? device = DiffString(NormalizeComputeDevice(draft.Device), NormalizeComputeDevice(baseline.Device));
        return device is null ? null : new SttConfigPatch { Device = device };
    }

    private static TtsConfigPatch? BuildTtsPatch(TtsConfigView draft, TtsConfigView baseline)
    {
        string? engine = DiffString(
            TtsEngineCatalog.NormalizeKey(draft.Engine),
            TtsEngineCatalog.NormalizeKey(baseline.Engine));
        string? voice = DiffString(draft.Voice, baseline.Voice);
        string? pocketVoice = DiffString(
            TtsEngineCatalog.NormalizePocketVoice(draft.PocketVoice),
            TtsEngineCatalog.NormalizePocketVoice(baseline.PocketVoice));
        string? supertonicVoice = DiffString(
            TtsEngineCatalog.NormalizeSupertonicVoice(draft.SupertonicVoice),
            TtsEngineCatalog.NormalizeSupertonicVoice(baseline.SupertonicVoice));
        string? supertonicLanguage = DiffString(
            TtsEngineCatalog.NormalizeSupertonicLanguage(draft.SupertonicLanguage),
            TtsEngineCatalog.NormalizeSupertonicLanguage(baseline.SupertonicLanguage));
        int? supertonicSteps = draft.SupertonicSteps != baseline.SupertonicSteps
            ? TtsEngineCatalog.NormalizeSupertonicSteps(draft.SupertonicSteps)
            : null;
        string? zonosVoice = DiffString(
            TtsEngineCatalog.NormalizeZonosVoice(draft.ZonosVoice),
            TtsEngineCatalog.NormalizeZonosVoice(baseline.ZonosVoice));
        bool? zonosUseGpu = draft.ZonosUseGpu != baseline.ZonosUseGpu
            ? draft.ZonosUseGpu
            : null;
        int? zonosIdleUnloadMinutes = draft.ZonosIdleUnloadMinutes != baseline.ZonosIdleUnloadMinutes
            ? TtsEngineCatalog.NormalizeZonosIdleUnloadMinutes(draft.ZonosIdleUnloadMinutes)
            : null;
        double? speed = Math.Abs(draft.Speed - baseline.Speed) > 1e-9 ? draft.Speed : null;
        double? volume = Math.Abs(draft.Volume - baseline.Volume) > 1e-9 ? draft.Volume : null;
        string? device = DiffString(NormalizeComputeDevice(draft.Device), NormalizeComputeDevice(baseline.Device));
        if (engine is null
            && voice is null
            && pocketVoice is null
            && supertonicVoice is null
            && supertonicLanguage is null
            && supertonicSteps is null
            && zonosVoice is null
            && zonosUseGpu is null
            && zonosIdleUnloadMinutes is null
            && speed is null
            && volume is null
            && device is null)
        {
            return null;
        }

        return new TtsConfigPatch
        {
            Engine = engine,
            Voice = voice,
            PocketVoice = pocketVoice,
            SupertonicVoice = supertonicVoice,
            SupertonicLanguage = supertonicLanguage,
            SupertonicSteps = supertonicSteps,
            ZonosVoice = zonosVoice,
            ZonosUseGpu = zonosUseGpu,
            ZonosIdleUnloadMinutes = zonosIdleUnloadMinutes,
            Speed = speed,
            Volume = volume,
            Device = device,
        };
    }

    private static Poe2ConfigPatch? BuildPoe2Patch(Poe2ConfigView draft, Poe2ConfigView baseline)
    {
        bool? enabled = draft.Enabled != baseline.Enabled ? draft.Enabled : null;
        string? clientLogPath = DiffString(draft.ClientLogPath, baseline.ClientLogPath);
        bool? autoStage = draft.AutoStageCopiedItems != baseline.AutoStageCopiedItems
            ? draft.AutoStageCopiedItems
            : null;
        string? pob2BuildPath = DiffString(draft.Pob2BuildPath, baseline.Pob2BuildPath);
        string? tradeLeague = DiffTradeLeague(draft.TradeLeague, baseline.TradeLeague);
        bool? wikiLookupEnabled = draft.WikiLookupEnabled != baseline.WikiLookupEnabled
            ? draft.WikiLookupEnabled
            : null;
        bool? wikiCacheIcons = draft.WikiCacheIcons != baseline.WikiCacheIcons
            ? draft.WikiCacheIcons
            : null;
        bool? requirePoe2ItemOnF10 = draft.RequirePoe2ItemOnF10 != baseline.RequirePoe2ItemOnF10
            ? draft.RequirePoe2ItemOnF10
            : null;
        if (enabled is null
            && clientLogPath is null
            && autoStage is null
            && pob2BuildPath is null
            && tradeLeague is null
            && wikiLookupEnabled is null
            && wikiCacheIcons is null
            && requirePoe2ItemOnF10 is null)
        {
            return null;
        }

        return new Poe2ConfigPatch
        {
            Enabled = enabled,
            ClientLogPath = clientLogPath,
            AutoStageCopiedItems = autoStage,
            Pob2BuildPath = pob2BuildPath,
            TradeLeague = tradeLeague,
            WikiLookupEnabled = wikiLookupEnabled,
            WikiCacheIcons = wikiCacheIcons,
            RequirePoe2ItemOnF10 = requirePoe2ItemOnF10,
        };
    }

    private static string? DiffString(string? draft, string? baseline)
    {
        string draftValue = draft ?? string.Empty;
        string baselineValue = baseline ?? string.Empty;
        return string.Equals(draftValue, baselineValue, StringComparison.Ordinal) ? null : draftValue;
    }

    private static string? DiffTradeLeague(string? draft, string? baseline)
    {
        string draftValue = draft ?? string.Empty;
        string baselineValue = baseline ?? string.Empty;
        if (string.Equals(draftValue, baselineValue, StringComparison.Ordinal))
        {
            return null;
        }

        if (Poe2TradeLeagues.TryNormalizeLeague(draftValue, out string normalizedDraft)
            && string.Equals(normalizedDraft, baselineValue, StringComparison.Ordinal))
        {
            return null;
        }

        return draftValue;
    }

    // ----- Auto-save -----

    private void RequestAutoSave(bool immediate)
    {
        if (_isAdoptingConfig || _disposed)
        {
            return;
        }

        _saveGeneration++;

        if (Draft is null || Baseline is null || IsLoading || HasLoadError)
        {
            return;
        }

        if (HasClientValidationErrors() || IsAnyHotkeyRecording)
        {
            _justResetToDefaults = false;
            CancelDebounce();
            _debouncePending = false;
            RaiseSaveStatusProperties();
            return;
        }

        if (BuildPatch() is null)
        {
            CancelDebounce();
            _debouncePending = false;
            RaiseSaveStatusProperties();
            return;
        }

        _justResetToDefaults = false;
        if (immediate)
        {
            CancelDebounce();
            _debouncePending = false;
            RaiseSaveStatusProperties();
            _ = StartSaveLoop();
        }
        else
        {
            _debouncePending = true;
            RestartDebounceTimer();
            RaiseSaveStatusProperties();
        }
    }

    private void CancelDebounce()
    {
        CancellationTokenSource? cts = _debounceCts;
        _debounceCts = null;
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

    private void RestartDebounceTimer()
    {
        CancelDebounce();
        var cts = new CancellationTokenSource();
        _debounceCts = cts;
        _ = DebounceAsync(cts);
    }

    private async Task DebounceAsync(CancellationTokenSource cts)
    {
        try
        {
            TimeSpan delay = AutoSaveDebounceDelay;
            if (delay <= TimeSpan.Zero)
            {
                await Task.Yield();
            }
            else
            {
                await Task.Delay(delay, cts.Token).ConfigureAwait(false);
            }

            if (_disposed)
            {
                return;
            }

            await _dispatcher.InvokeAsync(() =>
            {
                if (_disposed || !ReferenceEquals(_debounceCts, cts))
                {
                    return;
                }

                _debounceCts = null;
                _debouncePending = false;
                RaiseSaveStatusProperties();
                if (Draft is not null
                    && Baseline is not null
                    && !HasClientValidationErrors()
                    && !IsAnyHotkeyRecording
                    && BuildPatch() is not null)
                {
                    _ = StartSaveLoop();
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Settings auto-save timer failed: {ex}");
        }
        finally
        {
            cts.Dispose();
        }
    }

    public async Task FlushPendingSaveAsync()
    {
        if (_disposed)
        {
            return;
        }

        CancelDebounce();
        _debouncePending = false;
        await _dispatcher.InvokeAsync(RaiseSaveStatusProperties).ConfigureAwait(false);

        bool shouldSave = false;
        await _dispatcher.InvokeAsync(() =>
        {
            if (Draft is null
                || Baseline is null
                || IsLoading
                || HasLoadError
                || HasClientValidationErrors()
                || IsAnyHotkeyRecording)
            {
                return;
            }

            if (BuildPatch() is not null)
            {
                _saveGeneration++;
                shouldSave = true;
            }
        }).ConfigureAwait(false);

        if (shouldSave)
        {
            await StartSaveLoop().ConfigureAwait(false);
            return;
        }

        Task? active = _activeSaveTask;
        if (active is not null && !active.IsCompleted)
        {
            await active.ConfigureAwait(false);
        }
    }

    public Task DeactivateAsync() => FlushPendingSaveAsync();

    private Task StartSaveLoop()
    {
        if (_activeSaveTask is { IsCompleted: false })
        {
            return _activeSaveTask;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _activeSaveTask = completion.Task;
        _ = RunSaveLoopAsync(completion);
        return completion.Task;
    }

    private async Task RunSaveLoopAsync(TaskCompletionSource completion)
    {
        try
        {
            await SaveLoopAsync().ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Settings save loop failed: {ex}");
            completion.TrySetResult();
        }
    }

    private async Task SaveLoopAsync()
    {
        await _saveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _dispatcher.InvokeAsync(() =>
            {
                IsSaving = true;
                RaiseSaveStatusProperties();
            }).ConfigureAwait(false);

            while (!_disposed)
            {
                ConfigPatch? patch = null;
                int generation = 0;
                bool skip = false;
                await _dispatcher.InvokeAsync(() =>
                {
                    if (_disposed
                        || Draft is null
                        || Baseline is null
                        || HasClientValidationErrors()
                        || IsAnyHotkeyRecording)
                    {
                        skip = true;
                        return;
                    }

                    patch = BuildPatch();
                    if (patch is null)
                    {
                        skip = true;
                        return;
                    }

                    generation = _saveGeneration;
                    SaveError = string.Empty;
                    ClearServerInlineErrors();
                }).ConfigureAwait(false);

                if (skip || patch is null)
                {
                    break;
                }

                try
                {
                    ConfigPatchResult result = await _config.PatchAsync(patch).ConfigureAwait(false);
                    bool notify = _notifySaveSuccess;
                    if (notify)
                    {
                        _notifySaveSuccess = false;
                    }

                    await _dispatcher.InvokeAsync(() =>
                    {
                        if (_disposed)
                        {
                            return;
                        }

                        _hasSavedThisSession = true;
                        _justResetToDefaults = false;
                        IReadOnlyList<string> restart = MergeRestartRequired(result.RestartRequired, result.Config);
                        bool generationCurrent = generation == _saveGeneration;
                        if (generationCurrent)
                        {
                            AdoptConfig(result.Config, restart, preserveTradeLeagueDraft: true);
                        }
                        else
                        {
                            ApplyPersistedConfigPreservingDraft(result.Config, restart);
                        }

                        if (notify)
                        {
                            _toasts.ShowSuccess("Settings saved");
                        }

                        if (generationCurrent
                            && _localEndpointRefreshPendingAfterSave
                            && IsLocalProvider)
                        {
                            _localEndpointRefreshPendingAfterSave = false;
                            if (TryValidateLocalEndpoint(
                                    Draft?.Llm.ApiBaseUrl,
                                    out string endpoint,
                                    out string validationError)
                                && SavedConfigMatchesLocalEndpoint(endpoint, out _))
                            {
                                StartModelDiscoveryRefresh(forceRefresh: true);
                            }
                            else
                            {
                                _modelRefreshError = !string.IsNullOrWhiteSpace(validationError)
                                    ? validationError
                                    : string.IsNullOrWhiteSpace(SaveError)
                                        ? "Local server URL could not be saved."
                                        : SaveError;
                                IsRefreshingModels = false;
                                NotifyModelDiscoveryUi();
                            }
                        }
                    }).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    string detail = RelativeTimeFormatter.ErrorText(ex);
                    string message = detail.Length > 0 ? detail : "Could not save settings";
                    await _dispatcher.InvokeAsync(() =>
                    {
                        if (_disposed)
                        {
                            return;
                        }

                        _notifySaveSuccess = false;
                        SaveError = message;
                        _localEndpointRefreshPendingAfterSave = false;
                        if (patch!.Llm is not null && ex is not ConfigValidationException)
                        {
                            RestoreLlmFromLiveConfig();
                        }
                        else if (patch!.Llm is not null)
                        {
                            ResetModelDiscoveryForScopeChange();
                        }

                        ApplyInferredServerError(message);
                        _toasts.ShowError(detail.Length > 0 ? $"Could not save settings: {detail}" : "Could not save settings");
                    }).ConfigureAwait(false);
                    break;
                }
            }
        }
        finally
        {
            try
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    IsSaving = false;
                    UpdateComputedState();
                    RaiseSaveStatusProperties();
                }).ConfigureAwait(false);
            }
            finally
            {
                _saveGate.Release();
            }
        }
    }

    private void ApplyPersistedConfigPreservingDraft(ConfigView persisted, IReadOnlyList<string> restartRequired)
    {
        _isAdoptingConfig = true;
        try
        {
            Baseline = CloneConfig(persisted);
            ClearServerInlineErrorFields();
            RestartRequired = restartRequired;
            SaveError = string.Empty;
            RefreshVoiceOptions();
            SyncScreenResolutionOptions();
            RefreshErrors();
        }
        finally
        {
            _isAdoptingConfig = false;
        }

        UpdateComputedState();
        RaiseSaveStatusProperties();
    }

    private void CaptureRunningRestartBaseline(ConfigView view)
    {
        if (_hasRunningRestartBaseline)
        {
            return;
        }

        _hasRunningRestartBaseline = true;
        _runningSttDevice = NormalizeRestartDevice(view.Stt.Device);
        _runningTtsDevice = NormalizeRestartDevice(view.Tts.Device);
        _runningPoe2Enabled = view.Poe2.Enabled;
        _runningClientLogPath = NormalizeRestartPath(view.Poe2.ClientLogPath);
    }

    private IReadOnlyList<string> MergeRestartRequired(IReadOnlyList<string>? incoming, ConfigView? persisted = null)
    {
        var merged = new List<string>(_restartRequired);
        if (incoming is not null)
        {
            foreach (string key in incoming)
            {
                if (IsRestartOnlySettingKey(key) && !merged.Contains(key))
                {
                    merged.Add(key);
                }
            }
        }

        if (_hasRunningRestartBaseline && persisted is not null && Baseline is not null)
        {
            static bool RevertedToRunning(string previous, string running, string current) =>
                !string.Equals(previous, running, StringComparison.Ordinal)
                && string.Equals(current, running, StringComparison.Ordinal);

            if (RevertedToRunning(
                    NormalizeRestartDevice(Baseline.Stt.Device),
                    _runningSttDevice,
                    NormalizeRestartDevice(persisted.Stt.Device)))
            {
                merged.RemoveAll(static key => string.Equals(key, "stt.device", StringComparison.Ordinal));
            }

            if (RevertedToRunning(
                    NormalizeRestartDevice(Baseline.Tts.Device),
                    _runningTtsDevice,
                    NormalizeRestartDevice(persisted.Tts.Device)))
            {
                merged.RemoveAll(static key => string.Equals(key, "tts.device", StringComparison.Ordinal));
            }

            if (Baseline.Poe2.Enabled != _runningPoe2Enabled && persisted.Poe2.Enabled == _runningPoe2Enabled)
            {
                merged.RemoveAll(static key => string.Equals(key, "poe2.enabled", StringComparison.Ordinal));
            }

            if (RevertedToRunning(
                    NormalizeRestartPath(Baseline.Poe2.ClientLogPath),
                    _runningClientLogPath,
                    NormalizeRestartPath(persisted.Poe2.ClientLogPath)))
            {
                merged.RemoveAll(static key => string.Equals(key, "poe2.client_log_path", StringComparison.Ordinal));
            }
        }

        return merged;
    }

    private static string NormalizeRestartDevice(string? device) =>
        (device ?? string.Empty).Trim().ToLowerInvariant();

    private static string NormalizeRestartPath(string? path) =>
        (path ?? string.Empty).Trim();

    private static bool IsRestartOnlySettingKey(string key) =>
        RestartOnlySettingKeys.Contains(key, StringComparer.Ordinal);

    private static string DescribeRestartKey(string key) => key switch
    {
        "poe2.enabled" => "Path of Exile 2 setting",
        "poe2.client_log_path" => "Path of Exile 2 Client.txt path",
        "poe2.auto_stage_copied_items" => "Auto-stage copied PoE2 items",
        "poe2.pob2_build_path" => "PoB2 build XML path",
        "poe2.trade_league" => "PoE2 Trade2 league",
        "stt.device" => "Speech-to-text device",
        "tts.device" => "Text-to-speech device",
        _ => key,
    };

    private string FirstValidationError()
    {
        string? error = MaxTurnsError
            ?? IdleResetError
            ?? CompactAtTurnsError
            ?? CompactIdleError
            ?? TtsSpeedError
            ?? RecordingModeError
            ?? SilenceDetectorError
            ?? VadThresholdError
            ?? SilenceStopMsError
            ?? SilenceThresholdRmsError
            ?? MinSpeechMsError
            ?? NoSpeechTimeoutMsError
            ?? SpeakTypedRepliesError
            ?? MinimizeToTrayError
            ?? CloseToTrayError
            ?? TtsEngineError
            ?? TtsVoiceError
            ?? SupertonicStepsError
            ?? ZonosIdleUnloadError
            ?? SttDeviceError
            ?? TtsDeviceError
            ?? ModelError
            ?? EffortError
            ?? ScreenMaxWidthError
            ?? ApiBaseUrlError
            ?? TradeLeagueError;
        if (!string.IsNullOrWhiteSpace(error))
        {
            return error;
        }

        foreach (KeybindFieldViewModel row in HotkeyRows)
        {
            if (!string.IsNullOrWhiteSpace(row.Error))
            {
                return $"{row.Label}: {row.Error}";
            }
        }

        return "Fix the highlighted settings to save changes.";
    }

    private void RaiseSaveStatusProperties()
    {
        OnPropertyChanged(nameof(SaveStatusText));
        OnPropertyChanged(nameof(SaveStatusIsError));
        OnPropertyChanged(nameof(HasSaveErrorBanner));
        OnPropertyChanged(nameof(SaveErrorBannerTitle));
        OnPropertyChanged(nameof(SaveErrorBannerMessage));
        OnPropertyChanged(nameof(SaveErrorPrimaryActionText));
        OnPropertyChanged(nameof(SaveErrorPrimaryActionCommand));
        OnPropertyChanged(nameof(HasPendingDebouncedSave));
    }

    private async Task SaveInternalAsync()
    {
        if (!CanSave)
        {
            return;
        }

        _notifySaveSuccess = true;
        try
        {
            await FlushPendingSaveAsync().ConfigureAwait(true);
        }
        finally
        {
            _notifySaveSuccess = false;
        }
    }

    private async Task RetrySaveAsync()
    {
        if (!CanRetrySave)
        {
            return;
        }

        if (Draft is not null && Baseline is not null && BuildPatch() is not null)
        {
            await FlushPendingSaveAsync().ConfigureAwait(true);
            return;
        }

        SaveError = string.Empty;
        UpdateComputedState();
    }

    private void RevertToPersisted()
    {
        if (!CanRevert || Draft is null || Baseline is null)
        {
            return;
        }

        ConfigView persisted = CloneConfig(Baseline);
        IReadOnlyList<string> restart = [.. _restartRequired];
        CancelDebounce();
        _debouncePending = false;
        _justResetToDefaults = false;
        string previousTheme = ThemeCatalog.NormalizeTheme(Draft.Ui.Theme);
        string restoredTheme = ThemeCatalog.NormalizeTheme(persisted.Ui.Theme);
        AdoptConfig(persisted, restart);
        if (!string.Equals(previousTheme, restoredTheme, StringComparison.Ordinal))
        {
            ThemePaletteService.ApplyTheme(restoredTheme);
        }

        SaveError = string.Empty;
        UpdateComputedState();
    }

    private bool CanResetSection(Func<ConfigView, bool> isDefault)
    {
        ConfigView? current = Baseline;
        return current is not null
            && !IsLoading
            && !HasLoadError
            && !IsSaving
            && !isDefault(current);
    }

    private async Task ResetSectionAsync(Func<ConfigPatch> buildPatch, bool cancelRecorders)
    {
        if (_disposed || Baseline is null || Draft is null || IsLoading || HasLoadError || IsSaving)
        {
            return;
        }

        CancelDebounce();
        _debouncePending = false;
        if (cancelRecorders)
        {
            _pendingHotkeyAutoSave = false;
            if (Recorder.IsRecording)
            {
                Recorder.Cancel();
            }

            if (ControllerRecorder.IsRecording)
            {
                ControllerRecorder.CancelRecording();
            }
        }

        _saveGeneration++;
        await _saveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            ConfigPatch? patch = null;
            await _dispatcher.InvokeAsync(() =>
            {
                if (_disposed || Baseline is null || Draft is null)
                {
                    return;
                }

                IsSaving = true;
                SaveError = string.Empty;
                ClearServerInlineErrors();
                patch = buildPatch();
            }).ConfigureAwait(false);

            if (patch is null)
            {
                return;
            }

            ConfigPatchResult result = await _config.PatchAsync(patch).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                if (_disposed)
                {
                    return;
                }

                _hasSavedThisSession = true;
                IReadOnlyList<string> restart = MergeRestartRequired(result.RestartRequired, result.Config);
                AdoptConfig(result.Config, restart);
                if (patch.Ui?.Theme is not null)
                {
                    ThemePaletteService.ApplyTheme(result.Config.Ui.Theme);
                }

                _justResetToDefaults = true;
                RaiseSaveStatusProperties();
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string detail = RelativeTimeFormatter.ErrorText(ex);
            string message = detail.Length > 0 ? detail : "Could not reset settings";
            await _dispatcher.InvokeAsync(() =>
            {
                if (_disposed)
                {
                    return;
                }

                _justResetToDefaults = false;
                SaveError = message;
                _toasts.ShowError(detail.Length > 0
                    ? $"Could not reset settings: {detail}"
                    : "Could not reset settings");
            }).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    IsSaving = false;
                    UpdateComputedState();
                    RaiseSaveStatusProperties();
                }).ConfigureAwait(false);
            }
            finally
            {
                _saveGate.Release();
            }
        }
    }

    private async Task RestartAppAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await FlushPendingSaveAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Settings flush before restart failed: {ex}");
        }

        if (_disposed)
        {
            return;
        }

        try
        {
            _restartAction();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceError($"Restart failed: {ex}");
            _toasts.ShowError("Could not restart Backseat. Close and reopen the app.");
        }
    }

    private void RestoreLlmFromLiveConfig()
    {
        if (Draft is null || Baseline is null)
        {
            return;
        }

        LlmConfigView live = _config.GetView().Llm;
        string provider = LlmProviderCatalog.NormalizeKey(live.Provider);
        if (!LlmProviderCatalog.IsKnown(provider))
        {
            provider = LlmProviderCatalog.DefaultProviderKey;
        }

        string model = (live.Model ?? string.Empty).Trim();
        string effort = (live.Effort ?? string.Empty).Trim().ToLowerInvariant();
        string apiBaseUrl = (live.ApiBaseUrl ?? string.Empty).Trim();
        Draft.Llm.Provider = provider;
        Draft.Llm.Model = model;
        Draft.Llm.Effort = effort;
        Draft.Llm.ApiBaseUrl = apiBaseUrl;
        Baseline.Llm.Provider = provider;
        Baseline.Llm.Model = model;
        Baseline.Llm.Effort = effort;
        Baseline.Llm.ApiBaseUrl = apiBaseUrl;
        ResetModelDiscoveryForScopeChange();
        _localEndpointRefreshPendingAfterSave = false;
        ResolveAndStoreModelDiscoverySnapshot(provider);
        _modelRefreshError = _modelDiscoverySnapshot?.Error;
        SyncModelPresetOptions();
        SyncSelectedLocalPreset(apiBaseUrl);
        OnPropertyChanged(nameof(Provider));
        OnPropertyChanged(nameof(ModelPresetOptions));
        OnPropertyChanged(nameof(ModelPresets));
        OnPropertyChanged(nameof(DefaultModelPlaceholder));
        OnPropertyChanged(nameof(Model));
        OnPropertyChanged(nameof(SelectedModelPreset));
        OnPropertyChanged(nameof(SelectedModelPresetOption));
        OnPropertyChanged(nameof(ModelDisplayText));
        OnPropertyChanged(nameof(IsModelDefaultPlaceholder));
        OnPropertyChanged(nameof(ApiBaseUrl));
        OnPropertyChanged(nameof(SelectedLocalPreset));
        OnPropertyChanged(nameof(Effort));
        OnPropertyChanged(nameof(IsEffortEditable));
        OnPropertyChanged(nameof(ScreenMaxWidth));
        OnPropertyChanged(nameof(ScreenResolutionGuidance));
        OnPropertyChanged(nameof(ScreenResolutionSummaryText));
        NotifyModelDiscoveryUi();
        OnPropertyChanged(nameof(SelectedProviderStatusText));
        OnPropertyChanged(nameof(SelectedProviderInstalled));
        OnPropertyChanged(nameof(HasSelectedProviderStatus));
        OnPropertyChanged(nameof(AiModelSummaryText));
        OnPropertyChanged(nameof(EngineLlmProviderLabel));
        RefreshApiKeyStatusForCurrentProvider();
        NotifyAiProviderModeChanged();
        RefreshErrors();
    }

    private void ClearServerInlineErrors()
    {
        ClearServerInlineErrorFields();
        RefreshErrors();
    }

    private void ClearServerInlineErrorFields()
    {
        _serverMaxTurnsError = null;
        _serverIdleResetError = null;
        _serverCompactAtError = null;
        _serverCompactIdleError = null;
        _serverTtsSpeedError = null;
        _serverRecordingModeError = null;
        _serverSilenceDetectorError = null;
        _serverVadThresholdError = null;
        _serverSilenceStopError = null;
        _serverSilenceThresholdError = null;
        _serverMinSpeechError = null;
        _serverNoSpeechError = null;
        _serverSpeakTypedRepliesError = null;
        _serverMinimizeToTrayError = null;
        _serverCloseToTrayError = null;
        _serverTtsMutedError = null;
        _serverTtsEngineError = null;
        _serverTtsVoiceError = null;
        _serverPocketTtsVoiceError = null;
        _serverSupertonicVoiceError = null;
        _serverSupertonicStepsError = null;
        _serverZonosVoiceError = null;
        _serverZonosIdleUnloadError = null;
        _serverSttDeviceError = null;
        _serverTtsDeviceError = null;
        _serverModelError = null;
        _serverEffortError = null;
        _serverScreenMaxWidthError = null;
        _serverApiBaseUrlError = null;
        _serverTradeLeagueError = null;
        foreach (KeybindFieldViewModel row in HotkeyRows)
        {
            row.SetError(null);
        }
    }

    private void ApplyInferredServerError(string message)
    {
        Match match = FieldPathRegex.Match(message);
        if (!match.Success)
        {
            RefreshErrors();
            return;
        }

        string section = match.Groups[1].Value.ToLowerInvariant();
        string key = match.Groups[2].Value.ToLowerInvariant();
        switch ($"{section}.{key}")
        {
            case "llm.max_turns":
                _serverMaxTurnsError = message;
                break;
            case "llm.idle_reset_seconds":
                _serverIdleResetError = message;
                break;
            case "llm.compact_at_turns":
                _serverCompactAtError = message;
                break;
            case "llm.compact_idle_seconds":
                _serverCompactIdleError = message;
                break;
            case "tts.speed":
                _serverTtsSpeedError = message;
                break;
            case "audio.recording_mode":
                _serverRecordingModeError = message;
                break;
            case "audio.silence_detector":
                _serverSilenceDetectorError = message;
                break;
            case "audio.vad_threshold":
                _serverVadThresholdError = message;
                break;
            case "audio.silence_stop_ms":
                _serverSilenceStopError = message;
                break;
            case "audio.silence_threshold_rms":
                _serverSilenceThresholdError = message;
                break;
            case "audio.min_speech_ms":
                _serverMinSpeechError = message;
                break;
            case "audio.no_speech_timeout_ms":
                _serverNoSpeechError = message;
                break;
            case "ui.speak_typed_replies":
                _serverSpeakTypedRepliesError = message;
                break;
            case "ui.minimize_to_tray":
                _serverMinimizeToTrayError = message;
                break;
            case "ui.close_to_tray":
                _serverCloseToTrayError = message;
                break;
            case "audio.tts_muted":
                _serverTtsMutedError = message;
                break;
            case "tts.engine":
                _serverTtsEngineError = message;
                break;
            case "tts.voice":
                _serverTtsVoiceError = message;
                break;
            case "tts.pocket_voice":
                _serverPocketTtsVoiceError = message;
                break;
            case "tts.supertonic_voice":
                _serverSupertonicVoiceError = message;
                break;
            case "tts.supertonic_steps":
                _serverSupertonicStepsError = message;
                break;
            case "tts.zonos_voice":
                _serverZonosVoiceError = message;
                break;
            case "tts.zonos_idle_unload_minutes":
                _serverZonosIdleUnloadError = message;
                break;
            case "stt.device":
                _serverSttDeviceError = message;
                break;
            case "tts.device":
                _serverTtsDeviceError = message;
                break;
            case "llm.model":
                _serverModelError = message;
                break;
            case "llm.effort":
                _serverEffortError = message;
                break;
            case "screen.max_width":
                _serverScreenMaxWidthError = message;
                break;
            case "llm.api_base_url":
                _serverApiBaseUrlError = IsLocalProvider
                    ? FriendlyLocalBaseUrlMessage
                    : FriendlyRemoteApiBaseUrlMessage;
                break;
            case "poe2.trade_league":
                _serverTradeLeagueError = message;
                break;
            default:
                if (string.Equals(section, "hotkeys", StringComparison.Ordinal))
                {
                    KeybindFieldViewModel? row = Recorder.FindField(key);
                    if (row is not null)
                    {
                        row.SetServerError(message);
                    }
                }

                break;
        }

        RefreshErrors();
    }

    private void OnCommandError(Exception exception)
    {
        string detail = RelativeTimeFormatter.ErrorText(exception);
        _toasts.ShowError(detail.Length > 0 ? $"Could not save settings: {detail}" : "Could not save settings");
    }

    private void RequestAudioTestFlush()
    {
        CancelDebounce();
        _debouncePending = false;
        RaiseSaveStatusProperties();
        if (Draft is not null
            && Baseline is not null
            && !HasClientValidationErrors()
            && !IsAnyHotkeyRecording
            && BuildPatch() is not null)
        {
            _saveGeneration++;
            _ = StartSaveLoop();
        }
    }

    // ----- Helpers -----

    private static string NonEmptyOr(string? value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private static string NormalizeComputeDevice(string? raw)
    {
        string normalized = (raw ?? string.Empty).Trim().ToLowerInvariant();
        return normalized is "cpu" or "cuda" ? normalized : "cuda";
    }

    private static string FormatDeviceShort(string? raw) =>
        string.Equals(NormalizeComputeDevice(raw), "cpu", StringComparison.Ordinal) ? "CPU" : "CUDA";

    private static string ShortProviderLabel(string? providerKey) =>
        LlmProviderCatalog.NormalizeKey(providerKey) switch
        {
            LlmProviderCatalog.Agy => "Antigravity",
            LlmProviderCatalog.Claude => "Claude Code",
            LlmProviderCatalog.Codex => "Codex",
            LlmProviderCatalog.Pi => "pi",
            LlmProviderCatalog.Gemini => "Google Gemini",
            LlmProviderCatalog.OpenAi => "OpenAI",
            LlmProviderCatalog.OpenRouter => "OpenRouter",
            LlmProviderCatalog.Local => "Local LLM",
            string other => other,
        };

    private static string ProviderCliLabel(string? providerKey) =>
        LlmProviderCatalog.NormalizeKey(providerKey) switch
        {
            LlmProviderCatalog.Agy => "Antigravity CLI",
            LlmProviderCatalog.Claude => "Claude Code CLI",
            LlmProviderCatalog.Codex => "Codex CLI",
            LlmProviderCatalog.Pi => "pi CLI",
            LlmProviderCatalog.Local => "Local LLM",
            string other => LlmProviderCatalog.IsKnown(other) ? LlmProviderCatalog.LabelForProvider(other) : other,
        };

    private static string GetHotkey(HotkeysConfigView hotkeys, string field)
    {
        return field switch
        {
            "ptt_vision" => hotkeys.PttVision ?? string.Empty,
            "ptt_clipboard" => hotkeys.PttClipboard ?? string.Empty,
            "conversation" => hotkeys.Conversation ?? string.Empty,
            "ptt_voice_only" => hotkeys.PttVoiceOnly ?? string.Empty,
            "snap_vision" => hotkeys.SnapVision ?? string.Empty,
            "snap_clipboard" => hotkeys.SnapClipboard ?? string.Empty,
            "save_gear" => hotkeys.SaveGear ?? string.Empty,
            "switch_profile" => hotkeys.SwitchProfile ?? string.Empty,
            "reset_memory" => hotkeys.ResetMemory ?? string.Empty,
            "stop_speaking" => hotkeys.StopSpeaking ?? string.Empty,
            "compact_session" => hotkeys.CompactSession ?? string.Empty,
            "toggle_mic_mute" => hotkeys.ToggleMicMute ?? string.Empty,
            _ => string.Empty,
        };
    }

    private static void SetHotkey(HotkeysConfigView hotkeys, string field, string value)
    {
        string text = value ?? string.Empty;
        switch (field)
        {
            case "ptt_vision":
                hotkeys.PttVision = text;
                break;
            case "ptt_clipboard":
                hotkeys.PttClipboard = text;
                break;
            case "conversation":
                hotkeys.Conversation = text;
                break;
            case "ptt_voice_only":
                hotkeys.PttVoiceOnly = text;
                break;
            case "snap_vision":
                hotkeys.SnapVision = text;
                break;
            case "snap_clipboard":
                hotkeys.SnapClipboard = text;
                break;
            case "save_gear":
                hotkeys.SaveGear = text;
                break;
            case "switch_profile":
                hotkeys.SwitchProfile = text;
                break;
            case "reset_memory":
                hotkeys.ResetMemory = text;
                break;
            case "stop_speaking":
                hotkeys.StopSpeaking = text;
                break;
            case "compact_session":
                hotkeys.CompactSession = text;
                break;
            case "toggle_mic_mute":
                hotkeys.ToggleMicMute = text;
                break;
        }
    }

    private static ConfigView CloneConfig(ConfigView source)
    {
        return new ConfigView
        {
            Hotkeys = new HotkeysConfigView
            {
                PttVision = source.Hotkeys.PttVision,
                PttClipboard = source.Hotkeys.PttClipboard,
                Conversation = source.Hotkeys.Conversation,
                PttVoiceOnly = source.Hotkeys.PttVoiceOnly,
                StopSpeaking = source.Hotkeys.StopSpeaking,
                SnapVision = source.Hotkeys.SnapVision,
                SnapClipboard = source.Hotkeys.SnapClipboard,
                SwitchProfile = source.Hotkeys.SwitchProfile,
                ResetMemory = source.Hotkeys.ResetMemory,
                SaveGear = source.Hotkeys.SaveGear,
                CompactSession = source.Hotkeys.CompactSession,
                ToggleMicMute = source.Hotkeys.ToggleMicMute,
            },
            ControllerHotkeys = new ControllerHotkeysConfigView
            {
                Enabled = source.ControllerHotkeys.Enabled,
                DeviceMode = source.ControllerHotkeys.DeviceMode,
                DeviceSlot = source.ControllerHotkeys.DeviceSlot,
                GlyphStyle = source.ControllerHotkeys.GlyphStyle,
                ActivationMode = source.ControllerHotkeys.ActivationMode,
                HoldThresholdMs = source.ControllerHotkeys.HoldThresholdMs,
                VoiceTriggerMode = source.ControllerHotkeys.VoiceTriggerMode,
                PollHz = source.ControllerHotkeys.PollHz,
                Conversation = source.ControllerHotkeys.Conversation,
                PttVision = source.ControllerHotkeys.PttVision,
                PttClipboard = source.ControllerHotkeys.PttClipboard,
                PttVoiceOnly = source.ControllerHotkeys.PttVoiceOnly,
                StopSpeaking = source.ControllerHotkeys.StopSpeaking,
                ToggleMute = source.ControllerHotkeys.ToggleMute,
                SnapVision = source.ControllerHotkeys.SnapVision,
            },
            Audio = new AudioConfigView
            {
                InputDevice = source.Audio.InputDevice,
                OutputDevice = source.Audio.OutputDevice,
                ChimesEnabled = source.Audio.ChimesEnabled,
                ChimesVolume = source.Audio.ChimesVolume,
                MinHoldMs = source.Audio.MinHoldMs,
                MaxRecordS = source.Audio.MaxRecordS,
                RecordingMode = source.Audio.RecordingMode,
                SilenceDetector = source.Audio.SilenceDetector,
                VadThreshold = source.Audio.VadThreshold,
                SilenceStopMs = source.Audio.SilenceStopMs,
                SilenceThresholdRms = source.Audio.SilenceThresholdRms,
                MinSpeechMs = source.Audio.MinSpeechMs,
                NoSpeechTimeoutMs = source.Audio.NoSpeechTimeoutMs,
                TtsMuted = source.Audio.TtsMuted,
            },
            Screen = new ScreenConfigView
            {
                MaxWidth = source.Screen.MaxWidth,
                Format = source.Screen.Format,
                Quality = source.Screen.Quality,
                CaptureActiveMonitor = source.Screen.CaptureActiveMonitor,
                MaxStagedImages = source.Screen.MaxStagedImages,
                MaxStagedClips = source.Screen.MaxStagedClips,
                StagingTtlSeconds = source.Screen.StagingTtlSeconds,
                DedupeLiveCapture = source.Screen.DedupeLiveCapture,
            },
            Stt = new SttConfigView
            {
                Model = source.Stt.Model,
                Device = source.Stt.Device,
                ComputeType = source.Stt.ComputeType,
                Language = source.Stt.Language,
            },
            Tts = new TtsConfigView
            {
                Engine = TtsEngineCatalog.NormalizeKey(source.Tts.Engine),
                Voice = source.Tts.Voice,
                PocketVoice = TtsEngineCatalog.NormalizePocketVoice(source.Tts.PocketVoice),
                SupertonicVoice = TtsEngineCatalog.NormalizeSupertonicVoice(source.Tts.SupertonicVoice),
                SupertonicLanguage = TtsEngineCatalog.NormalizeSupertonicLanguage(source.Tts.SupertonicLanguage),
                SupertonicSteps = TtsEngineCatalog.NormalizeSupertonicSteps(source.Tts.SupertonicSteps),
                ZonosVoice = TtsEngineCatalog.NormalizeZonosVoice(source.Tts.ZonosVoice),
                ZonosUseGpu = source.Tts.ZonosUseGpu,
                ZonosIdleUnloadMinutes = TtsEngineCatalog.NormalizeZonosIdleUnloadMinutes(source.Tts.ZonosIdleUnloadMinutes),
                Speed = source.Tts.Speed,
                Volume = source.Tts.Volume,
                Device = source.Tts.Device,
            },
            Llm = new LlmConfigView
            {
                Backend = source.Llm.Backend,
                Provider = source.Llm.Provider,
                Model = source.Llm.Model,
                Effort = source.Llm.Effort,
                MaxTurns = source.Llm.MaxTurns,
                IdleResetSeconds = source.Llm.IdleResetSeconds,
                TurnTimeoutSeconds = source.Llm.TurnTimeoutSeconds,
                AutoCompact = source.Llm.AutoCompact,
                CompactAtTurns = source.Llm.CompactAtTurns,
                CompactIdleSeconds = source.Llm.CompactIdleSeconds,
                CompactTimeoutSeconds = source.Llm.CompactTimeoutSeconds,
                CompactBargeWaitMs = source.Llm.CompactBargeWaitMs,
                CompactPrewarm = source.Llm.CompactPrewarm,
                GeminiSearchGrounding = source.Llm.GeminiSearchGrounding,
                ApiBaseUrl = source.Llm.ApiBaseUrl,
            },
            Memory = new MemoryConfigView
            {
                Enabled = source.Memory.Enabled,
                AutoCapture = source.Memory.AutoCapture,
                ConfirmMassChanges = source.Memory.ConfirmMassChanges,
                HandoffMaxAgeHours = source.Memory.HandoffMaxAgeHours,
                HistoryLimit = source.Memory.HistoryLimit,
            },
            Poe2 = new Poe2ConfigView
            {
                Enabled = source.Poe2.Enabled,
                ClientLogPath = source.Poe2.ClientLogPath,
                AutoStageCopiedItems = source.Poe2.AutoStageCopiedItems,
                Pob2BuildPath = source.Poe2.Pob2BuildPath,
                TradeLeague = source.Poe2.TradeLeague,
                WikiLookupEnabled = source.Poe2.WikiLookupEnabled,
                WikiCacheIcons = source.Poe2.WikiCacheIcons,
                RequirePoe2ItemOnF10 = source.Poe2.RequirePoe2ItemOnF10,
            },
            Ui = new UiConfigView
            {
                Theme = ThemeCatalog.NormalizeTheme(source.Ui.Theme),
                SpeakTypedReplies = source.Ui.SpeakTypedReplies,
                MinimizeToTray = source.Ui.MinimizeToTray,
                CloseToTray = source.Ui.CloseToTray,
            },
            ActiveProfile = source.ActiveProfile,
        };
    }

    private void InitializeThemeOptions(string? initialTheme)
    {
        string normalized = ThemeCatalog.NormalizeTheme(initialTheme);
        string selectedKey = ThemeCatalog.IsKnownTheme(normalized) ? normalized : ThemeCatalog.DefaultTheme;
        foreach (ThemeDescriptor descriptor in ThemeCatalog.Themes)
        {
            _themeOptions.Add(new ThemeOptionViewModel(
                descriptor,
                string.Equals(descriptor.Key, selectedKey, StringComparison.Ordinal),
                key => SelectedThemeKey = key));
        }
    }

    private void SyncThemeOptionSelection(string? themeKey)
    {
        string normalized = ThemeCatalog.NormalizeTheme(themeKey);
        string selectedKey = ThemeCatalog.IsKnownTheme(normalized) ? normalized : ThemeCatalog.DefaultTheme;
        foreach (ThemeOptionViewModel option in _themeOptions)
        {
            option.IsSelected = string.Equals(option.Key, selectedKey, StringComparison.Ordinal);
        }
    }
}
