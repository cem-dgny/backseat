using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Security;

namespace Backseat.App.ViewModels;

/// <summary>Top-level screen shown inside the first-run onboarding wizard.</summary>
public enum OnboardingStep
{
    Choice,
    ChatGpt,
    ApiKey,
    LocalLlm,
    DetectExisting,
    Connected,
}

/// <summary>Top-level stage shown in the 5-step onboarding wizard.</summary>
public enum OnboardingWizardStage
{
    Ai = 1,
    Game = 2,
    Voice = 3,
    Controls = 4,
    Personalize = 5,
}

/// <summary>Discrete state within Path 1 (Sign in with ChatGPT).</summary>
public enum ChatGptSetupPhase
{
    Idle,
    Downloading,
    BrowserWaiting,
    DeviceCode,
    Error,
    Connected,
}

/// <summary>Result returned by the injectable API key verification seam.</summary>
public sealed record OnboardingApiKeyTestResult(
    bool Ok,
    string Message,
    IReadOnlyList<string>? Models = null,
    string? Hint = null);

/// <summary>Detected local assistant returned by Path 3 auto-detection.</summary>
public sealed record DetectedCliProvider(
    string ProviderKey,
    string DisplayName,
    string ResolvedPath,
    string DefaultModel,
    string SourceLabel = "Installed");

/// <summary>Selectable BYOK provider metadata for Path 2.</summary>
public sealed record ApiKeyProviderOption(
    string Key,
    string DisplayName,
    string ShortName,
    string GetKeyUrl,
    string GetKeyLabel,
    string DefaultModel,
    string? PrivacyNote)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// ViewModel for the calm, plain-English First-Run Setup Wizard (Batch Q).
/// Can be constructed standalone with optional injectable seams so Wave P1-W2
/// and P2-W2 can host it inside <c>MainWindow</c> without changing view code.
/// </summary>
public sealed partial class OnboardingViewModel : ObservableObject, IDisposable
{
    public const string GeminiKeyUrl = "https://aistudio.google.com/apikey";
    public const string OpenRouterKeyUrl = "https://openrouter.ai/keys";
    public const string OpenAiKeyUrl = "https://platform.openai.com/api-keys";
    public const string VcRedistUrl = "https://aka.ms/vs/17/release/vc_redist.x64.exe";
    public const string GeminiPrivacyNoteText =
        "Google's free tier has daily limits and may use prompts to improve models; keys stay in Windows Credential Manager.";
    public const string SetupPrivacyNoteText =
        "Setup: Signing in or clicking \"Test & Connect\" only contacts your chosen AI provider to verify access.";
    public const string LivePrivacyNoteText =
        "Live: Pressing \"Send\" or using a voice shortcut shares your question along with any screenshots or queued clipboard items you include. Nothing is captured or sent in the background.";
    private const string DefaultDownloadPhaseLabel = "Preparing download...";
    private const string DefaultDeviceCodeStatusText =
        "Enter this one-time code in your browser to finish signing in.";
    private const string FriendlyLocalBaseUrlMessage =
        "Use a loopback URL like http://localhost:11434/v1, http://127.0.0.1:11434/v1, or http://[::1]:11434/v1.";

    private readonly ICodexRuntimeManager? _codexRuntime;
    private readonly ISecretStore? _secretStore;
    private readonly Func<string, string, CancellationToken, Task<OnboardingApiKeyTestResult>>? _testApiKeyAsync;
    private readonly Func<string, CancellationToken, Task<OnboardingApiKeyTestResult>>? _testLocalServerAsync;
    private readonly Func<CancellationToken, Task<IReadOnlyList<DetectedCliProvider>>> _detectClisAsync;
    private readonly Action<string> _openUrl;
    private readonly Action<string> _copyText;
    private readonly SynchronizationContext? _uiContext;
    private readonly OnboardingGameStepViewModel _gameStep;
    private readonly OnboardingVoiceStepViewModel _voiceStep;
    private readonly OnboardingControlsStepViewModel _controlsStep;
    private readonly Action? _onFullWizardCompleted;
    private readonly Action? _onCompleteAndPersonalize;

    private CancellationTokenSource? _activeOperationCts;
    private long _activeOperationId;
    private bool _activeOperationCancelsCodexDownload;
    private volatile bool _disposed;
    private bool _isAiOnlyReentry;
    private OnboardingWizardStage _currentStage = OnboardingWizardStage.Ai;
    private OnboardingWizardStage _furthestStage = OnboardingWizardStage.Ai;
    private bool _aiStageCompleted;
    private bool _gameStageCompleted;
    private bool _voiceStageCompleted;
    private bool _controlsStageCompleted;
    private bool _personalizeStageCompleted;
    private bool _wizardCompleted;
    private string _aiProviderLabel = string.Empty;
    private string _aiModelLabel = string.Empty;

    private OnboardingStep _currentStep = OnboardingStep.Choice;
    private ChatGptSetupPhase _chatGptPhase = ChatGptSetupPhase.Idle;
    private bool _isCompact;
    private bool _isReentry;
    private string _quietNotice = string.Empty;
    private string _backgroundStatusText = string.Empty;

    // Path 1 (ChatGPT / app-managed Codex runtime)
    private bool _isCodexInstalled;
    private bool _isCodexSignedIn;
    private string _codexInstalledVersion = string.Empty;
    private double _downloadProgressPercent;
    private string _downloadPhaseLabel = DefaultDownloadPhaseLabel;
    private string _downloadDetailText = string.Empty;
    private bool _downloadIsIndeterminate = true;
    private string _deviceVerificationUrl = string.Empty;
    private string _deviceCode = string.Empty;
    private string _deviceCodeStatusText = DefaultDeviceCodeStatusText;
    private bool _deviceCodeCopied;
    private string _chatGptErrorTitle = string.Empty;
    private string _chatGptErrorMessage = string.Empty;
    private string _chatGptErrorHint = string.Empty;
    private string _chatGptErrorCode = string.Empty;

    // Path 2 (BYOK API key)
    private ApiKeyProviderOption _selectedApiProvider;
    private bool _isTestingApiKey;
    private string _apiKeyErrorMessage = string.Empty;
    private string _apiKeyErrorHint = string.Empty;
    private string _apiKeyStatusMessage = string.Empty;

    // Local LLM path (Ollama / LM Studio / custom loopback)
    private string _localBaseUrl = LlmProviderCatalog.LocalDefaultBaseEndpoint;
    private string _selectedLocalPreset = LlmModelCatalog.LocalPresetOllama;
    private string _localBaseUrlError = string.Empty;
    private bool _isTestingLocalServer;
    private string _localStatusMessage = string.Empty;
    private string _localErrorMessage = string.Empty;
    private string _localErrorHint = string.Empty;
    private string _selectedLocalBaseUrl = string.Empty;

    // Path 3 (existing assistant detection)
    private bool _isDetectingClis;
    private bool _hasSearchedClis;
    private string _detectErrorMessage = string.Empty;

    // Connected state
    private string _selectedProviderKey = string.Empty;
    private string? _selectedModel;
    private string _connectedTitle = "You're connected!";
    private string _connectedSummary = string.Empty;
    private string _connectedDetail = string.Empty;

    public OnboardingViewModel(
        ICodexRuntimeManager? codexRuntime = null,
        ISecretStore? secretStore = null,
        Func<string, string, CancellationToken, Task<OnboardingApiKeyTestResult>>? testApiKeyAsync = null,
        Func<CancellationToken, Task<IReadOnlyList<DetectedCliProvider>>>? detectClisAsync = null,
        Action<string>? openUrl = null,
        Action<string>? copyText = null,
        bool isReentry = false,
        OnboardingGameStepViewModel? gameStep = null,
        OnboardingVoiceStepViewModel? voiceStep = null,
        OnboardingControlsStepViewModel? controlsStep = null,
        Action? onFullWizardCompleted = null,
        bool isAiOnlyReentry = false,
        Action? onCompleteAndPersonalize = null,
        Func<string, CancellationToken, Task<OnboardingApiKeyTestResult>>? testLocalServerAsync = null)
    {
        _codexRuntime = codexRuntime;
        _secretStore = secretStore;
        _testApiKeyAsync = testApiKeyAsync;
        _testLocalServerAsync = testLocalServerAsync;
        _detectClisAsync = detectClisAsync ?? DefaultDetectClisAsync;
        _openUrl = openUrl ?? DefaultOpenUrl;
        _copyText = copyText ?? DefaultCopyText;
        _uiContext = SynchronizationContext.Current;
        _isReentry = isReentry;
        _gameStep = gameStep ?? new OnboardingGameStepViewModel();
        _voiceStep = voiceStep ?? new OnboardingVoiceStepViewModel();
        _controlsStep = controlsStep ?? new OnboardingControlsStepViewModel();
        _onFullWizardCompleted = onFullWizardCompleted;
        _onCompleteAndPersonalize = onCompleteAndPersonalize;
        _isAiOnlyReentry = isAiOnlyReentry;
        _gameStep.PropertyChanged += OnStepPropertyChanged;
        _voiceStep.PropertyChanged += OnStepPropertyChanged;
        _controlsStep.PropertyChanged += OnStepPropertyChanged;

        ApiKeyProviders =
        [
            new ApiKeyProviderOption(
                Key: "gemini",
                DisplayName: "Google Gemini (Free tier available)",
                ShortName: "Google Gemini",
                GetKeyUrl: GeminiKeyUrl,
                GetKeyLabel: "Get a free Gemini key",
                DefaultModel: "gemini-2.5-flash",
                PrivacyNote: GeminiPrivacyNoteText),
            new ApiKeyProviderOption(
                Key: "openrouter",
                DisplayName: "OpenRouter",
                ShortName: "OpenRouter",
                GetKeyUrl: OpenRouterKeyUrl,
                GetKeyLabel: "Get an OpenRouter key",
                DefaultModel: "google/gemini-2.5-flash",
                PrivacyNote: null),
            new ApiKeyProviderOption(
                Key: "openai",
                DisplayName: "OpenAI",
                ShortName: "OpenAI",
                GetKeyUrl: OpenAiKeyUrl,
                GetKeyLabel: "Get an OpenAI key",
                DefaultModel: "gpt-5.4-mini",
                PrivacyNote: null),
        ];
        _selectedApiProvider = ApiKeyProviders[0];

        DetectedProviders = new ObservableCollection<DetectedCliProvider>();
        DetectedProviders.CollectionChanged += OnDetectedProvidersCollectionChanged;

        OpenChatGptPathCommand = new RelayCommand(OpenChatGptPath);
        OpenApiKeyPathCommand = new RelayCommand(() => OpenApiKeyPath());
        OpenLocalLlmPathCommand = new RelayCommand(OpenLocalLlmPath);
        OpenDetectPathCommand = new RelayCommand(OpenDetectPath);
        BackToChoiceCommand = new RelayCommand(ReturnToChoice);
        SkipWizardCommand = new AsyncRelayCommand(SkipWizardAsync);
        SkipCommand = SkipWizardCommand;
        FinishCommand = new RelayCommand(Finish);
        StartChatGptSetupCommand = new AsyncRelayCommand(StartChatGptSetupAsync, () => !IsChatGptBusy);
        CancelChatGptCommand = new RelayCommand(CancelActiveOperation);
        UseDeviceCodeCommand = new AsyncRelayCommand(StartDeviceCodeLoginAsync);
        OpenDeviceVerificationUrlCommand = new RelayCommand(OpenDeviceVerificationUrl, () => !string.IsNullOrWhiteSpace(DeviceVerificationUrl));
        CopyDeviceCodeCommand = new RelayCommand(CopyDeviceCode, () => !string.IsNullOrWhiteSpace(DeviceCode));
        SwitchToGeminiApiKeyCommand = new RelayCommand(() => OpenApiKeyPath("gemini"));
        OpenVcRedistLinkCommand = new RelayCommand(() => SafeOpenUrl(VcRedistUrl));
        OpenSelectedProviderKeyUrlCommand = new RelayCommand(() => SafeOpenUrl(SelectedApiProvider.GetKeyUrl));
        DetectAssistantsCommand = new AsyncRelayCommand(DetectAssistantsAsync, () => !IsDetectingClis);
        SelectDetectedProviderCommand = new RelayCommand<DetectedCliProvider>(SelectDetectedProvider);
        GoToStageCommand = new RelayCommand<object>(GoToStageFromParameter, CanGoToStageParameter);
        ContinueFromAiCommand = new AsyncRelayCommand(ContinueFromAiAsync, () => IsAiStage);
        ContinueFromGameCommand = new AsyncRelayCommand(ContinueFromGameAsync, () => IsGameStage);
        SkipGameStepCommand = new AsyncRelayCommand(SkipGameStepAsync, () => IsGameStage);
        ContinueFromVoiceCommand = new AsyncRelayCommand(ContinueFromVoiceAsync, () => IsVoiceStage);
        SkipVoiceStepCommand = new AsyncRelayCommand(SkipVoiceStepAsync, () => IsVoiceStage);
        ContinueFromControlsCommand = new AsyncRelayCommand(ContinueFromControlsAsync, () => IsControlsStage);
        SkipControlsStepCommand = new AsyncRelayCommand(SkipControlsStepAsync, () => IsControlsStage);
        BackStageCommand = new AsyncRelayCommand(BackStageAsync);
        CompleteWizardCommand = new AsyncRelayCommand(
            CompleteWizardAsync,
            () => IsPersonalizeStage && !_wizardCompleted);
        CompleteAndPersonalizeCommand = new AsyncRelayCommand(
            CompleteAndPersonalizeAsync,
            () => IsPersonalizeStage && !_wizardCompleted);
    }

