using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using Backseat.App.Infrastructure;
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
    DetectExisting,
    Connected,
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

    private readonly ICodexRuntimeManager? _codexRuntime;
    private readonly ISecretStore? _secretStore;
    private readonly Func<string, string, CancellationToken, Task<OnboardingApiKeyTestResult>>? _testApiKeyAsync;
    private readonly Func<CancellationToken, Task<IReadOnlyList<DetectedCliProvider>>> _detectClisAsync;
    private readonly Action<string> _openUrl;
    private readonly Action<string> _copyText;
    private readonly SynchronizationContext? _uiContext;

    private CancellationTokenSource? _activeOperationCts;
    private bool _disposed;

    private OnboardingStep _currentStep = OnboardingStep.Choice;
    private ChatGptSetupPhase _chatGptPhase = ChatGptSetupPhase.Idle;
    private bool _isCompact;
    private bool _isReentry;
    private string _quietNotice = string.Empty;
    private string _backgroundStatusText = string.Empty;

    // Path 1 (ChatGPT / app-managed Codex runtime)
    private bool _isCodexInstalled;
    private string _codexInstalledVersion = string.Empty;
    private double _downloadProgressPercent;
    private string _downloadPhaseLabel = "Preparing download...";
    private string _downloadDetailText = string.Empty;
    private bool _downloadIsIndeterminate = true;
    private string _deviceVerificationUrl = string.Empty;
    private string _deviceCode = string.Empty;
    private string _deviceCodeStatusText = "Enter this one-time code in your browser to finish signing in.";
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
        bool isReentry = false)
    {
        _codexRuntime = codexRuntime;
        _secretStore = secretStore;
        _testApiKeyAsync = testApiKeyAsync;
        _detectClisAsync = detectClisAsync ?? DefaultDetectClisAsync;
        _openUrl = openUrl ?? DefaultOpenUrl;
        _copyText = copyText ?? DefaultCopyText;
        _uiContext = SynchronizationContext.Current;
        _isReentry = isReentry;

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

        OpenChatGptPathCommand = new RelayCommand(OpenChatGptPath);
        OpenApiKeyPathCommand = new RelayCommand(() => OpenApiKeyPath());
        OpenDetectPathCommand = new RelayCommand(OpenDetectPath);
        BackToChoiceCommand = new RelayCommand(ReturnToChoice);
        SkipCommand = new RelayCommand(Skip);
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

    public ICommand OpenDetectPathCommand { get; }

    public ICommand BackToChoiceCommand { get; }

    public ICommand SkipCommand { get; }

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

    public string HeaderTitle => IsReentry ? "Connect an AI provider" : "Backseat";

    public string SkipButtonText => IsReentry ? "Close" : "Skip for now";

    public string ChoiceTitle => IsReentry ? "Connect an AI provider" : "Connect your AI coach";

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
                OnPropertyChanged(nameof(IsDetectStep));
                OnPropertyChanged(nameof(IsConnectedStep));
                OnPropertyChanged(nameof(ShowChoiceHeader));
                OnPropertyChanged(nameof(ShowSubViewHeader));
                OnPropertyChanged(nameof(CurrentStepTitle));
            }
        }
    }

    public bool IsChoiceStep => CurrentStep == OnboardingStep.Choice;

    public bool IsChatGptStep => CurrentStep == OnboardingStep.ChatGpt;

    public bool IsApiKeyStep => CurrentStep == OnboardingStep.ApiKey;

    public bool IsDetectStep => CurrentStep == OnboardingStep.DetectExisting;

    public bool IsConnectedStep => CurrentStep == OnboardingStep.Connected;

    public bool ShowChoiceHeader => IsChoiceStep || IsConnectedStep;

    public bool ShowSubViewHeader => !ShowChoiceHeader;

    public string CurrentStepTitle => CurrentStep switch
    {
        OnboardingStep.ChatGpt => "Sign in with ChatGPT",
        OnboardingStep.ApiKey => "Use an API key",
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
        ? "Sign in with ChatGPT"
        : "Download & Sign in with ChatGPT";

    public string ChatGptChoiceSubtitle => IsCodexInstalled
        ? "Ready to sign in with your ChatGPT Plus or Pro plan."
        : "Uses your ChatGPT Plus or Pro plan. Automatic one-time setup (~133 MB).";

    public string ChatGptStatusSubtitle => IsCodexInstalled
        ? (string.IsNullOrWhiteSpace(CodexInstalledVersion)
            ? "The ChatGPT helper is already installed on this PC."
            : $"The ChatGPT helper ({CodexInstalledVersion}) is already installed on this PC.")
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
        if (_codexRuntime is null)
        {
            return;
        }

        try
        {
            CodexRuntimeStatus status = await _codexRuntime.GetStatusAsync(ct).ConfigureAwait(true);
            IsCodexInstalled = status.IsInstalled;
            CodexInstalledVersion = CodexReleaseVersion.Normalize(status.InstalledTag) ?? string.Empty;
        }
        catch (OperationCanceledException)
        {
            // Caller cancelled status refresh.
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Onboarding Codex status check failed: {ex.Message}");
        }
    }

    public void OpenChatGptPath()
    {
        QuietNotice = string.Empty;
        ClearChatGptError();
        ChatGptPhase = ChatGptSetupPhase.Idle;
        CurrentStep = OnboardingStep.ChatGpt;
    }

    public void OpenApiKeyPath(string? providerKey = null)
    {
        CancelActiveOperationInternal(setNotice: false);
        QuietNotice = string.Empty;
        ApiKeyErrorMessage = string.Empty;
        ApiKeyErrorHint = string.Empty;
        ApiKeyStatusMessage = string.Empty;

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

    public void OpenDetectPath()
    {
        CancelActiveOperationInternal(setNotice: false);
        QuietNotice = string.Empty;
        DetectErrorMessage = string.Empty;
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
        DetectErrorMessage = string.Empty;
        ChatGptPhase = ChatGptSetupPhase.Idle;
        QuietNotice = hadActive ? "Setup cancelled. Nothing was changed." : string.Empty;
        CurrentStep = OnboardingStep.Choice;
    }

    public void HandleEscape()
    {
        if (CurrentStep == OnboardingStep.Choice)
        {
            Skip();
            return;
        }

        if (CurrentStep == OnboardingStep.Connected)
        {
            Finish();
            return;
        }

        ReturnToChoice();
    }

    public void Skip()
    {
        CancelActiveOperationInternal(setNotice: false);
        ClearApiKeyRequested?.Invoke(this, EventArgs.Empty);
        OnboardingSkipped?.Invoke(this, EventArgs.Empty);
    }

    public void Finish()
    {
        CancelActiveOperationInternal(setNotice: false);
        ClearApiKeyRequested?.Invoke(this, EventArgs.Empty);
        OnboardingFinished?.Invoke(this, EventArgs.Empty);
    }

    public void CancelActiveOperation()
    {
        CancelActiveOperationInternal(setNotice: true);
    }

    public async Task StartChatGptSetupAsync()
    {
        if (_codexRuntime is null)
        {
            ShowChatGptError(
                CodexRuntimeErrorCodes.NotInstalled,
                "ChatGPT setup isn't available yet",
                "Try using a free Gemini API key instead, or skip for now and pick an AI provider in Settings.");
            return;
        }

        CancelActiveOperationInternal(setNotice: false);
        ClearChatGptError();
        QuietNotice = string.Empty;
        DeviceVerificationUrl = string.Empty;
        DeviceCode = string.Empty;
        DeviceCodeCopied = false;

        var cts = new CancellationTokenSource();
        _activeOperationCts = cts;
        CancellationToken ct = cts.Token;

        try
        {
            if (!IsCodexInstalled)
            {
                CodexRuntimeStatus status = await _codexRuntime.GetStatusAsync(ct).ConfigureAwait(true);
                IsCodexInstalled = status.IsInstalled;
                CodexInstalledVersion = CodexReleaseVersion.Normalize(status.InstalledTag) ?? string.Empty;
            }

            if (!IsCodexInstalled)
            {
                ChatGptPhase = ChatGptSetupPhase.Downloading;
                DownloadProgressPercent = 0;
                DownloadIsIndeterminate = false;
                DownloadPhaseLabel = "Downloading ChatGPT helper...";
                DownloadDetailText = "0 MB of 133 MB";

                var progress = new Progress<CodexDownloadProgress>(ApplyDownloadProgress);
                CodexRuntimeStatus installed = await _codexRuntime.InstallOrUpdateAsync(progress, ct).ConfigureAwait(true);
                if (!IsActiveOperation(cts))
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

                IsCodexInstalled = true;
                CodexInstalledVersion = CodexReleaseVersion.Normalize(installed.InstalledTag) ?? string.Empty;
                DownloadProgressPercent = 100;
                DownloadIsIndeterminate = false;
                DownloadPhaseLabel = "ChatGPT helper ready";
            }

            ct.ThrowIfCancellationRequested();

            ChatGptPhase = ChatGptSetupPhase.BrowserWaiting;
            CodexLoginResult loginResult = await _codexRuntime.StartBrowserLoginAsync(ct).ConfigureAwait(true);
            if (!IsActiveOperation(cts))
            {
                return;
            }

            HandleCodexLoginResult(loginResult);
        }
        catch (OperationCanceledException)
        {
            if (IsActiveOperation(cts))
            {
                HandleChatGptCancelled();
            }
        }
        catch (Exception ex)
        {
            if (!IsActiveOperation(cts))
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
            ReleaseOperationCts(cts);
        }
    }

    public async Task StartDeviceCodeLoginAsync()
    {
        if (_codexRuntime is null)
        {
            ShowChatGptError(
                CodexRuntimeErrorCodes.NotInstalled,
                "ChatGPT setup isn't available yet",
                "Try using a free Gemini API key instead.");
            return;
        }

        CancelActiveOperationInternal(setNotice: false);
        ClearChatGptError();
        QuietNotice = string.Empty;
        DeviceVerificationUrl = string.Empty;
        DeviceCode = string.Empty;
        DeviceCodeCopied = false;
        DeviceCodeStatusText = "Requesting a one-time sign-in code...";
        ChatGptPhase = ChatGptSetupPhase.DeviceCode;

        var cts = new CancellationTokenSource();
        _activeOperationCts = cts;

        try
        {
            CodexLoginResult loginResult = await _codexRuntime
                .StartDeviceAuthLoginAsync(OnDeviceCodeLine, cts.Token)
                .ConfigureAwait(true);
            if (!IsActiveOperation(cts))
            {
                return;
            }

            HandleCodexLoginResult(loginResult);
        }
        catch (OperationCanceledException)
        {
            if (IsActiveOperation(cts))
            {
                HandleChatGptCancelled();
            }
        }
        catch (Exception ex)
        {
            if (!IsActiveOperation(cts))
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
            ReleaseOperationCts(cts);
        }
    }

    public async Task<bool> TestAndConnectApiKeyAsync(string? rawApiKey)
    {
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
        IsTestingApiKey = true;
        ApiKeyStatusMessage = $"Checking your key with {provider.ShortName}...";

        try
        {
            OnboardingApiKeyTestResult result = await _testApiKeyAsync(provider.Key, trimmedKey, CancellationToken.None)
                .ConfigureAwait(true);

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

            string preferredModel = result.Models?.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m))?.Trim()
                ?? provider.DefaultModel;

            SelectedProviderKey = provider.Key;
            SelectedModel = preferredModel;
            ApiKeyStatusMessage = $"{provider.ShortName} key verified and saved.";
            ClearApiKeyRequested?.Invoke(this, EventArgs.Empty);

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
            ApiKeyStatusMessage = string.Empty;
            ApiKeyErrorMessage = "Connection check cancelled.";
            return false;
        }
        catch (Exception ex)
        {
            ApiKeyStatusMessage = string.Empty;
            ApiKeyErrorMessage = $"Couldn't reach {provider.ShortName} right now.";
            ApiKeyErrorHint = ScrubKeyText(ex.Message, trimmedKey, "Check your internet connection and try again.");
            return false;
        }
        finally
        {
            IsTestingApiKey = false;
        }
    }

    public async Task DetectAssistantsAsync()
    {
        if (IsDetectingClis)
        {
            return;
        }

        IsDetectingClis = true;
        DetectErrorMessage = string.Empty;
        try
        {
            IReadOnlyList<DetectedCliProvider> found = await _detectClisAsync(CancellationToken.None)
                .ConfigureAwait(true);
            DetectedProviders.Clear();
            foreach (DetectedCliProvider item in found)
            {
                DetectedProviders.Add(item);
            }

            HasSearchedClis = true;
            OnPropertyChanged(nameof(HasDetectedProviders));
            OnPropertyChanged(nameof(ShowNoClisFoundState));
        }
        catch (Exception ex)
        {
            DetectErrorMessage = SecretRedactor.Shared.Redact(ex.Message);
            HasSearchedClis = true;
        }
        finally
        {
            IsDetectingClis = false;
        }
    }

    public void SelectDetectedProvider(DetectedCliProvider? provider)
    {
        if (provider is null)
        {
            return;
        }

        SelectedProviderKey = provider.ProviderKey;
        SelectedModel = provider.DefaultModel;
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
        CancelActiveOperationInternal(setNotice: false);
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

    private void ApplyDownloadProgress(CodexDownloadProgress progress)
    {
        RunOnUi(() =>
        {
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

    private void OnDeviceCodeLine(string line)
    {
        (string? url, string? code) = ParseDeviceCodeLine(line);
        if (url is null && code is null)
        {
            return;
        }

        RunOnUi(() =>
        {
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
            SelectedProviderKey = LlmProviderCatalog.Codex;
            SelectedModel = LlmProviderCatalog.CodexDefaultModel;
            ChatGptPhase = ChatGptSetupPhase.Connected;
            ProviderSelected?.Invoke(LlmProviderCatalog.Codex, LlmProviderCatalog.CodexDefaultModel);
            ShowConnected(
                "Connected to ChatGPT",
                "Signed in with your ChatGPT account.",
                string.IsNullOrWhiteSpace(CodexInstalledVersion)
                    ? "OpenAI Codex helper ready."
                    : $"OpenAI Codex helper v{CodexInstalledVersion} ready.");
            return;
        }

        ApplyChatGptError(
            result.ErrorCode ?? CodexRuntimeErrorCodes.LoginFailed,
            result.Summary,
            result.FriendlyHint);
    }

    private void HandleChatGptCancelled()
    {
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
        CancellationTokenSource? cts = Interlocked.Exchange(ref _activeOperationCts, null);
        if (cts is not null)
        {
            try
            {
                _codexRuntime?.CancelActiveDownload();
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }
            finally
            {
                cts.Dispose();
            }
        }

        if (setNotice && CurrentStep == OnboardingStep.ChatGpt)
        {
            HandleChatGptCancelled();
        }
    }

    private bool IsActiveOperation(CancellationTokenSource cts)
        => ReferenceEquals(Volatile.Read(ref _activeOperationCts), cts);

    private void ReleaseOperationCts(CancellationTokenSource cts)
    {
        if (ReferenceEquals(Interlocked.CompareExchange(ref _activeOperationCts, null, cts), cts))
        {
            cts.Dispose();
        }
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
                LlmProviderCatalog.Omp,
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