    public event EventHandler? OnboardingFinished;

    public event EventHandler? OnboardingSkipped;

    public event Action<string, string?>? ProviderSelected;

    /// <summary>Optional view notification raised when the password input should be cleared.</summary>
    public event EventHandler? ClearApiKeyRequested;

    public IReadOnlyList<ApiKeyProviderOption> ApiKeyProviders { get; }

    public ObservableCollection<DetectedCliProvider> DetectedProviders { get; }

    public ICommand OpenChatGptPathCommand { get; }

    public ICommand OpenApiKeyPathCommand { get; }

    public ICommand OpenLocalLlmPathCommand { get; }

    public ICommand OpenDetectPathCommand { get; }

    public ICommand BackToChoiceCommand { get; }

    public ICommand SkipCommand { get; }

    public AsyncRelayCommand SkipWizardCommand { get; }

    public ICommand FinishCommand { get; }

    public AsyncRelayCommand StartChatGptSetupCommand { get; }

    public ICommand CancelChatGptCommand { get; }

    public AsyncRelayCommand UseDeviceCodeCommand { get; }

    public RelayCommand OpenDeviceVerificationUrlCommand { get; }

    public RelayCommand CopyDeviceCodeCommand { get; }

    public ICommand SwitchToGeminiApiKeyCommand { get; }

    public ICommand OpenVcRedistLinkCommand { get; }

    public ICommand OpenSelectedProviderKeyUrlCommand { get; }

    public AsyncRelayCommand DetectAssistantsCommand { get; }

    public ICommand SelectDetectedProviderCommand { get; }

    public OnboardingGameStepViewModel GameStep => _gameStep;

    public OnboardingVoiceStepViewModel VoiceStep => _voiceStep;

    public OnboardingControlsStepViewModel ControlsStep => _controlsStep;

    public RelayCommand<object> GoToStageCommand { get; }

    public AsyncRelayCommand ContinueFromAiCommand { get; }

    public AsyncRelayCommand ContinueFromGameCommand { get; }

    public AsyncRelayCommand SkipGameStepCommand { get; }

    public AsyncRelayCommand ContinueFromVoiceCommand { get; }

    public AsyncRelayCommand SkipVoiceStepCommand { get; }

    public AsyncRelayCommand ContinueFromControlsCommand { get; }

    public AsyncRelayCommand SkipControlsStepCommand { get; }

    public AsyncRelayCommand BackStageCommand { get; }

    public AsyncRelayCommand CompleteWizardCommand { get; }

    public AsyncRelayCommand CompleteAndPersonalizeCommand { get; }

    public bool IsReentry
    {
        get => _isReentry;
        set
        {
            if (SetProperty(ref _isReentry, value))
            {
                OnPropertyChanged(nameof(HeaderTitle));
                OnPropertyChanged(nameof(SkipButtonText));
                OnPropertyChanged(nameof(ChoiceTitle));
                OnPropertyChanged(nameof(BackParentLabel));
            }
        }
    }

    public bool IsAiOnlyReentry
    {
        get => _isAiOnlyReentry;
        set
        {
            if (SetProperty(ref _isAiOnlyReentry, value))
            {
                OnPropertyChanged(nameof(ShowStepper));
            }
        }
    }

    public bool ShowStepper => !IsAiOnlyReentry;

    public OnboardingWizardStage CurrentStage
    {
        get => _currentStage;
        private set
        {
            if (SetProperty(ref _currentStage, value))
            {
                OnPropertyChanged(nameof(IsAiStage));
                OnPropertyChanged(nameof(IsGameStage));
                OnPropertyChanged(nameof(IsVoiceStage));
                OnPropertyChanged(nameof(IsControlsStage));
                OnPropertyChanged(nameof(IsPersonalizeStage));
                OnPropertyChanged(nameof(LaunchSummaryText));
                NotifyStageCommands();
            }
        }
    }

    public bool IsAiStage => CurrentStage == OnboardingWizardStage.Ai;

    public bool IsGameStage => CurrentStage == OnboardingWizardStage.Game;

    public bool IsVoiceStage => CurrentStage == OnboardingWizardStage.Voice;

    public bool IsControlsStage => CurrentStage == OnboardingWizardStage.Controls;

    public bool IsPersonalizeStage => CurrentStage == OnboardingWizardStage.Personalize;

    public bool IsAiStageCompleted => _aiStageCompleted;

    public bool IsGameStageCompleted => _gameStageCompleted;

    public bool IsVoiceStageCompleted => _voiceStageCompleted;

    public bool IsControlsStageCompleted => _controlsStageCompleted;

    public bool IsPersonalizeStageCompleted => _personalizeStageCompleted;

    public bool IsWizardCompleted => _wizardCompleted;

    public bool CanPersonalizeSelectedGame => IsAiStageCompleted && !_gameStep.IsGeneralSelected;

    public string PersonalizeGameName =>
        string.IsNullOrWhiteSpace(_gameStep.SummaryLabel)
            ? "your game"
            : _gameStep.SummaryLabel.Trim();

    public string PersonalizeHeading =>
        !IsAiStageCompleted ? "AI setup skipped" :
        CanPersonalizeSelectedGame ? $"Personalize {PersonalizeGameName}" : "Ready to start";

    public string PersonalizeIntro => IsAiStageCompleted
        ? "One quick optional step before you jump into Live."
        : "Connect an AI provider now or anytime in Settings > AI & Model.";

    public string PersonalizeDescription => !IsAiStageCompleted
        ? "Connect an AI provider now or anytime in Settings > AI & Model. You can personalize your game after that."
        : CanPersonalizeSelectedGame
            ? "Answer 3 to 4 quick questions by voice or chat so Backseat matches your experience, playstyle, and build goals. It is also the fastest way to test your microphone and hear Backseat speak."
            : "General Gaming is ready for quick spoken or typed questions with no saved memory between sessions. You can add a dedicated game profile anytime for saved goals, gear tracking, and tailored coaching.";

    public string PersonalizePrimaryButtonText =>
        CanPersonalizeSelectedGame ? $"Personalize {PersonalizeGameName}" : "Start using Backseat";

    public string LaunchSummaryText
    {
        get
        {
            var parts = new List<string>(4);
            string ai = FormatAiSummary();
            if (ai.Length > 0)
            {
                parts.Add(ai);
            }

            string game = (_gameStep.SummaryLabel ?? string.Empty).Trim();
            if (game.Length > 0)
            {
                parts.Add(game);
            }

            string voice = (_voiceStep.SummaryLabel ?? string.Empty).Trim();
            if (voice.Length > 0)
            {
                parts.Add(voice);
            }

            string controls = (_controlsStep.SummaryLabel ?? string.Empty).Trim();
            if (controls.Length > 0)
            {
                parts.Add(controls);
            }

            return string.Join(" \u00B7 ", parts);
        }
    }

    public string HeaderTitle => IsReentry ? "Connect an AI provider" : "Backseat";

    public string SkipButtonText => IsReentry ? "Close" : "Skip for now";

    public string ChoiceTitle => IsReentry ? "Connect an AI provider" : "Your AI gaming companion.";

    public string BackParentLabel => "Setup";

    public bool IsCompact
    {
        get => _isCompact;
        set
        {
            if (SetProperty(ref _isCompact, value))
            {
                OnPropertyChanged(nameof(ContentMargin));
                OnPropertyChanged(nameof(HeaderSkipText));
            }
        }
    }

    public Thickness ContentMargin => IsCompact ? new Thickness(16, 20, 16, 24) : new Thickness(24, 32, 24, 32);

    public string HeaderSkipText => IsCompact && !IsReentry ? "Skip" : SkipButtonText;

    public OnboardingStep CurrentStep
    {
        get => _currentStep;
        private set
        {
            if (SetProperty(ref _currentStep, value))
            {
                OnPropertyChanged(nameof(IsChoiceStep));
                OnPropertyChanged(nameof(IsChatGptStep));
                OnPropertyChanged(nameof(IsApiKeyStep));
                OnPropertyChanged(nameof(IsLocalLlmStep));
                OnPropertyChanged(nameof(IsDetectStep));
                OnPropertyChanged(nameof(IsConnectedStep));
                OnPropertyChanged(nameof(ShowChoiceHeader));
                OnPropertyChanged(nameof(ShowSubViewHeader));
                OnPropertyChanged(nameof(CurrentStepTitle));
                OnPropertyChanged(nameof(IsAiStageCompleted));
            }
        }
    }

    public bool IsChoiceStep => CurrentStep == OnboardingStep.Choice;

    public bool IsChatGptStep => CurrentStep == OnboardingStep.ChatGpt;

    public bool IsApiKeyStep => CurrentStep == OnboardingStep.ApiKey;

    public bool IsLocalLlmStep => CurrentStep == OnboardingStep.LocalLlm;

    public bool IsDetectStep => CurrentStep == OnboardingStep.DetectExisting;

    public bool IsConnectedStep => CurrentStep == OnboardingStep.Connected;

    public bool ShowChoiceHeader => IsChoiceStep || IsConnectedStep;

    public bool ShowSubViewHeader => !ShowChoiceHeader;

    public string CurrentStepTitle => CurrentStep switch
    {
        OnboardingStep.ChatGpt => "Sign in with ChatGPT",
        OnboardingStep.ApiKey => "Use an API key",
        OnboardingStep.LocalLlm => "Use a local model",
        OnboardingStep.DetectExisting => "Detect installed assistant",
        _ => HeaderTitle,
    };

    public string QuietNotice
    {
        get => _quietNotice;
        private set
        {
            if (SetProperty(ref _quietNotice, value))
            {
                OnPropertyChanged(nameof(HasQuietNotice));
            }
        }
    }

    public bool HasQuietNotice => !string.IsNullOrWhiteSpace(QuietNotice);

    public string BackgroundStatusText
    {
        get => _backgroundStatusText;
        set
        {
            if (SetProperty(ref _backgroundStatusText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasBackgroundStatus));
            }
        }
    }

    public bool HasBackgroundStatus => !string.IsNullOrWhiteSpace(BackgroundStatusText);

    // Path 1 properties
    public ChatGptSetupPhase ChatGptPhase
    {
        get => _chatGptPhase;
        private set
        {
            if (SetProperty(ref _chatGptPhase, value))
            {
                OnPropertyChanged(nameof(IsChatGptIdle));
                OnPropertyChanged(nameof(IsChatGptDownloading));
                OnPropertyChanged(nameof(IsChatGptBrowserWaiting));
                OnPropertyChanged(nameof(IsChatGptDeviceCode));
                OnPropertyChanged(nameof(IsChatGptError));
                OnPropertyChanged(nameof(IsChatGptBusy));
                OnPropertyChanged(nameof(IsDownloadCompleteStep));
                StartChatGptSetupCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsChatGptIdle => ChatGptPhase == ChatGptSetupPhase.Idle;

    public bool IsChatGptDownloading => ChatGptPhase == ChatGptSetupPhase.Downloading;

    public bool IsChatGptBrowserWaiting => ChatGptPhase == ChatGptSetupPhase.BrowserWaiting;

    public bool IsChatGptDeviceCode => ChatGptPhase == ChatGptSetupPhase.DeviceCode;

    public bool IsChatGptError => ChatGptPhase == ChatGptSetupPhase.Error;

    public bool IsChatGptBusy => ChatGptPhase is ChatGptSetupPhase.Downloading
        or ChatGptSetupPhase.BrowserWaiting
        or ChatGptSetupPhase.DeviceCode;

    public bool IsDownloadCompleteStep => IsCodexInstalled && !IsChatGptDownloading;

    public bool IsCodexInstalled
    {
        get => _isCodexInstalled;
        private set
        {
            if (SetProperty(ref _isCodexInstalled, value))
            {
                OnPropertyChanged(nameof(ChatGptPrimaryButtonText));
                OnPropertyChanged(nameof(ChatGptChoiceSubtitle));
                OnPropertyChanged(nameof(IsDownloadCompleteStep));
                OnPropertyChanged(nameof(ChatGptStatusSubtitle));
            }
        }
    }

    public bool IsCodexSignedIn
    {
        get => _isCodexSignedIn;
        private set
        {
            if (SetProperty(ref _isCodexSignedIn, value))
            {
                OnPropertyChanged(nameof(ChatGptPrimaryButtonText));
                OnPropertyChanged(nameof(ChatGptChoiceSubtitle));
                OnPropertyChanged(nameof(ChatGptStatusSubtitle));
            }
        }
    }

    public string CodexInstalledVersion
    {
        get => _codexInstalledVersion;
        private set
        {
            if (SetProperty(ref _codexInstalledVersion, value))
            {
                OnPropertyChanged(nameof(ChatGptStatusSubtitle));
            }
        }
    }

    public string ChatGptPrimaryButtonText => IsCodexInstalled
        ? (IsCodexSignedIn ? "Continue with ChatGPT" : "Sign in with ChatGPT")
        : "Download & Sign in with ChatGPT";

    public string ChatGptChoiceSubtitle => IsCodexInstalled
        ? (IsCodexSignedIn
            ? "You're already signed in with your ChatGPT Plus, Pro, Team, or Enterprise plan."
            : "Ready to sign in with your ChatGPT Plus, Pro, Team, or Enterprise plan.")
        : "Uses your ChatGPT Plus, Pro, Team, or Enterprise plan. Automatic one-time setup (~133 MB).";

    public string ChatGptStatusSubtitle => IsCodexInstalled
        ? (IsCodexSignedIn
            ? "You're already signed in with ChatGPT on this PC."
            : (string.IsNullOrWhiteSpace(CodexInstalledVersion)
                ? "The ChatGPT helper is already installed on this PC."
                : $"The ChatGPT helper ({CodexInstalledVersion}) is already installed on this PC."))
        : "One-time download of OpenAI's official Codex app (~133 MB, verified with SHA-256).";

    public double DownloadProgressPercent
    {
        get => _downloadProgressPercent;
        private set
        {
            if (SetProperty(ref _downloadProgressPercent, Math.Clamp(value, 0, 100)))
            {
                OnPropertyChanged(nameof(DownloadPercentText));
            }
        }
    }

    public string DownloadPercentText => DownloadIsIndeterminate
        ? string.Empty
        : $"{Math.Round(DownloadProgressPercent):0}%";

    public string DownloadPhaseLabel
    {
        get => _downloadPhaseLabel;
        private set => SetProperty(ref _downloadPhaseLabel, value);
    }

    public string DownloadDetailText
    {
        get => _downloadDetailText;
        private set => SetProperty(ref _downloadDetailText, value);
    }

    public bool DownloadIsIndeterminate
    {
        get => _downloadIsIndeterminate;
        private set
        {
            if (SetProperty(ref _downloadIsIndeterminate, value))
            {
                OnPropertyChanged(nameof(DownloadPercentText));
            }
        }
    }

    public string DeviceVerificationUrl
    {
        get => _deviceVerificationUrl;
        private set
        {
            if (SetProperty(ref _deviceVerificationUrl, value))
            {
                OnPropertyChanged(nameof(HasDeviceVerificationUrl));
                OpenDeviceVerificationUrlCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasDeviceVerificationUrl => !string.IsNullOrWhiteSpace(DeviceVerificationUrl);

    public string DeviceCode
    {
        get => _deviceCode;
        private set
        {
            if (SetProperty(ref _deviceCode, value))
            {
                OnPropertyChanged(nameof(HasDeviceCode));
                CopyDeviceCodeCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasDeviceCode => !string.IsNullOrWhiteSpace(DeviceCode);

    public string DeviceCodeStatusText
    {
        get => _deviceCodeStatusText;
        private set => SetProperty(ref _deviceCodeStatusText, value);
    }

    public bool DeviceCodeCopied
    {
        get => _deviceCodeCopied;
        private set
        {
            if (SetProperty(ref _deviceCodeCopied, value))
            {
                OnPropertyChanged(nameof(CopyDeviceCodeButtonText));
            }
        }
    }

    public string CopyDeviceCodeButtonText => DeviceCodeCopied ? "Copied" : "Copy code";

    public string ChatGptErrorTitle
    {
        get => _chatGptErrorTitle;
        private set => SetProperty(ref _chatGptErrorTitle, value);
    }

    public string ChatGptErrorMessage
    {
        get => _chatGptErrorMessage;
        private set => SetProperty(ref _chatGptErrorMessage, value);
    }

    public string ChatGptErrorHint
    {
        get => _chatGptErrorHint;
        private set
        {
            if (SetProperty(ref _chatGptErrorHint, value))
            {
                OnPropertyChanged(nameof(HasChatGptErrorHint));
            }
        }
    }

    public bool HasChatGptErrorHint => !string.IsNullOrWhiteSpace(ChatGptErrorHint);

    public string ChatGptErrorCode
    {
        get => _chatGptErrorCode;
        private set
        {
            if (SetProperty(ref _chatGptErrorCode, value))
            {
                OnPropertyChanged(nameof(ShowSwitchToGeminiRecovery));
                OnPropertyChanged(nameof(ShowDeviceCodeRecovery));
                OnPropertyChanged(nameof(ShowVcRedistRecovery));
            }
        }
    }

    public bool ShowSwitchToGeminiRecovery => string.Equals(ChatGptErrorCode, CodexRuntimeErrorCodes.PlanIneligible, StringComparison.OrdinalIgnoreCase)
        || string.Equals(ChatGptErrorCode, CodexRuntimeErrorCodes.WorkspaceAdminDisabled, StringComparison.OrdinalIgnoreCase)
        || string.Equals(ChatGptErrorCode, CodexRuntimeErrorCodes.LowDiskSpace, StringComparison.OrdinalIgnoreCase)
        || string.Equals(ChatGptErrorCode, CodexRuntimeErrorCodes.AntivirusBlocked, StringComparison.OrdinalIgnoreCase);

    public bool ShowDeviceCodeRecovery => string.Equals(ChatGptErrorCode, CodexRuntimeErrorCodes.CallbackBlocked, StringComparison.OrdinalIgnoreCase)
        || string.Equals(ChatGptErrorCode, CodexRuntimeErrorCodes.Timeout, StringComparison.OrdinalIgnoreCase);

    public bool ShowVcRedistRecovery => string.Equals(ChatGptErrorCode, CodexRuntimeErrorCodes.MissingRuntimeDll, StringComparison.OrdinalIgnoreCase);

    // Path 2 properties
    public ApiKeyProviderOption SelectedApiProvider
    {
        get => _selectedApiProvider;
        set
        {
            if (value is not null && SetProperty(ref _selectedApiProvider, value))
            {
                CancelActiveOperationInternal(setNotice: false);
                ClearApiKeyRequested?.Invoke(this, EventArgs.Empty);
                ApiKeyErrorMessage = string.Empty;
                ApiKeyErrorHint = string.Empty;
                ApiKeyStatusMessage = string.Empty;
                OnPropertyChanged(nameof(SelectedApiProviderPrivacyNote));
                OnPropertyChanged(nameof(HasApiProviderPrivacyNote));
                OnPropertyChanged(nameof(SelectedApiProviderKeyLabel));
                OnPropertyChanged(nameof(SelectedApiProviderKeyUrl));
                OnPropertyChanged(nameof(ApiKeyStorageHint));
            }
        }
    }

    public string? SelectedApiProviderPrivacyNote => SelectedApiProvider.PrivacyNote;

    public bool HasApiProviderPrivacyNote => !string.IsNullOrWhiteSpace(SelectedApiProvider.PrivacyNote);

    public string PrivacySetupNoteText => SetupPrivacyNoteText;

    public string PrivacyLiveNoteText => LivePrivacyNoteText;

    public string SelectedApiProviderKeyLabel => SelectedApiProvider.GetKeyLabel;

    public string SelectedApiProviderKeyUrl => SelectedApiProvider.GetKeyUrl;

    public string ApiKeyStorageHint => _secretStore is { StoreDescription.Length: > 0 }
        ? $"Stored securely in {_secretStore.StoreDescription}. Never written to settings files or logs."
        : "Stored securely in Windows Credential Manager. Never written to settings files or logs.";

    public bool IsTestingApiKey
    {
        get => _isTestingApiKey;
        private set
        {
            if (SetProperty(ref _isTestingApiKey, value))
            {
                OnPropertyChanged(nameof(TestApiKeyButtonText));
                OnPropertyChanged(nameof(CanTestApiKey));
            }
        }
    }

    public bool CanTestApiKey => !IsTestingApiKey;

    public string TestApiKeyButtonText => IsTestingApiKey ? "Testing..." : "Test & Connect";

    public string ApiKeyErrorMessage
    {
        get => _apiKeyErrorMessage;
        private set
        {
            if (SetProperty(ref _apiKeyErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasApiKeyError));
            }
        }
    }

    public bool HasApiKeyError => !string.IsNullOrWhiteSpace(ApiKeyErrorMessage);

    public string ApiKeyErrorHint
    {
        get => _apiKeyErrorHint;
        private set
        {
            if (SetProperty(ref _apiKeyErrorHint, value))
            {
                OnPropertyChanged(nameof(HasApiKeyErrorHint));
            }
        }
    }

    public bool HasApiKeyErrorHint => !string.IsNullOrWhiteSpace(ApiKeyErrorHint);

    public string ApiKeyStatusMessage
    {
        get => _apiKeyStatusMessage;
        private set
        {
            if (SetProperty(ref _apiKeyStatusMessage, value))
            {
                OnPropertyChanged(nameof(HasApiKeyStatus));
            }
        }
    }

    public bool HasApiKeyStatus => !string.IsNullOrWhiteSpace(ApiKeyStatusMessage);

    // Local LLM path properties
    public IReadOnlyList<LocalServerPresetOption> LocalServerPresets => LlmModelCatalog.LocalServerPresets;

    public string SelectedLocalPreset
    {
        get => _selectedLocalPreset;
        set
        {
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

            SetSelectedLocalPreset(preset.Key);
            LocalBaseUrl = preset.BaseUrl;
        }
    }

    public string LocalBaseUrl
    {
        get => _localBaseUrl;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_localBaseUrl, next, StringComparison.Ordinal))
            {
                return;
            }

            _localBaseUrl = next;
            OnPropertyChanged();
            SyncLocalPresetFromBaseUrl(next);
            ValidateLocalBaseUrl(next);
            LocalErrorMessage = string.Empty;
            LocalErrorHint = string.Empty;
        }
    }

    public string LocalBaseUrlError
    {
        get => _localBaseUrlError;
        private set
        {
            if (SetProperty(ref _localBaseUrlError, value))
            {
                OnPropertyChanged(nameof(HasLocalBaseUrlError));
            }
        }
    }

    public bool HasLocalBaseUrlError => !string.IsNullOrWhiteSpace(LocalBaseUrlError);

    public bool IsTestingLocalServer
    {
        get => _isTestingLocalServer;
        private set
        {
            if (SetProperty(ref _isTestingLocalServer, value))
            {
                OnPropertyChanged(nameof(CanTestLocalServer));
                OnPropertyChanged(nameof(LocalTestButtonText));
            }
        }
    }

    public bool CanTestLocalServer => !IsTestingLocalServer;

    public string LocalTestButtonText => IsTestingLocalServer ? "Testing..." : "Test & Connect";

    public string LocalStatusMessage
    {
        get => _localStatusMessage;
        private set
        {
            if (SetProperty(ref _localStatusMessage, value))
            {
                OnPropertyChanged(nameof(HasLocalStatus));
            }
        }
    }

    public bool HasLocalStatus => !string.IsNullOrWhiteSpace(LocalStatusMessage);

    public string LocalErrorMessage
    {
        get => _localErrorMessage;
        private set
        {
            if (SetProperty(ref _localErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasLocalError));
            }
        }
    }

    public bool HasLocalError => !string.IsNullOrWhiteSpace(LocalErrorMessage);

    public string LocalErrorHint
    {
        get => _localErrorHint;
        private set
        {
            if (SetProperty(ref _localErrorHint, value))
            {
                OnPropertyChanged(nameof(HasLocalErrorHint));
            }
        }
    }

    public bool HasLocalErrorHint => !string.IsNullOrWhiteSpace(LocalErrorHint);

    public string SelectedLocalBaseUrl => _selectedLocalBaseUrl;

    private void SetSelectedLocalPreset(string key)
    {
        if (string.Equals(_selectedLocalPreset, key, StringComparison.Ordinal))
        {
            return;
        }

        _selectedLocalPreset = key;
        OnPropertyChanged(nameof(SelectedLocalPreset));
    }

    private void SyncLocalPresetFromBaseUrl(string? apiBaseUrl)
    {
        SetSelectedLocalPreset(LlmModelCatalog.ResolveLocalServerPresetKey(apiBaseUrl));
    }

    private void ValidateLocalBaseUrl(string? raw)
    {
        try
        {
            _ = ConfigValidator.ValidateLocalApiBaseUrlValue(raw);
            LocalBaseUrlError = string.Empty;
        }
        catch (ConfigValidationException)
        {
            LocalBaseUrlError = FriendlyLocalBaseUrlMessage;
        }
    }

    // Path 3 properties
    public bool IsDetectingClis
    {
        get => _isDetectingClis;
        private set
        {
            if (SetProperty(ref _isDetectingClis, value))
            {
                OnPropertyChanged(nameof(DetectButtonText));
                DetectAssistantsCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string DetectButtonText => IsDetectingClis ? "Checking..." : "Detect installed assistants";

    public bool DetectButtonIsSecondary => HasDetectedProviders;

    public bool HasSearchedClis
    {
        get => _hasSearchedClis;
        private set
        {
            if (SetProperty(ref _hasSearchedClis, value))
            {
                OnPropertyChanged(nameof(ShowNoClisFoundState));
            }
        }
    }

    public bool HasDetectedProviders => DetectedProviders.Count > 0;

    private void OnDetectedProvidersCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        OnPropertyChanged(nameof(HasDetectedProviders));
        OnPropertyChanged(nameof(ShowNoClisFoundState));
        OnPropertyChanged(nameof(DetectButtonIsSecondary));
    }

    public bool ShowNoClisFoundState => HasSearchedClis && !IsDetectingClis && DetectedProviders.Count == 0 && !HasDetectError;

    public string DetectErrorMessage
    {
        get => _detectErrorMessage;
        private set
        {
            if (SetProperty(ref _detectErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasDetectError));
                OnPropertyChanged(nameof(ShowNoClisFoundState));
            }
        }
    }

    public bool HasDetectError => !string.IsNullOrWhiteSpace(DetectErrorMessage);

    // Connected properties
    public string SelectedProviderKey
    {
        get => _selectedProviderKey;
        private set => SetProperty(ref _selectedProviderKey, value);
    }

    public string? SelectedModel
    {
        get => _selectedModel;
        private set => SetProperty(ref _selectedModel, value);
    }

    public string ConnectedTitle
    {
        get => _connectedTitle;
        private set => SetProperty(ref _connectedTitle, value);
    }

    public string ConnectedSummary
    {
        get => _connectedSummary;
        private set => SetProperty(ref _connectedSummary, value);
    }

    public string ConnectedDetail
    {
        get => _connectedDetail;
        private set
        {
            if (SetProperty(ref _connectedDetail, value))
            {
                OnPropertyChanged(nameof(HasConnectedDetail));
            }
        }
    }

    public bool HasConnectedDetail => !string.IsNullOrWhiteSpace(ConnectedDetail);

    public async Task RefreshCodexStatusAsync(CancellationToken ct = default)
    {
        if (_codexRuntime is null || _disposed)
        {
            return;
        }

        ActiveOperation operation;
        try
        {
            operation = BeginActiveOperation(cancelsCodexDownload: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Onboarding Codex status check could not start: {ex.Message}");
            return;
        }

        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, operation.Token);
            CodexRuntimeStatus status = await _codexRuntime.GetStatusAsync(linkedCts.Token).ConfigureAwait(true);
            if (linkedCts.IsCancellationRequested || !IsCurrentOperation(operation))
            {
                return;
            }

            ApplyCodexStatus(status);
        }
        catch (OperationCanceledException)
        {
            if (!ct.IsCancellationRequested && IsCurrentOperation(operation))
            {
                Trace.TraceWarning("Onboarding Codex status check was cancelled unexpectedly.");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!IsCurrentOperation(operation))
            {
                return;
            }

            Trace.TraceWarning($"Onboarding Codex status check failed: {ex.Message}");
        }
        finally
        {
            ReleaseActiveOperation(operation);
        }
    }

    private void ApplyCodexStatus(CodexRuntimeStatus status)
    {
        IsCodexInstalled = status.IsInstalled;
        CodexInstalledVersion = CodexReleaseVersion.Normalize(status.InstalledTag) ?? string.Empty;
        IsCodexSignedIn = status.IsInstalled && status.AuthState == CodexAuthState.SignedIn;
    }

    public void OpenChatGptPath()
    {
        CancelActiveOperationInternal(setNotice: false);
        QuietNotice = string.Empty;
        ClearChatGptError();
        ChatGptPhase = ChatGptSetupPhase.Idle;
        CurrentStep = OnboardingStep.ChatGpt;
        _ = RefreshCodexStatusAsync();
    }

    public void OpenApiKeyPath(string? providerKey = null)
    {
        CancelActiveOperationInternal(setNotice: false);
        QuietNotice = string.Empty;
        ApiKeyErrorMessage = string.Empty;
        ApiKeyErrorHint = string.Empty;
        ApiKeyStatusMessage = string.Empty;
        ClearApiKeyRequested?.Invoke(this, EventArgs.Empty);

        if (!string.IsNullOrWhiteSpace(providerKey))
        {
            ApiKeyProviderOption? match = ApiKeyProviders.FirstOrDefault(
                p => string.Equals(p.Key, providerKey.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                SelectedApiProvider = match;
            }
        }

        CurrentStep = OnboardingStep.ApiKey;
    }

    public void OpenLocalLlmPath()
    {
        CancelActiveOperationInternal(setNotice: false);
        QuietNotice = string.Empty;
        ClearLocalErrors();
        LocalStatusMessage = string.Empty;
        ValidateLocalBaseUrl(LocalBaseUrl);
        CurrentStep = OnboardingStep.LocalLlm;
    }

    public void OpenDetectPath()
    {
        CancelActiveOperationInternal(setNotice: false);
        QuietNotice = string.Empty;
        ClearDetectResults();
        CurrentStep = OnboardingStep.DetectExisting;
    }

    public void ReturnToChoice()
    {
        bool hadActive = _activeOperationCts is not null;
        CancelActiveOperationInternal(setNotice: false);
        ClearChatGptError();
        ApiKeyErrorMessage = string.Empty;
        ApiKeyErrorHint = string.Empty;
        ApiKeyStatusMessage = string.Empty;
        ClearLocalErrors();
        LocalStatusMessage = string.Empty;
        ClearDetectResults();
        ChatGptPhase = ChatGptSetupPhase.Idle;
        QuietNotice = hadActive ? "Setup cancelled. Nothing was changed." : string.Empty;
        CurrentStep = OnboardingStep.Choice;
    }

    public bool HandleEscape()
    {
        if (IsAiStage)
        {
            if (CurrentStep != OnboardingStep.Choice)
            {
                ReturnToChoice();
                return true;
            }

            SkipWizard();
            return true;
        }

        BackStage();
        return true;
    }

    public void Skip()
    {
        SkipWizard();
    }

    public void SkipWizard()
    {
        CancelActiveOperationInternal(setNotice: false);
        _voiceStep.StopActiveTests();
        ClearApiKeyRequested?.Invoke(this, EventArgs.Empty);
        OnboardingSkipped?.Invoke(this, EventArgs.Empty);
    }

    public Task SkipWizardAsync()
    {
        SkipWizard();
        return Task.CompletedTask;
    }

    public void Finish()
    {
        CancelActiveOperationInternal(setNotice: false);
        _voiceStep.StopActiveTests();
        ClearApiKeyRequested?.Invoke(this, EventArgs.Empty);
        OnboardingFinished?.Invoke(this, EventArgs.Empty);
    }

    public bool CanNavigateToStage(OnboardingWizardStage stage)
    {
        if (_disposed)
        {
            return false;
        }

        if (stage == OnboardingWizardStage.Ai || stage == CurrentStage)
        {
            return true;
        }

        if ((int)stage <= (int)_furthestStage)
        {
            return true;
        }

        if (IsStageCompleted(stage))
        {
            return true;
        }

        return IsAiStageCompleted || _furthestStage > OnboardingWizardStage.Ai;
    }

    public bool IsStageCompleted(OnboardingWizardStage stage) => stage switch
    {
        OnboardingWizardStage.Ai => IsAiStageCompleted,
        OnboardingWizardStage.Game => IsGameStageCompleted,
        OnboardingWizardStage.Voice => IsVoiceStageCompleted,
        OnboardingWizardStage.Controls => IsControlsStageCompleted,
        OnboardingWizardStage.Personalize => IsPersonalizeStageCompleted,
        _ => false,
    };

    public void GoToStage(OnboardingWizardStage stage)
    {
        if (_disposed || !CanNavigateToStage(stage) || stage == CurrentStage)
        {
            return;
        }

        if (CurrentStage == OnboardingWizardStage.Voice)
        {
            _voiceStep.StopActiveTests();
        }

        if (stage == OnboardingWizardStage.Voice)
        {
            _voiceStep.RefreshEngineStatuses();
        }

        AdvanceToStageCore(stage);
    }

    public async Task ContinueFromAiAsync()
    {
        if (_disposed || !IsAiStage)
        {
            return;
        }

        CancelActiveOperationInternal(setNotice: false);
        if (IsAiOnlyReentry)
        {
            Finish();
            return;
        }

        AdvanceToStageCore(OnboardingWizardStage.Game);
        await Task.CompletedTask.ConfigureAwait(true);
    }

    public async Task ContinueFromGameAsync()
    {
        if (_disposed || !IsGameStage)
        {
            return;
        }

        bool applied;
        try
        {
            applied = await _gameStep.ApplyAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!applied)
        {
            return;
        }

        _controlsStep.UpdateAutoStageHint(_gameStep.AutoStageCopiedItems);
        _gameStageCompleted = true;
        RefreshStageState();
        AdvanceToStageCore(OnboardingWizardStage.Voice);
        await RefreshVoiceStageAsync().ConfigureAwait(true);
    }

    public void SkipGameStep()
    {
        if (_disposed || !IsGameStage)
        {
            return;
        }

        _gameStageCompleted = true;
        RefreshStageState();
        AdvanceToStageCore(OnboardingWizardStage.Voice);
        _voiceStep.RefreshEngineStatuses();
        _ = RefreshVoiceStageAsync();
    }

    public Task SkipGameStepAsync()
    {
        SkipGameStep();
        return Task.CompletedTask;
    }

    public async Task ContinueFromVoiceAsync()
    {
        if (_disposed || !IsVoiceStage)
        {
            return;
        }

        _voiceStep.StopActiveTests();
        bool applied;
        try
        {
            applied = await _voiceStep.ApplyAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!applied)
        {
            return;
        }

        _controlsStep.UpdateAutoStageHint(_gameStep.AutoStageCopiedItems);
        _voiceStageCompleted = true;
        RefreshStageState();
        AdvanceToStageCore(OnboardingWizardStage.Controls);
        OnPropertyChanged(nameof(LaunchSummaryText));
    }

    public void SkipVoiceStep()
    {
        if (_disposed || !IsVoiceStage)
        {
            return;
        }

        _voiceStep.StopActiveTests();
        _voiceStageCompleted = true;
        RefreshStageState();
        AdvanceToStageCore(OnboardingWizardStage.Controls);
    }

    public Task SkipVoiceStepAsync()
    {
        SkipVoiceStep();
        return Task.CompletedTask;
    }

    public async Task ContinueFromControlsAsync()
    {
        if (_disposed || !IsControlsStage)
        {
            return;
        }

        _voiceStep.StopActiveTests();
        bool applied;
        try
        {
            applied = await _controlsStep.ApplyAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!applied)
        {
            return;
        }

        _controlsStageCompleted = true;
        RefreshStageState();
        AdvanceToStageCore(OnboardingWizardStage.Personalize);
    }

    public void SkipControlsStep()
    {
        if (_disposed || !IsControlsStage)
        {
            return;
        }

        _voiceStep.StopActiveTests();
        _controlsStageCompleted = true;
        RefreshStageState();
        AdvanceToStageCore(OnboardingWizardStage.Personalize);
    }

    public Task SkipControlsStepAsync()
    {
        SkipControlsStep();
        return Task.CompletedTask;
    }

    public void BackStage()
    {
        if (_disposed)
        {
            return;
        }

        switch (CurrentStage)
        {
            case OnboardingWizardStage.Personalize:
                AdvanceToStageCore(OnboardingWizardStage.Controls);
                break;

            case OnboardingWizardStage.Controls:
                AdvanceToStageCore(OnboardingWizardStage.Voice);
                _voiceStep.RefreshEngineStatuses();
                break;

            case OnboardingWizardStage.Voice:
                _voiceStep.StopActiveTests();
                AdvanceToStageCore(OnboardingWizardStage.Game);
                break;

            case OnboardingWizardStage.Game:
                AdvanceToStageCore(OnboardingWizardStage.Ai);
                break;

            case OnboardingWizardStage.Ai:
                if (CurrentStep != OnboardingStep.Choice)
                {
                    ReturnToChoice();
                }
                else
                {
                    CancelActiveOperationInternal(setNotice: false);
                }

                break;
        }
    }

    public Task BackStageAsync()
    {
        BackStage();
        return Task.CompletedTask;
    }

    public Task CompleteWizardAsync()
    {
        if (_disposed || _wizardCompleted || !IsPersonalizeStage)
        {
            return Task.CompletedTask;
        }

        FinishFullWizard(startPersonalize: false);
        return Task.CompletedTask;
    }

    public Task CompleteAndPersonalizeAsync()
    {
        if (_disposed || _wizardCompleted || !IsPersonalizeStage)
        {
            return Task.CompletedTask;
        }

        FinishFullWizard(startPersonalize: CanPersonalizeSelectedGame);
        return Task.CompletedTask;
    }

    private void FinishFullWizard(bool startPersonalize)
    {
        CancelActiveOperationInternal(setNotice: false);
        _voiceStep.StopActiveTests();
        _personalizeStageCompleted = true;
        _wizardCompleted = true;
        RefreshStageState();
        OnPropertyChanged(nameof(LaunchSummaryText));
        if (startPersonalize && _onCompleteAndPersonalize is not null)
        {
            _onCompleteAndPersonalize();
        }
        else
        {
            _onFullWizardCompleted?.Invoke();
        }

        ClearApiKeyRequested?.Invoke(this, EventArgs.Empty);
        OnboardingFinished?.Invoke(this, EventArgs.Empty);
    }

    public void PrepareForFullReentry(
        AppConfig config,
        bool aiAlreadyConnected,
        string? providerLabel,
        string? modelLabel)
    {
        ArgumentNullException.ThrowIfNull(config);
        CancelActiveOperationInternal(setNotice: false);
        _voiceStep.StopActiveTests();
        ClearChatGptError();
        ApiKeyErrorMessage = string.Empty;
        ApiKeyErrorHint = string.Empty;
        ApiKeyStatusMessage = string.Empty;
        ClearLocalErrors();
        LocalStatusMessage = string.Empty;
        ClearDetectResults();
        DeviceVerificationUrl = string.Empty;
        DeviceCode = string.Empty;
        DeviceCodeCopied = false;
        ChatGptPhase = ChatGptSetupPhase.Idle;
        QuietNotice = string.Empty;
        _isAiOnlyReentry = false;
        IsReentry = true;
        _aiStageCompleted = aiAlreadyConnected;
        _gameStageCompleted = false;
        _voiceStageCompleted = false;
        _controlsStageCompleted = false;
        _personalizeStageCompleted = false;
        _wizardCompleted = false;
        _aiProviderLabel = aiAlreadyConnected
            ? FormatAiProviderLabel(providerLabel, config)
            : string.Empty;
        _aiModelLabel = aiAlreadyConnected
            ? (modelLabel ?? config.Llm?.Model ?? string.Empty).Trim()
            : string.Empty;
        CurrentStep = OnboardingStep.Choice;
        _furthestStage = OnboardingWizardStage.Ai;
        CurrentStage = OnboardingWizardStage.Ai;
        _gameStep.LoadFromConfig(config);
        _voiceStep.LoadFromConfig(config);
        _controlsStep.LoadFromConfig(config);
        _controlsStep.UpdateAutoStageHint(_gameStep.AutoStageCopiedItems);
        RefreshStageState();
    }

    public void PrepareForAiOnlyReentry()
    {
        CancelActiveOperationInternal(setNotice: false);
        _voiceStep.StopActiveTests();
        _isAiOnlyReentry = true;
        IsReentry = true;
        _aiStageCompleted = false;
        _gameStageCompleted = false;
        _voiceStageCompleted = false;
        _controlsStageCompleted = false;
        _personalizeStageCompleted = false;
        _wizardCompleted = false;
        ReturnToChoice();
        _furthestStage = OnboardingWizardStage.Ai;
        CurrentStage = OnboardingWizardStage.Ai;
        RefreshStageState();
    }

    public void CancelActiveOperation()
    {
        CancelActiveOperationInternal(setNotice: true);
    }

    public async Task StartChatGptSetupAsync()
    {
        if (_codexRuntime is null)
        {
            CancelActiveOperationInternal(setNotice: false);
            ShowChatGptError(
                CodexRuntimeErrorCodes.NotInstalled,
                "ChatGPT setup isn't available yet",
                "Try using a free Gemini API key instead, or skip for now and pick an AI provider in Settings.");
            return;
        }

        if (IsCodexInstalled && IsCodexSignedIn)
        {
            CancelActiveOperationInternal(setNotice: false);
            ClearChatGptError();
            QuietNotice = string.Empty;
            DeviceVerificationUrl = string.Empty;
            DeviceCode = string.Empty;
            DeviceCodeCopied = false;
            CompleteChatGptConnection();
            return;
        }

        ActiveOperation operation = BeginActiveOperation(cancelsCodexDownload: true);
        CancellationToken ct = operation.Token;
        ClearChatGptError();
        QuietNotice = string.Empty;
        DeviceVerificationUrl = string.Empty;
        DeviceCode = string.Empty;
        DeviceCodeCopied = false;

        try
        {
            if (!IsCodexInstalled)
            {
                CodexRuntimeStatus status = await _codexRuntime.GetStatusAsync(ct).ConfigureAwait(true);
                if (!IsCurrentOperation(operation))
                {
                    return;
                }

                ApplyCodexStatus(status);
            }

            if (IsCodexInstalled && IsCodexSignedIn)
            {
                CompleteChatGptConnection();
                return;
            }

            if (!IsCodexInstalled)
            {
                ChatGptPhase = ChatGptSetupPhase.Downloading;
                DownloadProgressPercent = 0;
                DownloadIsIndeterminate = false;
                DownloadPhaseLabel = "Downloading ChatGPT helper...";
                DownloadDetailText = "0 MB of 133 MB";

                var progress = new Progress<CodexDownloadProgress>(
                    progressItem => ApplyDownloadProgress(operation, progressItem));
                CodexRuntimeStatus installed = await _codexRuntime.InstallOrUpdateAsync(progress, ct).ConfigureAwait(true);
                if (!IsCurrentOperation(operation))
                {
                    return;
                }

                if (!installed.IsInstalled)
                {
                    ApplyChatGptError(
                        installed.ErrorCode ?? CodexRuntimeErrorCodes.DownloadFailed,
                        installed.AuthSummary,
                        installed.FriendlyHint);
                    return;
                }

                ApplyCodexStatus(installed);
                DownloadProgressPercent = 100;
                DownloadIsIndeterminate = false;
                DownloadPhaseLabel = "ChatGPT helper ready";
            }

            if (IsCodexInstalled && IsCodexSignedIn)
            {
                CompleteChatGptConnection();
                return;
            }

            ct.ThrowIfCancellationRequested();
            if (!IsCurrentOperation(operation))
            {
                return;
            }

            ChatGptPhase = ChatGptSetupPhase.BrowserWaiting;
            CodexLoginResult loginResult = await _codexRuntime.StartBrowserLoginAsync(ct).ConfigureAwait(true);
            if (!IsCurrentOperation(operation))
            {
                return;
            }

            HandleCodexLoginResult(loginResult);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentOperation(operation))
            {
                HandleChatGptCancelled();
            }
        }
        catch (Exception ex)
        {
            if (!IsCurrentOperation(operation))
            {
                return;
            }

            string safe = SecretRedactor.Shared.Redact(ex.Message);
            ApplyChatGptError(
                CodexRuntimeErrorCodes.LoginFailed,
                "Couldn't finish ChatGPT setup right now.",
                string.IsNullOrWhiteSpace(safe) ? "Try again, or use a free Gemini API key instead." : safe);
        }
        finally
        {
            if (IsCurrentOperation(operation) && ct.IsCancellationRequested)
            {
                ResetTransientOperationState();
            }

            ReleaseActiveOperation(operation);
        }
    }

    public async Task StartDeviceCodeLoginAsync()
    {
        if (_codexRuntime is null)
        {
            CancelActiveOperationInternal(setNotice: false);
            ShowChatGptError(
                CodexRuntimeErrorCodes.NotInstalled,
                "ChatGPT setup isn't available yet",
                "Try using a free Gemini API key instead.");
            return;
        }

        ActiveOperation operation = BeginActiveOperation(cancelsCodexDownload: true);
        CancellationToken ct = operation.Token;
        ClearChatGptError();
        QuietNotice = string.Empty;
        DeviceVerificationUrl = string.Empty;
        DeviceCode = string.Empty;
        DeviceCodeCopied = false;
        DeviceCodeStatusText = "Requesting a one-time sign-in code...";
        ChatGptPhase = ChatGptSetupPhase.DeviceCode;

        try
        {
            CodexLoginResult loginResult = await _codexRuntime
                .StartDeviceAuthLoginAsync(
                    line =>
                    {
                        if (IsCurrentOperation(operation))
                        {
                            OnDeviceCodeLine(operation, line);
                        }
                    },
                    ct)
                .ConfigureAwait(true);
            if (!IsCurrentOperation(operation))
            {
                return;
            }

            HandleCodexLoginResult(loginResult);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentOperation(operation))
            {
                HandleChatGptCancelled();
            }
        }
        catch (Exception ex)
        {
            if (!IsCurrentOperation(operation))
            {
                return;
            }

            string safe = SecretRedactor.Shared.Redact(ex.Message);
            ApplyChatGptError(
                CodexRuntimeErrorCodes.LoginFailed,
                "Couldn't start one-time code sign-in.",
                string.IsNullOrWhiteSpace(safe) ? "Try again, or switch to a free Gemini API key." : safe);
        }
        finally
        {
            if (IsCurrentOperation(operation) && ct.IsCancellationRequested)
            {
                ResetTransientOperationState();
            }

            ReleaseActiveOperation(operation);
        }
    }

    public async Task<bool> TestAndConnectApiKeyAsync(string? rawApiKey)
    {
        if (_disposed)
        {
            return false;
        }

        ApiKeyErrorMessage = string.Empty;
        ApiKeyErrorHint = string.Empty;
        ApiKeyStatusMessage = string.Empty;

        string trimmedKey = (rawApiKey ?? string.Empty).Trim();
        if (trimmedKey.Length == 0)
        {
            ApiKeyErrorMessage = "Paste your API key first, then click Test & Connect.";
            return false;
        }

        if (_testApiKeyAsync is null)
        {
            ApiKeyErrorMessage = "API key verification isn't available in this preview yet.";
            ApiKeyErrorHint = "Use Sign in with ChatGPT, detect an existing assistant, or skip for now.";
            return false;
        }

        ApiKeyProviderOption provider = SelectedApiProvider;
        ActiveOperation operation = BeginActiveOperation(cancelsCodexDownload: false);
        CancellationToken ct = operation.Token;
        IsTestingApiKey = true;
        ApiKeyStatusMessage = $"Checking your key with {provider.ShortName}...";

        try
        {
            OnboardingApiKeyTestResult result = await _testApiKeyAsync(provider.Key, trimmedKey, ct)
                .ConfigureAwait(true);

            if (!IsCurrentOperation(operation))
            {
                return false;
            }

            if (!result.Ok)
            {
                ApiKeyStatusMessage = string.Empty;
                ApiKeyErrorMessage = ScrubKeyText(result.Message, trimmedKey, $"That {provider.ShortName} key wasn't accepted.");
                ApiKeyErrorHint = ScrubKeyText(result.Hint, trimmedKey, string.Empty);
                return false;
            }

            if (_secretStore is not null)
            {
                string secretKey = SecretKeys.ForLlmProvider(provider.Key);
                _secretStore.SetSecret(secretKey, trimmedKey);
            }

            string preferredModel = ResolvePreferredApiModel(provider, result.Models);

            SelectedProviderKey = provider.Key;
            SelectedModel = preferredModel;
            ApiKeyStatusMessage = $"{provider.ShortName} key verified and saved.";
            ClearApiKeyRequested?.Invoke(this, EventArgs.Empty);

            RecordAiSelection(provider.Key, preferredModel, provider.DisplayName);
            ProviderSelected?.Invoke(provider.Key, preferredModel);
            ShowConnected(
                $"Connected to {provider.ShortName}",
                $"Ready with {preferredModel}.",
                _secretStore is { StoreDescription.Length: > 0 }
                    ? $"Key saved in {_secretStore.StoreDescription}."
                    : string.Empty);
            return true;
        }
        catch (OperationCanceledException)
        {
            if (!IsCurrentOperation(operation))
            {
                return false;
            }

            ApiKeyStatusMessage = string.Empty;
            ApiKeyErrorMessage = "Connection check cancelled.";
            return false;
        }
        catch (Exception ex)
        {
            if (!IsCurrentOperation(operation))
            {
                return false;
            }

            ApiKeyStatusMessage = string.Empty;
            ApiKeyErrorMessage = $"Couldn't reach {provider.ShortName} right now.";
            ApiKeyErrorHint = ScrubKeyText(ex.Message, trimmedKey, "Check your internet connection and try again.");
            return false;
        }
        finally
        {
            if (IsCurrentOperation(operation))
            {
                IsTestingApiKey = false;
                if (ct.IsCancellationRequested)
                {
                    ResetTransientOperationState();
                }
            }

            ReleaseActiveOperation(operation);
        }
    }

    public async Task<bool> TestAndConnectLocalServerAsync(CancellationToken ct = default)
    {
        if (_disposed)
        {
            return false;
        }

        ClearLocalErrors();
        LocalStatusMessage = string.Empty;

        string baseUrl;
        try
        {
            baseUrl = ConfigValidator.ValidateLocalApiBaseUrlValue(LocalBaseUrl);
            LocalBaseUrlError = string.Empty;
        }
        catch (ConfigValidationException)
        {
            LocalBaseUrlError = FriendlyLocalBaseUrlMessage;
            LocalErrorMessage = FriendlyLocalBaseUrlMessage;
            LocalErrorHint = "Use a loopback URL such as http://localhost:11434/v1 or http://localhost:1234/v1.";
            return false;
        }

        if (baseUrl.Length == 0)
        {
            baseUrl = LlmProviderCatalog.LocalDefaultBaseEndpoint;
        }

        if (_testLocalServerAsync is null && _testApiKeyAsync is null)
        {
            LocalErrorMessage = "Local server testing isn't available in this preview yet.";
            LocalErrorHint = "Start Ollama or LM Studio, then try again.";
            return false;
        }

        ActiveOperation operation = BeginActiveOperation(cancelsCodexDownload: false);
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, operation.Token);
        CancellationToken token = linkedCts.Token;
        IsTestingLocalServer = true;
        LocalStatusMessage = $"Checking {baseUrl}...";

        try
        {
            OnboardingApiKeyTestResult result = _testLocalServerAsync is not null
                ? await _testLocalServerAsync(baseUrl, token).ConfigureAwait(true)
                : await _testApiKeyAsync!(LlmProviderCatalog.Local, string.Empty, token).ConfigureAwait(true);

            if (!IsCurrentOperation(operation))
            {
                return false;
            }

            if (!result.Ok)
            {
                LocalStatusMessage = string.Empty;
                string friendly = "Couldn't reach your local server. Start Ollama or LM Studio and check the server URL.";
                string detail = SecretRedactor.Shared.Redact((result.Message ?? string.Empty).Trim());
                LocalErrorMessage = detail.Contains("llm.api_base_url", StringComparison.OrdinalIgnoreCase)
                    ? FriendlyLocalBaseUrlMessage
                    : detail.Length == 0 || detail.Contains("Start Ollama", StringComparison.Ordinal)
                        ? (detail.Length == 0 ? friendly : detail)
                        : $"{friendly} ({detail})";
                string safeHint = ScrubKeyText(
                    result.Hint,
                    string.Empty,
                    "Make sure Ollama or LM Studio is running, then try again.");
                LocalErrorHint = safeHint.Contains("llm.api_base_url", StringComparison.OrdinalIgnoreCase)
                    ? FriendlyLocalBaseUrlMessage
                    : safeHint;
                return false;
            }

            List<string> models = [];
            if (result.Models is not null)
            {
                foreach (string candidate in result.Models)
                {
                    string id = (candidate ?? string.Empty).Trim();
                    if (id.Length > 0 && !models.Contains(id, StringComparer.Ordinal))
                    {
                        models.Add(id);
                    }
                }
            }

            if (models.Count == 0)
            {
                LocalStatusMessage = string.Empty;
                LocalErrorMessage = "Local server reachable, but no models are ready.";
                LocalErrorHint = "Load a model in Ollama or LM Studio, then click Test & Connect again.";
                return false;
            }

            string selectedModel = models[0];
            _selectedLocalBaseUrl = baseUrl;
            SelectedProviderKey = LlmProviderCatalog.Local;
            SelectedModel = selectedModel;
            LocalStatusMessage = models.Count == 1
                ? "Local server reachable - 1 model."
                : $"Local server reachable - {models.Count} models.";
            RecordAiSelection(LlmProviderCatalog.Local, selectedModel, "Local LLM");
            ProviderSelected?.Invoke(LlmProviderCatalog.Local, selectedModel);
            ShowConnected(
                "Connected to Local LLM",
                $"Ready with {selectedModel}.",
                $"Using {baseUrl} on this PC.");
            return true;
        }
        catch (OperationCanceledException)
        {
            if (!IsCurrentOperation(operation))
            {
                return false;
            }

            LocalStatusMessage = string.Empty;
            LocalErrorMessage = "Connection check cancelled.";
            return false;
        }
        catch (Exception ex)
        {
            if (!IsCurrentOperation(operation))
            {
                return false;
            }

            LocalStatusMessage = string.Empty;
            LocalErrorMessage = "Couldn't reach your local server. Start Ollama or LM Studio and check the server URL.";
            string safeDetail = SecretRedactor.Shared.Redact(ex.Message);
            LocalErrorHint = safeDetail.Contains("llm.api_base_url", StringComparison.OrdinalIgnoreCase)
                ? FriendlyLocalBaseUrlMessage
                : safeDetail;
            return false;
        }
        finally
        {
            if (IsCurrentOperation(operation))
            {
                IsTestingLocalServer = false;
                if (token.IsCancellationRequested)
                {
                    ResetTransientOperationState();
                }
            }

            ReleaseActiveOperation(operation);
        }
    }

    private void ClearLocalErrors()
    {
        LocalBaseUrlError = string.Empty;
        LocalErrorMessage = string.Empty;
        LocalErrorHint = string.Empty;
    }

    private void ClearDetectResults()
    {
        DetectedProviders.Clear();
        HasSearchedClis = false;
        DetectErrorMessage = string.Empty;
        OnPropertyChanged(nameof(DetectButtonIsSecondary));
    }

    internal static string ResolvePreferredApiModel(
        ApiKeyProviderOption provider,
        IReadOnlyList<string>? models)
    {
        var available = new List<string>();
        if (models is not null)
        {
            foreach (string? candidate in models)
            {
                string id = (candidate ?? string.Empty).Trim();
                if (id.Length > 0 && !available.Contains(id, StringComparer.Ordinal))
                {
                    available.Add(id);
                }
            }
        }

        string preferred = (provider.DefaultModel ?? string.Empty).Trim();
        if (preferred.Length > 0
            && (available.Count == 0
                || available.Any(id => string.Equals(id, preferred, StringComparison.OrdinalIgnoreCase))))
        {
            return preferred;
        }

        return available.Count > 0 ? available[0] : preferred;
    }

    public async Task DetectAssistantsAsync()
    {
        if (_disposed)
        {
            return;
        }

        ActiveOperation operation = BeginActiveOperation(cancelsCodexDownload: false);
        CancellationToken ct = operation.Token;
        IsDetectingClis = true;
        DetectedProviders.Clear();
        HasSearchedClis = false;
        DetectErrorMessage = string.Empty;
        try
        {
            IReadOnlyList<DetectedCliProvider> found = await _detectClisAsync(ct)
                .ConfigureAwait(true);
            if (!IsCurrentOperation(operation))
            {
                return;
            }

            foreach (DetectedCliProvider item in found)
            {
                DetectedProviders.Add(item);
            }

            HasSearchedClis = true;
        }
        catch (OperationCanceledException ex)
        {
            if (!ct.IsCancellationRequested && IsCurrentOperation(operation))
            {
                string message = string.IsNullOrWhiteSpace(ex.Message)
                    ? "Timed out while checking installed assistants."
                    : ex.Message;
                DetectErrorMessage = SecretRedactor.Shared.Redact(message);
                HasSearchedClis = true;
            }
        }
        catch (Exception ex)
        {
            if (!IsCurrentOperation(operation))
            {
                return;
            }

            DetectErrorMessage = SecretRedactor.Shared.Redact(ex.Message);
            HasSearchedClis = true;
        }
        finally
        {
            if (IsCurrentOperation(operation))
            {
                IsDetectingClis = false;
                if (ct.IsCancellationRequested)
                {
                    ResetTransientOperationState();
                }
            }

            ReleaseActiveOperation(operation);
        }
    }

    public void SelectDetectedProvider(DetectedCliProvider? provider)
    {
        if (provider is null || _disposed)
        {
            return;
        }

        CancelActiveOperationInternal(setNotice: false);
        SelectedProviderKey = provider.ProviderKey;
        SelectedModel = provider.DefaultModel;
        RecordAiSelection(provider.ProviderKey, provider.DefaultModel, provider.DisplayName);
        ProviderSelected?.Invoke(provider.ProviderKey, provider.DefaultModel);
        ShowConnected(
            $"Connected to {provider.DisplayName}",
            $"Using your existing {provider.DisplayName} setup.",
            provider.ResolvedPath);
    }

    public void OpenDeviceVerificationUrl()
    {
        if (!string.IsNullOrWhiteSpace(DeviceVerificationUrl))
        {
            SafeOpenUrl(DeviceVerificationUrl);
        }
    }

    public void CopyDeviceCode()
    {
        if (string.IsNullOrWhiteSpace(DeviceCode))
        {
            return;
        }

        try
        {
            _copyText(DeviceCode);
            DeviceCodeCopied = true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Failed to copy device code: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DetectedProviders.CollectionChanged -= OnDetectedProvidersCollectionChanged;
        CancelActiveOperationInternal(setNotice: false);
        _gameStep.PropertyChanged -= OnStepPropertyChanged;
        _voiceStep.PropertyChanged -= OnStepPropertyChanged;
        _controlsStep.PropertyChanged -= OnStepPropertyChanged;
        try
        {
            _voiceStep.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Disposing onboarding voice step failed: {ex.Message}");
        }

        try
        {
            _controlsStep.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Disposing onboarding controls step failed: {ex.Message}");
        }
    }

    private void OnStepPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        OnPropertyChanged(nameof(LaunchSummaryText));
        if (ReferenceEquals(sender, _gameStep))
        {
            OnPropertyChanged(nameof(CanPersonalizeSelectedGame));
            OnPropertyChanged(nameof(PersonalizeGameName));
            OnPropertyChanged(nameof(PersonalizeHeading));
            OnPropertyChanged(nameof(PersonalizeDescription));
            OnPropertyChanged(nameof(PersonalizePrimaryButtonText));
        }
    }

    private void RecordAiSelection(string providerKey, string? model, string? displayLabel)
    {
        _aiStageCompleted = true;
        _aiProviderLabel = FormatAiProviderLabel(displayLabel ?? providerKey);
        _aiModelLabel = (model ?? string.Empty).Trim();
        RefreshStageState();
    }

    private string FormatAiSummary()
    {
        string label = _aiProviderLabel.Trim();
        if (label.Length == 0)
        {
            return IsAiStageCompleted ? "AI connected" : string.Empty;
        }

        if (label.StartsWith("Signed in", StringComparison.OrdinalIgnoreCase))
        {
            return label;
        }

        string model = _aiModelLabel.Trim();
        return model.Length > 0 ? $"{label} ({model})" : label;
    }

    private static string FormatAiProviderLabel(string? providerKeyOrLabel, AppConfig? config = null)
    {
        string raw = (providerKeyOrLabel ?? string.Empty).Trim();
        if (raw.Length == 0 && config is not null)
        {
            raw = (config.Llm?.Provider ?? string.Empty).Trim();
        }

        if (raw.Length == 0)
        {
            return string.Empty;
        }

        if (raw.StartsWith("Signed in", StringComparison.OrdinalIgnoreCase))
        {
            return raw;
        }

        if (raw.StartsWith("Google Gemini", StringComparison.OrdinalIgnoreCase))
        {
            return "Google Gemini";
        }

        if (raw.StartsWith("OpenRouter", StringComparison.OrdinalIgnoreCase))
        {
            return "OpenRouter";
        }

        if (raw.StartsWith("OpenAI", StringComparison.OrdinalIgnoreCase))
        {
            return "OpenAI";
        }

        string normalized = raw.ToLowerInvariant();
        return normalized switch
        {
            "codex" or "chatgpt" or "openai codex" or "codex cli" => "Signed in with ChatGPT",
            "gemini" or "google gemini" => "Google Gemini",
            "local" or "local llm" => "Local LLM",
            "openai" => "OpenAI",
            "openrouter" => "OpenRouter",
            _ => raw,
        };
    }

    private void AdvanceToStageCore(OnboardingWizardStage stage)
    {
        if (stage != _currentStage)
        {
            CancelActiveOperationInternal(setNotice: false);
        }

        if ((int)stage > (int)_furthestStage)
        {
            _furthestStage = stage;
        }

        CurrentStage = stage;
        RefreshStageState();
    }

    private void RefreshStageState()
    {
        OnPropertyChanged(nameof(IsAiStage));
        OnPropertyChanged(nameof(IsGameStage));
        OnPropertyChanged(nameof(IsVoiceStage));
        OnPropertyChanged(nameof(IsControlsStage));
        OnPropertyChanged(nameof(IsPersonalizeStage));
        OnPropertyChanged(nameof(IsAiStageCompleted));
        OnPropertyChanged(nameof(PersonalizeIntro));
        OnPropertyChanged(nameof(IsGameStageCompleted));
        OnPropertyChanged(nameof(IsVoiceStageCompleted));
        OnPropertyChanged(nameof(IsControlsStageCompleted));
        OnPropertyChanged(nameof(IsPersonalizeStageCompleted));
        OnPropertyChanged(nameof(IsWizardCompleted));
        OnPropertyChanged(nameof(CanPersonalizeSelectedGame));
        OnPropertyChanged(nameof(PersonalizeGameName));
        OnPropertyChanged(nameof(PersonalizeHeading));
        OnPropertyChanged(nameof(PersonalizeDescription));
        OnPropertyChanged(nameof(PersonalizePrimaryButtonText));
        OnPropertyChanged(nameof(IsAiOnlyReentry));
        OnPropertyChanged(nameof(ShowStepper));
        OnPropertyChanged(nameof(LaunchSummaryText));
        NotifyStageCommands();
    }

    private void NotifyStageCommands()
    {
        GoToStageCommand?.NotifyCanExecuteChanged();
        ContinueFromAiCommand?.NotifyCanExecuteChanged();
        ContinueFromGameCommand?.NotifyCanExecuteChanged();
        SkipGameStepCommand?.NotifyCanExecuteChanged();
        ContinueFromVoiceCommand?.NotifyCanExecuteChanged();
        SkipVoiceStepCommand?.NotifyCanExecuteChanged();
        ContinueFromControlsCommand?.NotifyCanExecuteChanged();
        SkipControlsStepCommand?.NotifyCanExecuteChanged();
        CompleteWizardCommand?.NotifyCanExecuteChanged();
        CompleteAndPersonalizeCommand?.NotifyCanExecuteChanged();
    }

    private async Task RefreshVoiceStageAsync()
    {
        try
        {
            await _voiceStep.RefreshDevices().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Refreshing onboarding voice devices failed: {ex.Message}");
        }

        _voiceStep.RefreshEngineStatuses();
        OnPropertyChanged(nameof(LaunchSummaryText));
    }

    private void GoToStageFromParameter(object? parameter)
    {
        if (TryParseStage(parameter, out OnboardingWizardStage stage))
        {
            GoToStage(stage);
        }
    }

    private bool CanGoToStageParameter(object? parameter)
    {
        return TryParseStage(parameter, out OnboardingWizardStage stage)
            && CanNavigateToStage(stage);
    }

    private static bool TryParseStage(object? parameter, out OnboardingWizardStage stage)
    {
        if (parameter is OnboardingWizardStage direct)
        {
            stage = direct;
            return true;
        }

        if (parameter is int number
            && Enum.IsDefined(typeof(OnboardingWizardStage), number))
        {
            stage = (OnboardingWizardStage)number;
            return true;
        }

        if (parameter is string text)
        {
            switch (text.Trim().ToLowerInvariant())
            {
                case "ai":
                case "1":
                case "connect":
                    stage = OnboardingWizardStage.Ai;
                    return true;
                case "game":
                case "2":
                    stage = OnboardingWizardStage.Game;
                    return true;
                case "voice":
                case "3":
                    stage = OnboardingWizardStage.Voice;
                    return true;
                case "controls":
                case "4":
                    stage = OnboardingWizardStage.Controls;
                    return true;
                case "personalize":
                case "5":
                    stage = OnboardingWizardStage.Personalize;
                    return true;
            }
        }

        stage = OnboardingWizardStage.Ai;
        return false;
    }

    internal static (string? Url, string? Code) ParseDeviceCodeLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return (null, null);
        }

        string? url = null;
        Match urlMatch = UrlRegex().Match(line);
        if (urlMatch.Success)
        {
            url = urlMatch.Value.TrimEnd('.', ',', ')', ']');
        }

        string? code = null;
        Match codeMatch = DeviceCodeRegex().Match(line);
        if (codeMatch.Success)
        {
            code = codeMatch.Value.Trim();
        }

        return (url, code);
    }

    private void ApplyDownloadProgress(ActiveOperation operation, CodexDownloadProgress progress)
    {
        RunOnUi(() =>
        {
            if (!IsCurrentOperation(operation))
            {
                return;
            }

            DownloadPhaseLabel = progress.Phase switch
            {
                CodexDownloadPhase.Preparing => "Preparing download...",
                CodexDownloadPhase.Downloading => "Downloading ChatGPT helper...",
                CodexDownloadPhase.Verifying => "Verifying download safety...",
                CodexDownloadPhase.Extracting => "Unpacking ChatGPT helper...",
                CodexDownloadPhase.Installing => "Finishing setup...",
                CodexDownloadPhase.Completed => "ChatGPT helper ready",
                _ => "Setting up ChatGPT helper...",
            };

            bool indeterminate = progress.Phase is CodexDownloadPhase.Preparing
                or CodexDownloadPhase.Verifying
                or CodexDownloadPhase.Extracting
                or CodexDownloadPhase.Installing;
            DownloadIsIndeterminate = indeterminate;

            if (progress.TotalBytes > 0)
            {
                double pct = Math.Clamp(progress.Fraction * 100.0, 0, 100);
                DownloadProgressPercent = pct;
                double receivedMb = progress.BytesReceived / (1024.0 * 1024.0);
                double totalMb = progress.TotalBytes / (1024.0 * 1024.0);
                DownloadDetailText = $"{receivedMb:0.0} MB of {totalMb:0.0} MB";
            }
            else if (!string.IsNullOrWhiteSpace(progress.Message))
            {
                DownloadDetailText = progress.Message;
            }
            else
            {
                DownloadProgressPercent = Math.Clamp(progress.Fraction * 100.0, 0, 100);
            }
        });
    }

    private void OnDeviceCodeLine(ActiveOperation operation, string line)
    {
        (string? url, string? code) = ParseDeviceCodeLine(line);
        if (url is null && code is null)
        {
            return;
        }

        RunOnUi(() =>
        {
            if (!IsCurrentOperation(operation))
            {
                return;
            }

            if (url is not null)
            {
                DeviceVerificationUrl = url;
            }

            if (code is not null)
            {
                DeviceCode = code;
                DeviceCodeCopied = false;
                DeviceCodeStatusText = "Open the link below, enter this code, then return to Backseat.";
            }
        });
    }

    private void HandleCodexLoginResult(CodexLoginResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.VerificationUrl))
        {
            DeviceVerificationUrl = result.VerificationUrl;
        }

        if (!string.IsNullOrWhiteSpace(result.DeviceCode))
        {
            DeviceCode = result.DeviceCode;
        }

        if (result.Cancelled)
        {
            HandleChatGptCancelled();
            return;
        }

        if (result.Success && result.AuthState == CodexAuthState.SignedIn)
        {
            CompleteChatGptConnection();
            return;
        }

        ApplyChatGptError(
            result.ErrorCode ?? CodexRuntimeErrorCodes.LoginFailed,
            result.Summary,
            result.FriendlyHint);
    }

    private void CompleteChatGptConnection()
    {
        IsCodexSignedIn = true;
        SelectedProviderKey = LlmProviderCatalog.Codex;
        SelectedModel = LlmProviderCatalog.CodexDefaultModel;
        ChatGptPhase = ChatGptSetupPhase.Connected;
        RecordAiSelection(LlmProviderCatalog.Codex, LlmProviderCatalog.CodexDefaultModel, "ChatGPT");
        ProviderSelected?.Invoke(LlmProviderCatalog.Codex, LlmProviderCatalog.CodexDefaultModel);
        ShowConnected(
            "Connected to ChatGPT",
            "Signed in with your ChatGPT account.",
            string.IsNullOrWhiteSpace(CodexInstalledVersion)
                ? "OpenAI Codex helper ready."
                : $"OpenAI Codex helper v{CodexInstalledVersion} ready.");
    }

    private void HandleChatGptCancelled()
    {
        ResetTransientOperationState();
        ChatGptPhase = ChatGptSetupPhase.Idle;
        QuietNotice = "Setup cancelled. Nothing was changed.";
    }

    private void ApplyChatGptError(string code, string? rawSummary, string? rawHint)
    {
        (string title, string message, string hint) = MapChatGptError(code, rawSummary, rawHint);
        ShowChatGptError(code, title, message, hint);
    }

    private void ShowChatGptError(string code, string title, string message, string hint = "")
    {
        ChatGptErrorCode = code;
        ChatGptErrorTitle = title;
        ChatGptErrorMessage = SecretRedactor.Shared.Redact(message);
        ChatGptErrorHint = SecretRedactor.Shared.Redact(hint);
        ChatGptPhase = ChatGptSetupPhase.Error;
    }

    private void ClearChatGptError()
    {
        ChatGptErrorCode = string.Empty;
        ChatGptErrorTitle = string.Empty;
        ChatGptErrorMessage = string.Empty;
        ChatGptErrorHint = string.Empty;
    }

    private void ShowConnected(string title, string summary, string detail)
    {
        ConnectedTitle = title;
        ConnectedSummary = summary;
        ConnectedDetail = detail;
        QuietNotice = string.Empty;
        CurrentStep = OnboardingStep.Connected;
    }

    private void CancelActiveOperationInternal(bool setNotice)
    {
        Interlocked.Increment(ref _activeOperationId);
        CancellationTokenSource? cts = Interlocked.Exchange(ref _activeOperationCts, null);
        bool cancelCodexDownload = _activeOperationCancelsCodexDownload;
        _activeOperationCancelsCodexDownload = false;
        if (cts is not null)
        {
            try
            {
                if (cancelCodexDownload)
                {
                    _codexRuntime?.CancelActiveDownload();
                }

                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by its owning operation.
            }
            catch (AggregateException ex)
            {
                Trace.TraceWarning($"Cancelling onboarding operation failed: {ex.Message}");
            }
        }

        ResetTransientOperationState();

        if (setNotice && CurrentStep == OnboardingStep.ChatGpt)
        {
            HandleChatGptCancelled();
        }
    }

    private void ResetTransientOperationState()
    {
        IsTestingApiKey = false;
        IsTestingLocalServer = false;
        IsDetectingClis = false;
        ApiKeyStatusMessage = string.Empty;
        LocalStatusMessage = string.Empty;

        if (ChatGptPhase is ChatGptSetupPhase.Downloading
            or ChatGptSetupPhase.BrowserWaiting
            or ChatGptSetupPhase.DeviceCode)
        {
            ChatGptPhase = ChatGptSetupPhase.Idle;
        }

        DeviceVerificationUrl = string.Empty;
        DeviceCode = string.Empty;
        DeviceCodeCopied = false;
        DeviceCodeStatusText = DefaultDeviceCodeStatusText;
        DownloadProgressPercent = 0;
        DownloadIsIndeterminate = true;
        DownloadPhaseLabel = DefaultDownloadPhaseLabel;
        DownloadDetailText = string.Empty;
    }

    private ActiveOperation BeginActiveOperation(bool cancelsCodexDownload)
    {
        CancelActiveOperationInternal(setNotice: false);
        var cts = new CancellationTokenSource();
        long id = Interlocked.Increment(ref _activeOperationId);
        _activeOperationCancelsCodexDownload = cancelsCodexDownload;
        _activeOperationCts = cts;
        return new ActiveOperation(id, cts);
    }

    private bool IsCurrentOperation(ActiveOperation operation)
    {
        return !_disposed
            && operation.Id == Volatile.Read(ref _activeOperationId)
            && ReferenceEquals(Volatile.Read(ref _activeOperationCts), operation.Cts);
    }

    private void ReleaseActiveOperation(ActiveOperation operation)
    {
        if (ReferenceEquals(Interlocked.CompareExchange(ref _activeOperationCts, null, operation.Cts), operation.Cts))
        {
            Interlocked.Increment(ref _activeOperationId);
            _activeOperationCancelsCodexDownload = false;
        }

        // The owning operation always disposes its own CTS, even when superseded or cancelled.
        operation.Cts.Dispose();
    }

    private readonly record struct ActiveOperation(long Id, CancellationTokenSource Cts)
    {
        public CancellationToken Token => Cts.Token;
    }

    private void SafeOpenUrl(string url)
    {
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
            _openUrl(uri.AbsoluteUri);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Failed to open external link: {ex.Message}");
        }
    }

    private void RunOnUi(Action action)
    {
        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            action();
            return;
        }

        _uiContext.Post(_ => action(), null);
    }

    private static (string Title, string Message, string Hint) MapChatGptError(
        string code,
        string? rawSummary,
        string? rawHint)
    {
        return code switch
        {
            CodexRuntimeErrorCodes.PlanIneligible => (
                "Paid ChatGPT plan required",
                "Sign in with ChatGPT needs a ChatGPT Plus, Pro, Team, or Enterprise plan. Free ChatGPT accounts aren't supported yet.",
                "You can switch right now to a free Google Gemini API key with no paid subscription needed."),
            CodexRuntimeErrorCodes.WorkspaceAdminDisabled => (
                "Workspace access needed",
                "Your ChatGPT workspace admin hasn't enabled Codex access for your account.",
                "Switch to a free Google Gemini API key, or try signing in with another account."),
            CodexRuntimeErrorCodes.CallbackBlocked => (
                "Browser redirect was blocked",
                "Your VPN or firewall blocked the browser sign-in redirect back to Backseat.",
                "Try signing in with a one-time code instead."),
            CodexRuntimeErrorCodes.SessionExpired => (
                "ChatGPT session expired",
                "Your ChatGPT sign-in expired. Sign in again to keep coaching.",
                string.Empty),
            CodexRuntimeErrorCodes.NetworkOffline => (
                "Couldn't reach OpenAI",
                "Check your internet connection and try downloading the ChatGPT helper again.",
                string.Empty),
            CodexRuntimeErrorCodes.Sha256Mismatch or CodexRuntimeErrorCodes.SizeMismatch => (
                "Download check failed",
                "The downloaded file didn't match OpenAI's expected checksum and was removed for safety.",
                "Try downloading again in a moment."),
            CodexRuntimeErrorCodes.LowDiskSpace => (
                "Not enough free disk space",
                "Backseat needs about 700 MB free to install the ChatGPT helper.",
                "Use a free Gemini API key instead (0 MB download)."),
            CodexRuntimeErrorCodes.MissingRuntimeDll => (
                "Missing Windows system component",
                "Windows is missing a component needed to run the ChatGPT helper.",
                "Install the Microsoft Visual C++ Redistributable (x64) and try again."),
            CodexRuntimeErrorCodes.AntivirusBlocked => (
                "Security software paused setup",
                "Windows Defender or your antivirus blocked the ChatGPT helper.",
                "Allow Backseat's folder or switch to a free Gemini API key instead."),
            _ => (
                "Couldn't connect to ChatGPT",
                string.IsNullOrWhiteSpace(rawSummary) ? "Something interrupted setup. Please try again." : rawSummary.Trim(),
                string.IsNullOrWhiteSpace(rawHint) ? "You can retry or switch to a free Gemini API key." : rawHint.Trim()),
        };
    }

    private static string ScrubKeyText(string? text, string rawKey, string fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        string result = text.Trim();
        if (rawKey.Length >= 4 && result.Contains(rawKey, StringComparison.Ordinal))
        {
            result = result.Replace(rawKey, SecretRedactor.RedactedPlaceholder, StringComparison.Ordinal);
        }

        return SecretRedactor.Shared.Redact(result);
    }

    private static Task<IReadOnlyList<DetectedCliProvider>> DefaultDetectClisAsync(CancellationToken ct)
    {
        return Task.Run<IReadOnlyList<DetectedCliProvider>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            string[] keys =
            [
                LlmProviderCatalog.Agy,
                LlmProviderCatalog.Claude,
                LlmProviderCatalog.Codex,
                LlmProviderCatalog.Pi,
            ];

            var results = new List<DetectedCliProvider>();
            foreach (string key in keys)
            {
                ct.ThrowIfCancellationRequested();
                LlmProviderProfile profile = LlmProviderCatalog.ProfileFor(key);
                string resolved = CliBinaryResolver.Resolve(profile.BinaryName);
                if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
                {
                    results.Add(new DetectedCliProvider(
                        profile.Key,
                        profile.DisplayName,
                        resolved,
                        profile.DefaultModel,
                        "Installed"));
                }
            }

            return results;
        }, ct);
    }

    private static void DefaultOpenUrl(string url)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = url,
            UseShellExecute = true,
        });
    }

    private static void DefaultCopyText(string text)
    {
        Clipboard.SetText(text);
    }

    [GeneratedRegex(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"\b[A-Z0-9]{4,5}-[A-Z0-9]{4,5}\b", RegexOptions.CultureInvariant)]
    private static partial Regex DeviceCodeRegex();
}
