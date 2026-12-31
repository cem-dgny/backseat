using System.IO;
using System.Net.Http;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Threading;
using Backseat.App.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.Core.Audio;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Guides;
using Backseat.Core.Knowledge;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;
using Backseat.Core.Packs;
using Backseat.Core.Packs.Runtime;
using Backseat.Core.Poe2;
using Backseat.Core.Poe2.Trade;
using Backseat.Core.Profiles;
using Backseat.Core.Rpc;
using Backseat.Core.Security;
using Backseat.Core.Sessions;
using Backseat.Core.State;
using Backseat.Core.Storage;
using Backseat.Core.Updates;
using Backseat.Speech;
using Backseat.Speech.Kokoro;
using Backseat.Speech.PocketTts;
using Backseat.Speech.Supertonic;
using Backseat.Speech.Vad;
using Backseat.Speech.Whisper;
using Backseat.Speech.Zonos;
using Backseat.Windows.Audio;
using Backseat.Windows.Capture;
using Backseat.Windows.Imaging;
using Backseat.Windows.Input;
using Backseat.Windows.Security;
using Microsoft.Extensions.Logging;
using SoulStoreImpl = Backseat.Core.Memory.SoulStore;

namespace Backseat.App.Services;

public sealed class StartupOptions
{
    public IReadOnlyList<string> Args { get; init; } = [];

    public string? ConfigPath { get; init; }

    public string? Profile { get; init; }

    public bool TestHotkeys { get; init; }

    public double TestHotkeysSeconds { get; init; } = AppCliArgs.DefaultTestHotkeysSeconds;

    public bool ListDevices { get; init; }

    public bool FreshOnboarding { get; init; }

    public string? RepositoryRoot { get; init; }

    public string? LogDirectory { get; init; }

    public string? SessionWorkdir { get; init; }
}

/// <summary>
/// Optional seams for tests and alternate hosts. Null members use the real
/// Core / Windows / Speech implementations.
/// </summary>
public sealed class AppHostDependencies
{
    public RotatingFileLogger? Logger { get; init; }

    public IUiDispatcher? Dispatcher { get; init; }

    public IMemoryService? MemoryService { get; init; }

    public IPlaythroughBriefPolisher? PlaythroughBriefPolisher { get; init; }

    public ISpeechToText? SpeechToText { get; init; }

    public ITextToSpeech? TextToSpeech { get; init; }

    public Func<
        AppConfig,
        IPocketTtsModelManager,
        ISupertonicModelManager,
        IZonosModelManager,
        SwitchableTextToSpeech>? SwitchableTextToSpeechFactory { get; init; }

    public IPocketTtsModelManager? PocketTtsModelManager { get; init; }

    public ISupertonicModelManager? SupertonicModelManager { get; init; }

    public IZonosModelManager? ZonosModelManager { get; init; }

    public ZonosServerProcessManager? ZonosProcessManager { get; init; }

    public ZonosTextToSpeech? ZonosTextToSpeech { get; init; }

    public ILlmBackend? LlmBackend { get; init; }

    public IAudioRecorder? Recorder { get; init; }

    public IAudioPlayer? Player { get; init; }

    public IScreenCapture? ScreenCapture { get; init; }

    public IClipboard? Clipboard { get; init; }

    public IClipboardWatcher? ClipboardWatcher { get; init; }

    public IPob2BuildService? Pob2BuildService { get; init; }

    public IPob2LinkFetcher? Pob2LinkFetcher { get; init; }

    public IPob2BuildDiscovery? Pob2BuildDiscovery { get; init; }

    public IPoe2TradeLinkBuilder? TradeLinkBuilder { get; init; }

    public IGameKnowledgeTool? GameKnowledgeTool { get; init; }

    public SoulStoreImpl? SoulStore { get; init; }

    public GameCoachingStore? CoachingStore { get; init; }

    public TrustedResourceLinksStore? ResourceLinksStore { get; init; }

    public IHotkeyService? Hotkeys { get; init; }

    public IControllerHotkeyService? ControllerHotkeys { get; init; }

    public ChimePlayer? Chimes { get; init; }

    public bool DisableChimes { get; init; }

    public ClientLogTracker? ClientLogTracker { get; init; }

    public bool DisableClientLog { get; init; }

    public IAudioDeviceService? AudioDeviceService { get; init; }

    public IOrchestrator? Orchestrator { get; init; }

    public string? MemCliPath { get; init; }

    public Func<CancellationToken, Task>? PrepareCuda { get; init; }

    public bool AutoInstallCudnn { get; init; } = true;

    public IAudioTestService? AudioTestService { get; init; }

    public IVoicePreviewService? VoicePreviewService { get; init; }

    public IVoiceCatalog? VoiceCatalog { get; init; }

    public IHotkeyDiagnosticsLauncher? HotkeyDiagnostics { get; init; }

    public IVoiceActivityDetector? VoiceActivityDetector { get; init; }

    public IChatSessionStore? ChatSessionStore { get; init; }

    public ILlmModelDiscoveryService? LlmModelDiscoveryService { get; init; }

    public ICodexRuntimeManager? CodexRuntimeManager { get; init; }

    public ISecretStore? SecretStore { get; init; }

    public HttpMessageHandler? HttpMessageHandler { get; init; }

    public ICliProviderDetector? CliProviderDetector { get; init; }

    public IMobalyticsBuildFetcher? MobalyticsBuildFetcher { get; init; }

    public IGamePackStore? GamePackStore { get; init; }

    public GamePackImporter? GamePackImporter { get; init; }

    public GamePackRuntimeCoordinator? GamePackRuntimeCoordinator { get; init; }

    public IAppUpdateService? AppUpdateService { get; init; }

    public Action? RequestAppShutdown { get; init; }

    public Action<Uri>? OpenExternalUri { get; init; }
}

/// <summary>
/// Owns the full application composition: config, logging, memory, speech,
/// loopback RPC, hotkeys, orchestrator, child ViewModels, shell, and shutdown.
/// Construction is light so the WPF window can show immediately; model loading
/// and warmup run on a background thread via <see cref="StartAsync"/>.
/// </summary>
public sealed class AppHost : IAsyncDisposable, IDisposable
{
    // Batch K Wave 1A: Path of Building 2 integration is parked by default.
    // The parser and service stay compiled and testable behind the dependency seam.
    private static readonly bool EnablePob2Integration = false;

    private static readonly string[] ApiKeySecretKeys =
    [
        SecretKeys.GeminiApiKey,
        SecretKeys.OpenAiApiKey,
        SecretKeys.OpenRouterApiKey,
        SecretKeys.LocalApiKey,
    ];

    public static readonly TimeSpan StartupCancelShutdownTimeout = TimeSpan.FromMilliseconds(1500);
    public static readonly TimeSpan HotkeyJoinShutdownTimeout = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan HotkeyDrainShutdownTimeout = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan PollerStopShutdownTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan OrchestratorCloseShutdownTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan LlmFallbackCloseShutdownTimeout = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan RpcStopShutdownTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan UiDisposalShutdownTimeout = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan TotalShutdownBudget =
        StartupCancelShutdownTimeout
        + HotkeyJoinShutdownTimeout
        + HotkeyDrainShutdownTimeout
        + PollerStopShutdownTimeout
        + OrchestratorCloseShutdownTimeout
        + LlmFallbackCloseShutdownTimeout
        + RpcStopShutdownTimeout
        + UiDisposalShutdownTimeout
        + UiDisposalShutdownTimeout
        + UiDisposalShutdownTimeout
        + UiDisposalShutdownTimeout
        + SettingsServiceAdapter.WarmupShutdownTimeout;

    private readonly CharacterViewModel _character;
    private readonly ToastService _toasts;
    private readonly IClipboardWatcher _clipboardWatcher;
    private readonly ClipboardAutoStageController _clipboardAutoStage;
    private readonly IPob2BuildService _pob2BuildService;
    private readonly OnboardingViewModel _onboarding;
    private readonly bool _freshOnboarding;
    private bool _pendingPersonalizeAfterOnboarding;
    private readonly IDisposable? _profileSubscription;
    private readonly bool _ownsLogger;
    private readonly bool _ownsRpcServer;
    private readonly bool _ownsUpdateService;
    private readonly bool _ownsZonosModelManager;
    private Action<TtsEngineStateChange>? _ttsStateChangedHandler;
    private SwitchableTextToSpeech? _switchableTts;
    private readonly IGameKnowledgeTool? _gameKnowledgeTool;
    private readonly bool _ownsGameKnowledgeTool;
    private readonly IAppUpdateService _updateService;
    private readonly Exception? _initError;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _packRuntimeSyncGate = new(1, 1);
    private long _packRuntimeSyncVersion;
    private readonly object _startGate = new();
    private readonly object _shutdownGate = new();
    private readonly object _dismissStateGate = new();
    private readonly object _ttsEngineStatusGate = new();
    private int _shutdownStarted;
    private readonly Func<CancellationToken, Task>? _prepareCuda;
    private readonly Func<CancellationToken, IProgress<double>?, Task>? _prepareCudaWithProgress;
    private readonly HttpMessageHandler? _httpMessageHandler;
    private readonly ISecretStore _secretStoreForUi;
    private readonly Channel<HotkeyDispatch> _hotkeyChannel = Channel.CreateUnbounded<HotkeyDispatch>(
        new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });
    private Task _hotkeyConsumerTask = Task.CompletedTask;
    private int _hotkeyChannelCompleted;
    private Task? _startTask;
    private Task? _shutdownTask;
    private int _disposed;

    public AppHost(StartupOptions options, AppHostDependencies? dependencies = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        AppHostDependencies deps = dependencies ?? new AppHostDependencies();
        Options = options;

        AppCliArgs cli = options.Args.Count > 0
            ? AppCliArgs.Parse(options.Args)
            : new AppCliArgs
            {
                ConfigPath = options.ConfigPath,
                Profile = options.Profile,
                TestHotkeys = options.TestHotkeys,
                TestHotkeysSeconds = options.TestHotkeysSeconds,
                ListDevices = options.ListDevices,
            };
        string? configOverride = !string.IsNullOrWhiteSpace(options.ConfigPath)
            ? options.ConfigPath
            : cli.ConfigPath;
        string? profileOverride = !string.IsNullOrWhiteSpace(options.Profile)
            ? options.Profile
            : cli.Profile;
        _freshOnboarding = options.FreshOnboarding || cli.FreshOnboarding;

        Logger = deps.Logger ?? new RotatingFileLogger(options.LogDirectory ?? AppPaths.LogsDirectory);
        _ownsLogger = deps.Logger is null;
        LoggerDirectory = Logger.LogDirectory;
        _httpMessageHandler = deps.HttpMessageHandler;
        MobalyticsBuildFetcher = deps.MobalyticsBuildFetcher
            ?? new MobalyticsBuildFetcher(deps.HttpMessageHandler);
        Pob2LinkFetcher = deps.Pob2LinkFetcher
            ?? new Pob2LinkFetcher(deps.HttpMessageHandler);
        Pob2BuildDiscovery = deps.Pob2BuildDiscovery
            ?? new Pob2BuildDiscovery();
        SecretStore = deps.SecretStore ?? new WindowsCredentialSecretStore();
        _secretStoreForUi = new SecretRegisteringStore(SecretStore, this);
        CodexRuntime = deps.CodexRuntimeManager ?? new CodexRuntimeManager(
            runtimeDirectory: AppPaths.CodexRuntimeDirectory,
            logger: Logger);
        RegisterStoredSecrets();

        RepoRootResult repo = ResolveRepository(options.RepositoryRoot, configOverride);
        RepositoryRoot = repo.RepositoryRoot;
        ConfigPath = repo.ConfigPath;
        ConfigDirectory = Path.GetDirectoryName(ConfigPath) ?? RepositoryRoot;
        WindowStateStore = new UiWindowStateStore(ConfigDirectory, new AtomicFileStore(), Logger);

        bool createdFromExample = !File.Exists(ConfigPath)
            && File.Exists(Path.Combine(RepositoryRoot, "config.example.toml"));
        try
        {
            Config = new ConfigLoader(Logger).Load(ConfigPath, createIfMissing: true);
        }
        catch (Exception ex)
        {
            Logger.Error("config", $"Config load failed for {ConfigPath}: {ex.Message}", ex);
            throw;
        }

        Logger.Info("config", $"Config loaded and validated: path={ConfigPath}");
        ProfilesDirectory = ResolveProfilesDirectory(Config, ConfigDirectory);
        var packPathResolver = new SafePackPathResolver();
        var packValidator = new GamePackValidator(pathResolver: packPathResolver);
        GamePackStore = deps.GamePackStore ?? new GamePackStore(
            RepositoryRoot,
            new AtomicFileStore(),
            Logger,
            packValidator);
        GamePackImporter = deps.GamePackImporter ?? new GamePackImporter(
            GamePackStore,
            packValidator,
            new SystemClock(),
            Logger);
        CoachingStore = deps.CoachingStore
            ?? deps.SoulStore?.CoachingStore
            ?? new GameCoachingStore(
                Path.Combine(ProfilesDirectory, "memory"),
                new AtomicFileStore(),
                Logger,
                focusOptionsProvider: ResolveGameCoachingFocusOptions);
        SoulStore = deps.SoulStore ?? new SoulStoreImpl(
            Path.Combine(ConfigDirectory, SoulStoreImpl.FileName),
            new AtomicFileStore(),
            Logger,
            CoachingStore);
        try
        {
            if (SoulStore.EnsureSeeded())
            {
                Logger.Info("memory", $"Seeded {SoulStoreImpl.FileName} from default template at {SoulStore.SoulPath}");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn(
                "memory",
                $"Could not seed {SoulStoreImpl.FileName}; continuing with the in-memory default template",
                ex);
        }

        ResourceLinksStore = deps.ResourceLinksStore ?? new TrustedResourceLinksStore(
            Path.Combine(ProfilesDirectory, "memory"),
            logger: Logger,
            customDefaultTemplateProvider: ResolvePackDefaultResourceLinks);
        foreach (GameProfile profile in Config.Profiles.Values)
        {
            if (!profile.SupportsMemory)
            {
                continue;
            }

            try
            {
                if (ResourceLinksStore.EnsureSeeded(profile.Key, profile.DisplayName))
                {
                    Logger.Info(
                        "memory",
                        $"Seeded {TrustedResourceLinksStore.FileName} for profile '{profile.Key}'");
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn(
                    "memory",
                    $"Could not seed {TrustedResourceLinksStore.FileName} for profile '{profile.Key}'",
                    ex);
            }
        }

        if (deps.GameKnowledgeTool is not null)
        {
            _gameKnowledgeTool = deps.GameKnowledgeTool;
            _ownsGameKnowledgeTool = false;
        }
        else if (deps.Orchestrator is not null)
        {
            _gameKnowledgeTool = null;
            _ownsGameKnowledgeTool = false;
        }
        else
        {
            _gameKnowledgeTool = new Poe2WikiKnowledgeTool();
            _ownsGameKnowledgeTool = true;
        }

        string? wikiIconCacheRoot = (_gameKnowledgeTool as Poe2WikiKnowledgeTool)?.IconCacheDirectory;

        SessionStore = deps.ChatSessionStore ?? new FileChatSessionStore(
            Path.Combine(ProfilesDirectory, ChatSessionPath.SessionsDirectoryName),
            new SystemClock(),
            new AtomicFileStore(),
            Logger,
            wikiIconCacheRoot: wikiIconCacheRoot);
        UiWindowStateLoadResult storedWindowState = WindowStateStore.Load();
        if (!string.IsNullOrWhiteSpace(profileOverride))
        {
            if (!Config.Profiles.ContainsKey(profileOverride))
            {
                string available = string.Join(", ", Config.Profiles.Keys);
                string message = $"Unknown profile '{profileOverride}'. Available profiles: {available}";
                Logger.Error("config", message);
                throw new ArgumentException(message);
            }

            Config.ActiveProfileKey = profileOverride;
        }
        else if (!string.IsNullOrWhiteSpace(storedWindowState.State.ActiveProfile))
        {
            string persistedProfile = storedWindowState.State.ActiveProfile!;
            if (Config.Profiles.ContainsKey(persistedProfile))
            {
                Config.ActiveProfileKey = persistedProfile;
            }
            else
            {
                Logger.Debug(
                    "config",
                    $"Persisted active profile '{persistedProfile}' is not configured; using '{Config.ActiveProfileKey}'");
            }
        }

        Logger.Info(
            "startup",
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"Resolved config={ConfigPath} repository={RepositoryRoot} created_from_example={(createdFromExample ? "true" : "false")} active_profile={Config.ActiveProfileKey} log_dir={Logger.LogDirectory}"));

        SessionWorkdir = string.IsNullOrWhiteSpace(options.SessionWorkdir)
            ? AppPaths.SessionWorkdir
            : Path.GetFullPath(options.SessionWorkdir);
        Dispatcher = deps.Dispatcher ?? ResolveDispatcher();
        ApplyThemeLive(Config.Ui.Theme);
        _toasts = new ToastService(Dispatcher);

        if (Config.Memory.Enabled)
        {
            if (deps.MemoryService is not null)
            {
                Memory = deps.MemoryService;
            }
            else
            {
                try
                {
                    Memory = new MemoryService(
                        Config,
                        acquireLock: true,
                        strictLock: false,
                        logger: Logger,
                        workspaceRoot: RepositoryRoot);
                }
                catch (Exception ex)
                {
                    _initError = ex;
                    Memory = null;
                    Logger.Error("memory", "Failed to initialize memory service", ex);
                }
            }
        }

        EngineStatus engine = SnapshotBuilder.DefaultEngine(Config);
        MemoryView? initialMemory = null;
        HandoffInfo? initialHandoff = null;
        if (Memory is not null)
        {
            try
            {
                GameProfile active = Config.ActiveProfile();
                initialMemory = Memory.View(active.Key);
                initialHandoff = Memory.GetHandoff(active.Key);
            }
            catch (Exception ex)
            {
                Logger.Warn("memory", "Could not load initial memory snapshot", ex);
            }
        }

        UiSnapshot initialSnapshot = SnapshotBuilder.CreateInitial(Config, engine, initialMemory, initialHandoff) with
        {
            Profiles = SnapshotBuilder.ProfileSummaries(Config, GamePackStore),
        };
        Bus = new UiEventBus(
            initialSnapshot,
            logger: Logger,
            wikiIconCacheRoot: wikiIconCacheRoot);

        GamePackRuntime = deps.GamePackRuntimeCoordinator ?? new GamePackRuntimeCoordinator(
            GamePackStore,
            Bus,
            packPathResolver,
            Logger);

        _pob2BuildService = deps.Pob2BuildService
            ?? new Backseat.Core.Poe2.Pob2BuildService(
                ProfilesDirectory,
                new AtomicFileStore(),
                Logger,
                linkFetcher: Pob2LinkFetcher,
                snapshotReconciler: (profileKey, snapshot) =>
                    Memory is not null && Config.Memory.Enabled
                        ? Memory.SyncPob2Snapshot(profileKey, snapshot, snapshot.SyncedAtUtc)
                        : null);
        if (EnablePob2Integration)
        {
            PublishInitialPob2Build();
            ApplyPob2Watch(Config.ActiveProfileKey);
        }

        if (Memory is not null)
        {
            MemoryToken = GenerateMemoryToken();
            Logger.RegisterSecret(MemoryToken);
        }

        IOrchestrator? orchestratorRef = null;
        var rpcEventBus = new OrchestratorRpcEventBus(
            () => orchestratorRef is CopilotOrchestrator copilot ? copilot.ActiveTurnId : null,
            (turnId, label, done) =>
            {
                if (!string.IsNullOrWhiteSpace(turnId))
                {
                    Bus.EmitToolStep(turnId, label, done);
                }
            });

        if (Memory is not null && !string.IsNullOrEmpty(MemoryToken))
        {
            string token = MemoryToken!;
            var rpcApp = new MemoryRpcApp(
                Memory,
                Config,
                token,
                onCompact: async when =>
                {
                    IOrchestrator? orchestrator = orchestratorRef;
                    if (orchestrator is null)
                    {
                        return "skipped";
                    }

                    CompactionReason reason = string.Equals(when, "now", StringComparison.Ordinal)
                        ? CompactionReason.Manual
                        : CompactionReason.Voice;
                    return await orchestrator.RequestCompactionAsync(reason, when).ConfigureAwait(false);
                },
                bus: rpcEventBus,
                logger: Logger,
                soulStore: SoulStore);
            RpcServer = rpcApp.CreateServer(Logger);
            _ownsRpcServer = true;
        }

        ClientLogTracker? clientLogTracker = null;
        if (!deps.DisableClientLog && Config.Poe2.Enabled)
        {
            if (deps.ClientLogTracker is not null)
            {
                clientLogTracker = deps.ClientLogTracker;
            }
            else
            {
                try
                {
                    clientLogTracker = new ClientLogTracker(Config.Poe2.ClientLogPath, logger: Logger);
                }
                catch (Exception ex)
                {
                    Logger.Warn("poe2", "PoE2 Client.txt tracking unavailable; continuing without it", ex);
                }
            }
        }

        ClientLog = clientLogTracker;

        string? locatedMemCli = null;
        if (!string.IsNullOrWhiteSpace(deps.MemCliPath))
        {
            string explicitPath = Path.GetFullPath(deps.MemCliPath);
            if (File.Exists(explicitPath))
            {
                locatedMemCli = explicitPath;
            }
        }

        locatedMemCli ??= MemCliLocator.Locate(RepositoryRoot, baseDirectory: AppContext.BaseDirectory);
        MemCliPath = locatedMemCli;
        if (locatedMemCli is null)
        {
            Logger.Warn(
                "memory",
                "backseat-mem.exe was not found; memory tool setup will fail for agy sessions until it is built.");
        }
        else
        {
            Logger.Info("memory", $"Located backseat-mem helper at {locatedMemCli}");
        }

        Func<GameProfile, string>? pob2ContextProvider = EnablePob2Integration
            ? profile => _pob2BuildService.RenderPromptBlock(
                profile.Key,
                DateTimeOffset.UtcNow,
                clientLogTracker?.Poll().Level)
            : null;
        BackseatAgySetup? agySessionSetup = null;
        if (Memory is not null && !string.IsNullOrEmpty(MemoryToken))
        {
            agySessionSetup = new BackseatAgySetup(
                Memory,
                rpcUrl: () => RpcServer?.BaseUrl ?? string.Empty,
                memToken: MemoryToken!,
                memoryConfig: Config.Memory,
                memCliPath: MemCliPath ?? string.Empty,
                shell: AgyShell.PowerShell,
                denyWritePaths: [RepositoryRoot, ConfigPath, ConfigDirectory],
                liveCharacter: () => LiveCharacterName(clientLogTracker),
                logger: Logger,
                pob2ContextProvider: pob2ContextProvider,
                soulStore: SoulStore,
                resourceLinksStore: ResourceLinksStore,
                packStore: GamePackStore,
                coachingStore: CoachingStore);
        }

        CliSessionSetup CreateCliSessionSetup() => new(
            Memory!,
            rpcUrl: () => RpcServer?.BaseUrl ?? string.Empty,
            memToken: MemoryToken!,
            memoryConfig: Config.Memory,
            memCliPath: MemCliPath ?? string.Empty,
            denyWritePaths: [RepositoryRoot, ConfigPath, ConfigDirectory],
            liveCharacter: () => LiveCharacterName(clientLogTracker),
            logger: Logger,
            pob2ContextProvider: pob2ContextProvider,
            soulStore: SoulStore,
            resourceLinksStore: ResourceLinksStore,
            coachingStore: CoachingStore);

        bool setupErrorSent = false;
        void HandleSetupError(Exception ex)
        {
            if (setupErrorSent)
            {
                return;
            }

            setupErrorSent = true;
            Bus.EmitError(new UiErrorInfo
            {
                Code = "memory_tools_unavailable",
                Title = "Memory tools unavailable",
                Message = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message,
                Hint = "Voice and chat still work. Restart Backseat to retry memory tools.",
                Recoverable = true,
            });
        }

        ILlmBackend CreateProviderBackend(string providerKey)
        {
            string key = LlmProviderCatalog.NormalizeKey(providerKey);
            string providerWorkdir = Path.Combine(SessionWorkdir, key);
            IAgySessionSetup? setup = key == LlmProviderCatalog.Agy
                ? agySessionSetup
                : Memory is not null && !string.IsNullOrEmpty(MemoryToken)
                    ? CreateCliSessionSetup()
                    : null;
            return key switch
            {
                LlmProviderCatalog.Claude => new ClaudeCliBackend(
                    Config.Llm,
                    logger: Logger,
                    workdir: providerWorkdir,
                    sessionSetup: setup),
                LlmProviderCatalog.Codex => new CodexCliBackend(
                    Config.Llm,
                    logger: Logger,
                    workdir: providerWorkdir,
                    sessionSetup: setup,
                    resolveBinary: () => CodexRuntime.ResolveExecutablePath()),
                LlmProviderCatalog.Pi => new PiCliBackend(
                    Config.Llm,
                    logger: Logger,
                    workdir: providerWorkdir,
                    sessionSetup: setup),
                LlmProviderCatalog.Gemini
                    or LlmProviderCatalog.OpenAi
                    or LlmProviderCatalog.OpenRouter
                    or LlmProviderCatalog.Local => CreateHttpApiBackend(key),
                _ => new AgyBackend(
                    Config.Llm,
                    logger: Logger,
                    workdir: SessionWorkdir,
                    sessionSetup: agySessionSetup,
                    onRecycle: reason => orchestratorRef?.HandleBackendRecycle(reason),
                    onSetupError: HandleSetupError),
            };
        }

        if (deps.LlmBackend is not null)
        {
            LlmBackend = deps.LlmBackend;
        }
        else
        {
            LlmBackend = new SwitchableLlmBackend(Config.Llm, CreateProviderBackend, Logger);
        }

        Recorder = deps.Recorder ?? new WasapiRecorder(Config.Audio, Logger);
        Player = deps.Player ?? new WasapiPlayer(Config.Audio, Logger);
        Player.SetVolume(Config.Tts.Volume);
        SpeechToText = deps.SpeechToText ?? new LazySpeechToText(
            _ => new WhisperSpeechToText(Config, Logger),
            Config.Stt.Model,
            NormalizeDevice(Config.Stt.Device),
            _lifetime.Token);
        PocketTtsModelManager = deps.PocketTtsModelManager
            ?? new PocketTtsModelStore(logger: Logger);
        SupertonicModelManager = deps.SupertonicModelManager
            ?? new SupertonicModelStore(logger: Logger);
        if (deps.ZonosModelManager is not null)
        {
            ZonosModelManager = deps.ZonosModelManager;
            _ownsZonosModelManager = false;
        }
        else
        {
            ZonosModelManager = new ZonosModelStore(logger: Logger);
            _ownsZonosModelManager = true;
        }

        SwitchableTextToSpeech? switchableTts = null;
        if (deps.TextToSpeech is not null)
        {
            TextToSpeech = deps.TextToSpeech;
        }
        else
        {
            switchableTts = deps.SwitchableTextToSpeechFactory is not null
                ? deps.SwitchableTextToSpeechFactory(
                    Config,
                    PocketTtsModelManager,
                    SupertonicModelManager,
                    ZonosModelManager)
                : new SwitchableTextToSpeech(
                    Config,
                    kokoroFactory: () => new KokoroTextToSpeech(Config, Logger, autoInstallCudnn: false),
                    pocketFactory: () => new PocketTextToSpeech(Config, PocketTtsModelManager, Logger),
                    logger: Logger,
                    pocketModelManager: PocketTtsModelManager,
                    supertonicFactory: () => new SupertonicTextToSpeech(Config, SupertonicModelManager, Logger),
                    supertonicModelManager: SupertonicModelManager,
                    zonosFactory: deps.ZonosTextToSpeech is not null
                        ? () => deps.ZonosTextToSpeech
                        : () =>
                        {
                            var zonosOptions = new ZonosServerOptions(
                                modelsDirectory: ZonosModelManager.ModelsDirectory,
                                serverExecutablePath: ZonosModelManager.ServerExecutablePath,
                                computeMode: Config.Tts.ZonosUseGpu
                                    ? ZonosComputeMode.CudaWithCpuFallback
                                    : ZonosComputeMode.CpuOnly,
                                idleUnloadTimeout: TimeSpan.FromMinutes(
                                    TtsEngineCatalog.NormalizeZonosIdleUnloadMinutes(Config.Tts.ZonosIdleUnloadMinutes)));
                            ZonosServerProcessManager processManager = deps.ZonosProcessManager
                                ?? new ZonosServerProcessManager(zonosOptions, logger: Logger);
                            return new ZonosTextToSpeech(
                                zonosOptions,
                                ZonosModelManager as ZonosModelStore,
                                processManager,
                                logger: Logger,
                                defaultVoice: TtsEngineCatalog.NormalizeZonosVoice(Config.Tts.ZonosVoice),
                                defaultSpeed: Config.Tts.Speed,
                                ownsProcessManager: deps.ZonosProcessManager is null);
                        },
                    zonosModelManager: ZonosModelManager,
                    ownsZonosInstance: deps.ZonosTextToSpeech is null);
            TextToSpeech = switchableTts;
        }

        if (!deps.DisableChimes)
        {
            if (deps.Chimes is not null)
            {
                Chimes = deps.Chimes;
            }
            else
            {
                try
                {
                    Chimes = new ChimePlayer(Config.Audio, Player, Logger);
                }
                catch (Exception ex)
                {
                    Logger.Warn("audio", "Audio cues unavailable; continuing without chimes", ex);
                }
            }
        }

        ScreenCapture = deps.ScreenCapture ?? new ScreenCaptureService();
        Clipboard = deps.Clipboard ?? new ClipboardWin32();
        VoiceActivityDetector = deps.VoiceActivityDetector ?? new SileroVoiceActivityDetector(logger: Logger);

        if (deps.Orchestrator is not null)
        {
            Orchestrator = deps.Orchestrator;
        }
        else
        {
            Orchestrator = new CopilotOrchestrator(
                Config,
                SpeechToText,
                TextToSpeech,
                LlmBackend,
                Recorder,
                Player,
                ScreenCapture,
                Clipboard,
                chimes: Chimes,
                memory: Memory,
                eventSink: Bus,
                clientLog: clientLogTracker,
                gearLockerFactory: path => new GearLocker(path),
                logger: Logger,
                imageImporter: new ImageCodecImporter(Logger),
                vad: VoiceActivityDetector,
                sessions: SessionStore,
                pob2BuildService: _pob2BuildService,
                soulStore: SoulStore,
                resourceLinksStore: ResourceLinksStore,
                packRuntime: GamePackRuntime,
                briefPolisher: deps.PlaythroughBriefPolisher,
                tradeLinkBuilder: deps.TradeLinkBuilder,
                gameKnowledgeTool: _gameKnowledgeTool,
                coachingStore: CoachingStore);
        }

        orchestratorRef = Orchestrator;
        if (EnablePob2Integration)
        {
            _pob2BuildService.SnapshotChanged += HandlePob2SnapshotChanged;
        }

        _profileSubscription = Bus.Subscribe(HandleHostBusEvent);

        _clipboardWatcher = deps.ClipboardWatcher ?? new ClipboardWatcherService(Logger);
        IClock clock = new SystemClock();
        _clipboardAutoStage = new ClipboardAutoStageController(
            Config,
            Clipboard,
            Orchestrator,
            _clipboardWatcher,
            Clipboard as IClipboardWriteNotifier,
            clock,
            Logger,
            extraWatcherDemand: IsGearAutoCaptureWatcherDemandOpen,
            packRuntime: GamePackRuntime);

        Hotkeys = deps.Hotkeys ?? new HotkeyListenerService(Config.Hotkeys, logger: Logger);
        Hotkeys.PttReceived += evt => EnqueueOrchestratorEvent(
            () => Orchestrator.HandlePttAsync(evt),
            "PTT");
        Hotkeys.ActionReceived += HandleKeyboardActionReceived;
        ControllerHotkeys = deps.ControllerHotkeys
            ?? new ControllerHotkeyService(Config.ControllerHotkeys, logger: Logger);
        ControllerHotkeys.PttReceived += HandleControllerPttReceived;
        ControllerHotkeys.ActionReceived += HandleControllerActionReceived;
        _hotkeyConsumerTask = Task.Run(ProcessHotkeyEventsAsync);

        var configService = new ConfigService(ConfigPath, Config, new AtomicFileStore(), Logger);
        SettingsViewModel? settingsVmRef = null;
        Func<string, CancellationToken, Task>? onTtsEngineChanged = null;
        Func<bool, int, CancellationToken, Task>? onZonosOptionsChanged = null;
        if (switchableTts is not null)
        {
            SwitchableTextToSpeech engineSwitch = switchableTts;
            _switchableTts = engineSwitch;
            _ttsStateChangedHandler = _ =>
            {
                RefreshTtsEngineStatus(engineSwitch);
                ScheduleSettingsTtsStatusRefresh(settingsVmRef);
            };
            engineSwitch.StateChanged += _ttsStateChangedHandler;
            onTtsEngineChanged = async (engineKey, ct) =>
            {
                await engineSwitch.SwitchEngineAsync(engineKey, ct).ConfigureAwait(false);
                RefreshTtsEngineStatus(engineSwitch);
                ScheduleSettingsTtsStatusRefresh(settingsVmRef);
            };
            onZonosOptionsChanged = async (useGpu, idleUnloadMinutes, ct) =>
            {
                await engineSwitch.ReconfigureZonosAsync(useGpu, idleUnloadMinutes, ct).ConfigureAwait(false);
                RefreshTtsEngineStatus(engineSwitch);
            };
        }

        Settings = new SettingsServiceAdapter(
            configService,
            Bus,
            Hotkeys,
            Logger,
            Orchestrator,
            vad: VoiceActivityDetector,
            onAutoStageConfigChanged: () => _clipboardAutoStage.NotifyConfigChanged(),
            onPob2PathChanged: HandlePob2PathChanged,
            onTtsEngineChanged: onTtsEngineChanged,
            onThemeChanged: ApplyThemeLive,
            controllerHotkeys: ControllerHotkeys,
            onZonosOptionsChanged: onZonosOptionsChanged,
            player: Player);

        var guideStore = new GuideStore(
            RepositoryRoot,
            key => Config.Profiles.TryGetValue(key, out GameProfile? profile) ? profile : null,
            atomicFileStore: new AtomicFileStore(),
            clock: new SystemClock(),
            onPromptUpdated: (key, content) => Orchestrator.ReloadProfilePromptAsync(key, content),
            logger: Logger);
        Guides = guideStore;

        Profiles = new ProfileDocumentService(
            Config,
            Orchestrator,
            guideStore,
            RepositoryRoot,
            new AtomicFileStore(),
            Logger);
        ProfileManager = new ProfileManagerService(
            configService,
            Orchestrator,
            RepositoryRoot,
            memory: Memory,
            guides: guideStore,
            sink: Bus,
            fileStore: new AtomicFileStore(),
            logger: Logger,
            packStore: GamePackStore,
            resourceLinksStore: ResourceLinksStore);

        AudioDevices = deps.AudioDeviceService ?? new WasapiDeviceService(Logger);
        Func<string, string, string, double, CancellationToken, SpeechPcm>? previewSynthesizeWithEngine =
            null;
        if (switchableTts is not null)
        {
            previewSynthesizeWithEngine = switchableTts.SynthesizeWithEngine;
        }

        AudioTestService = deps.AudioTestService
            ?? new Backseat.Windows.Audio.AudioTestService(
                Logger,
                textToSpeech: TextToSpeech,
                vad: VoiceActivityDetector,
                synthesizeWithEngine: previewSynthesizeWithEngine);
        VoicePreviewService = deps.VoicePreviewService ?? AudioTestService as IVoicePreviewService;
        VoiceCatalog = deps.VoiceCatalog ?? new KokoroVoiceCatalog();
        HotkeyDiagnostics = deps.HotkeyDiagnostics ?? new HotkeyDiagnosticsLauncher(Logger);
        LlmModelDiscovery = deps.LlmModelDiscoveryService
            ?? new LlmModelDiscoveryService(Config.Llm, Logger, secretStore: SecretStore);
        ICliProviderDetector providerDetector = deps.CliProviderDetector
            ?? new CliProviderDetector(resolveBinary: ResolveCliBinary);
        ProviderDetector = providerDetector;
        ShellViewModel? shellRef = null;
        var onboardingPackImport = new PackImportViewModel(
            importer: GamePackImporter,
            packStore: GamePackStore,
            profileManager: ProfileManager,
            runtimeCoordinator: GamePackRuntime,
            dispatcher: Dispatcher,
            toasts: _toasts,
            onPackRuntimeChanged: NotifyPackRuntimeChanged);
        OnboardingGameStepViewModel? gameStepSlot = null;
        var gameStep = new OnboardingGameStepViewModel(
            discoverClientLog: () => ClientLogDiscovery.DiscoverClientLog(),
            importGuideFileAsync: (path, ct) => ImportOnboardingGuideFileAsync(gameStepSlot, path, ct),
            downloadMobalyticsGuideAsync: (url, ct) => DownloadOnboardingMobalyticsGuideAsync(gameStepSlot, url, ct),
            createCustomGameAsync: CreateOnboardingCustomGameAsync,
            applySettingsAsync: ApplyOnboardingGameSettingsAsync,
            openExternalUrl: OpenOnboardingExternalUrl,
            dispatcher: Dispatcher,
            packImport: onboardingPackImport,
            onPackProfileImported: SwitchProfileAfterPackImport);
        gameStepSlot = gameStep;
        var voiceStep = new OnboardingVoiceStepViewModel(
            audioDevices: AudioDevices,
            audioTest: AudioTestService,
            voicePreview: VoicePreviewService,
            pocketModels: PocketTtsModelManager,
            supertonicModels: SupertonicModelManager,
            applySettingsAsync: ApplyOnboardingVoiceSettingsAsync,
            dispatcher: Dispatcher);
        var controlsStep = new OnboardingControlsStepViewModel(
            controllerHotkeys: ControllerHotkeys,
            applySettingsAsync: ApplyOnboardingControlsSettingsAsync,
            dispatcher: Dispatcher);
        gameStep.LoadFromConfig(Config);
        voiceStep.LoadFromConfig(Config);
        controlsStep.LoadFromConfig(Config);
        var onboardingVm = new OnboardingViewModel(
            codexRuntime: CodexRuntime,
            secretStore: _secretStoreForUi,
            testApiKeyAsync: TestOnboardingApiKeyAsync,
            testLocalServerAsync: TestOnboardingLocalServerAsync,
            detectClisAsync: DetectOnboardingClisAsync,
            isReentry: false,
            gameStep: gameStep,
            voiceStep: voiceStep,
            controlsStep: controlsStep,
            onFullWizardCompleted: () =>
            {
                _pendingPersonalizeAfterOnboarding = false;
                PersistOnboardingState(static state => state with
                {
                    OnboardingCompleted = true,
                    OnboardingDismissed = false,
                    OnboardingVersion = 2,
                });
            },
            isAiOnlyReentry: false,
            onCompleteAndPersonalize: () =>
            {
                _pendingPersonalizeAfterOnboarding = true;
                PersistOnboardingState(static state => state with
                {
                    OnboardingCompleted = true,
                    OnboardingDismissed = false,
                    OnboardingVersion = 2,
                });
            });
        _onboarding = onboardingVm;

        void OpenOnboardingWizard()
        {
            onboardingVm.PrepareForAiOnlyReentry();
            shellRef?.ShowOnboarding(onboardingVm);
        }

        void OpenFullOnboardingWizard()
        {
            bool aiConnected = HasSavedApiKey() || HasDetectedCliProvider();
            onboardingVm.PrepareForFullReentry(
                Config,
                aiConnected,
                FormatOnboardingAiProviderLabel(Config.Llm.Provider),
                Config.Llm.Model);
            shellRef?.ShowOnboarding(onboardingVm);
            _ = RefreshOnboardingVoiceDevicesAsync(onboardingVm.VoiceStep);
        }

        if (clientLogTracker is not null)
        {
            ClientLogPoller = new ClientLogPoller(
                clientLogTracker,
                Bus,
                intervalSeconds: 2.0,
                initialSnapshot: Bus.Snapshot.ClientLog,
                logger: Logger);
        }

        Action<Uri> openTrade2Uri = deps.OpenExternalUri is { } customTradeOpener
            ? uri =>
            {
                if (!Poe2TradeLinkBuilder.IsAllowedTrade2Uri(uri))
                {
                    Logger.Warn("trade2", $"Blocked non-allowlisted Trade2 external URL: {uri?.OriginalString}");
                    return;
                }

                customTradeOpener(uri);
            }
            : OpenTrade2ExternalUri;

        Action<Uri> openWikiUri = deps.OpenExternalUri is { } customWikiOpener
            ? uri =>
            {
                if (!Poe2WikiNetworkGuard.IsAllowedWikiPageUri(uri))
                {
                    Logger.Warn("wiki", $"Blocked non-allowlisted PoE2 wiki external URL: {uri?.OriginalString}");
                    _toasts.ShowError("Blocked invalid poe2wiki.net link.");
                    return;
                }

                customWikiOpener(uri);
            }
            : OpenWikiExternalUri;

        var liveVm = new LiveViewModel(
            Dispatcher,
            _toasts,
            Orchestrator,
            Memory,
            Clipboard,
            onNavigateCharacterNotes: () => shellRef?.ShowCharacterNotes(),
            onNavigateCharacterGearSlot: slot => shellRef?.ShowCharacterGearSlot(slot),
            onNavigateGuides: () => shellRef?.ShowGuides(),
            profileDocuments: Profiles,
            supportsCompaction: () => LlmBackend.SupportsCompaction,
            configService: Settings,
            chatSessions: SessionStore,
            stageMatcher: new BuildStageMatcher(),
            gearDiffCalculator: new GearDiffCalculator(),
            modelDiscovery: LlmModelDiscovery,
            isPlayerProfilePromptDismissed: IsPlayerProfilePromptDismissed,
            onDismissPlayerProfilePrompt: DismissPlayerProfilePrompt,
            initialCompanionWidth: storedWindowState.State.CompanionWidth,
            onCompanionWidthChanged: SaveCompanionWidth,
            createQuickGame: QuickAddGameAsync,
            resourceLinksStore: ResourceLinksStore,
            firstRunHintsDismissed: storedWindowState.State.FirstRunHintsDismissed,
            onFirstRunHintsDismissed: DismissFirstRunHints,
            soulStore: SoulStore,
            packStore: GamePackStore,
            packRuntime: GamePackRuntime,
            openExternalUri: openTrade2Uri,
            openWikiExternalUri: openWikiUri,
            wikiIconCacheRoot: wikiIconCacheRoot);
        var guidesVm = new GuidesViewModel(
            Dispatcher,
            _toasts,
            Profiles,
            guideStore);
        var pob2BuildVm = new Pob2BuildViewModel(
            _pob2BuildService,
            profileKey: Config.ActiveProfileKey,
            clock: clock,
            buildDiscovery: Pob2BuildDiscovery,
            memory: Memory);
        var characterVm = new CharacterViewModel(
            Dispatcher,
            _toasts,
            Orchestrator,
            Memory,
            Clipboard,
            Bus,
            pob2Build: pob2BuildVm,
            soulStore: SoulStore,
            guidesViewModel: guidesVm,
            clipboardWatcher: _clipboardWatcher,
            clipboardWriteNotifier: Clipboard as IClipboardWriteNotifier,
            onGearAutoCaptureStateChanged: () => _clipboardAutoStage.NotifyConfigChanged(),
            clock: clock);
        _updateService = deps.AppUpdateService ?? new AppUpdateService(
            currentVersionOverride: SemVer.GetCurrentAppVersion(typeof(AppHost).Assembly));
        _ownsUpdateService = deps.AppUpdateService is null;
        Action requestAppShutdown = deps.RequestAppShutdown ?? RequestDefaultAppShutdown;

        var settingsVm = new SettingsViewModel(
            Dispatcher,
            _toasts,
            Settings,
            AudioDevices,
            audioTest: AudioTestService,
            hotkeyDiagnostics: HotkeyDiagnostics,
            voicePreview: VoicePreviewService,
            voiceCatalog: VoiceCatalog,
            vad: VoiceActivityDetector,
            profileManager: ProfileManager,
            providerDetector: providerDetector,
            modelDiscovery: LlmModelDiscovery,
            soulStore: SoulStore,
            pocketTtsModelManager: PocketTtsModelManager,
            supertonicModelManager: SupertonicModelManager,
            zonosModelManager: ZonosModelManager,
            resourceLinksStore: ResourceLinksStore,
            controllerHotkeys: ControllerHotkeys,
            codexRuntime: CodexRuntime,
            secretStore: _secretStoreForUi,
            testHttpApiConnectionAsync: (providerKey, apiKey, ct) =>
                TestHttpApiConnectionAsync(
                    providerKey,
                    string.IsNullOrWhiteSpace(apiKey) ? null : apiKey,
                    ct),
            openOnboardingWizard: OpenOnboardingWizard,
            openFullOnboarding: OpenFullOnboardingWizard,
            gamePackStore: GamePackStore,
            gamePackImporter: GamePackImporter,
            gamePackRuntime: GamePackRuntime,
            onPackRuntimeChanged: NotifyPackRuntimeChanged,
            updateService: _updateService,
            requestAppShutdown: requestAppShutdown,
            openExternalUri: deps.OpenExternalUri,
            clock: clock,
            copyToClipboard: text => Clipboard.WriteText(text),
            orchestrator: Orchestrator);
        settingsVmRef = settingsVm;
        shellRef = new ShellViewModel(
            Dispatcher,
            _toasts,
            Orchestrator,
            Settings,
            Profiles,
            guideStore,
            AudioDevices,
            Clipboard,
            Memory,
            liveVm,
            characterVm,
            guidesVm,
            settingsVm,
            events: Bus,
            onDismissPlayerProfilePrompt: DismissPlayerProfilePrompt,
            createQuickGame: QuickAddGameAsync,
            onboarding: onboardingVm);
        Shell = shellRef;
        WireOnboarding(onboardingVm);
        if (ShouldShowOnboarding())
        {
            if (gameStep.IsPoe2Selected)
            {
                gameStep.AutoStageCopiedItems = true;
                controlsStep.UpdateAutoStageHint(true);
            }

            Shell.ShowOnboarding(onboardingVm);
        }

        settingsVm.ClearChatCommand = liveVm.ResetSessionCommand;
        settingsVm.CompactNowCommand = liveVm.CompactCommand;
        _character = characterVm;
        BeginModelDiscovery(providerDetector);

        _prepareCuda = deps.PrepareCuda;
        _prepareCudaWithProgress = deps.PrepareCuda is null
            ? (ct, progress) => PrepareCudaRuntimeAsync(Config, Logger, deps, ct, progress)
            : null;
    }

    public StartupOptions Options { get; }

    public string RepositoryRoot { get; }

    public string ConfigPath { get; }

    public string ConfigDirectory { get; }

    public string ProfilesDirectory { get; }

    public IChatSessionStore SessionStore { get; }

    public IMobalyticsBuildFetcher MobalyticsBuildFetcher { get; }

    public IGamePackStore GamePackStore { get; }

    public GamePackImporter GamePackImporter { get; }

    public GamePackRuntimeCoordinator GamePackRuntime { get; }

    public IPob2LinkFetcher Pob2LinkFetcher { get; }

    public IPob2BuildDiscovery Pob2BuildDiscovery { get; }

    public ICodexRuntimeManager CodexRuntime { get; }

    public ISecretStore SecretStore { get; }

    public ICliProviderDetector ProviderDetector { get; }

    public UiWindowStateStore WindowStateStore { get; }

    public string LoggerDirectory { get; }

    public AppConfig Config { get; }

    public RotatingFileLogger Logger { get; }

    public IUiDispatcher Dispatcher { get; }

    public UiEventBus Bus { get; }

    public ShellViewModel Shell { get; }

    public OnboardingViewModel Onboarding => _onboarding;

    private void RegisterSecretValue(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return;
        }

        string trimmed = secret.Trim();
        Logger.RegisterSecret(trimmed);
        SecretRedactor.Shared.RegisterSecret(trimmed);
    }

    private void RegisterStoredSecrets()
    {
        foreach (string key in ApiKeySecretKeys)
        {
            try
            {
                RegisterSecretValue(SecretStore.GetSecret(key));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn(
                    "security",
                    $"Could not read stored API key '{key}': {SecretRedactor.Shared.Redact(ex.Message)}");
            }
        }
    }

    private string? ReadStoredApiKey(string providerKey)
    {
        if (!LlmProviderCatalog.IsHttpApiProvider(providerKey)
            && !LlmProviderCatalog.IsLocalProvider(providerKey))
        {
            return null;
        }

        try
        {
            return SecretStore.GetSecret(SecretKeys.ForLlmProvider(providerKey));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn(
                "security",
                $"Could not read stored API key for '{providerKey}': {SecretRedactor.Shared.Redact(ex.Message)}");
            return null;
        }
    }

    private IHttpLlmBackend CreateHttpApiBackend(string providerKey)
    {
        string key = LlmProviderCatalog.NormalizeKey(providerKey);
        if (string.Equals(key, LlmProviderCatalog.OpenAi, StringComparison.Ordinal)
            || string.Equals(key, LlmProviderCatalog.OpenRouter, StringComparison.Ordinal)
            || string.Equals(key, LlmProviderCatalog.Local, StringComparison.Ordinal))
        {
            return new OpenAiCompatibleBackend(
                Config.Llm,
                SecretStore,
                key,
                _httpMessageHandler,
                Logger,
                Memory,
                Config.Memory,
                SoulStore,
                ResourceLinksStore,
                coachingStore: CoachingStore);
        }

        return new GeminiApiBackend(
            Config.Llm,
            SecretStore,
            _httpMessageHandler,
            Logger,
            Memory,
            Config.Memory,
            SoulStore,
            ResourceLinksStore,
            coachingStore: CoachingStore);
    }

    private async Task<HttpConnectionTestResult> TestHttpApiConnectionAsync(
        string providerKey,
        string? overrideApiKey,
        CancellationToken ct)
    {
        string key = LlmProviderCatalog.NormalizeKey(providerKey);
        if (!LlmProviderCatalog.IsHttpApiProvider(key)
            && !LlmProviderCatalog.IsLocalProvider(key))
        {
            return new HttpConnectionTestResult(
                false,
                "That provider does not use an API key.",
                [],
                "unsupported_provider",
                "Choose Google Gemini, OpenAI, OpenRouter, or Local LLM.");
        }

        string? keyToRegister = string.IsNullOrWhiteSpace(overrideApiKey)
            ? ReadStoredApiKey(key)
            : overrideApiKey;
        RegisterSecretValue(keyToRegister);

        IHttpLlmBackend backend = CreateHttpApiBackend(key);
        try
        {
            return await backend.TestConnectionAsync(overrideApiKey, ct).ConfigureAwait(false);
        }
        finally
        {
            await backend.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<OnboardingApiKeyTestResult> TestOnboardingApiKeyAsync(
        string providerKey,
        string apiKey,
        CancellationToken ct)
    {
        HttpConnectionTestResult result = await TestHttpApiConnectionAsync(providerKey, apiKey, ct)
            .ConfigureAwait(false);
        List<string> models = result.Models
            .Select(static model => model.Id)
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .ToList();
        return new OnboardingApiKeyTestResult(
            result.Ok,
            result.Summary,
            models,
            result.FriendlyHint);
    }

    private async Task<OnboardingApiKeyTestResult> TestOnboardingLocalServerAsync(
        string baseUrl,
        CancellationToken ct)
    {
        string validated;
        try
        {
            validated = ConfigValidator.ValidateLocalApiBaseUrlValue(baseUrl);
        }
        catch (ConfigValidationException ex)
        {
            return new OnboardingApiKeyTestResult(
                false,
                ex.Message,
                [],
                "Use a loopback URL such as http://localhost:11434/v1 or http://localhost:1234/v1.");
        }

        if (validated.Length == 0)
        {
            validated = LlmProviderCatalog.LocalDefaultBaseEndpoint;
        }

        string? storedKey = null;
        try
        {
            storedKey = SecretStore.GetSecret(SecretKeys.LocalApiKey);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("onboarding", $"Could not read the optional local API key: {SecretRedactor.Shared.Redact(ex.Message)}");
        }

        RegisterSecretValue(storedKey);
        var localConfig = new LlmConfig
        {
            Provider = LlmProviderCatalog.Local,
            ApiBaseUrl = validated,
        };
        var backend = new OpenAiCompatibleBackend(
            localConfig,
            SecretStore,
            LlmProviderCatalog.Local,
            _httpMessageHandler,
            Logger);
        try
        {
            HttpConnectionTestResult result = await backend
                .TestConnectionAsync(storedKey, ct)
                .ConfigureAwait(false);
            List<string> models = result.Models
                .Select(static model => model.Id)
                .Where(static id => !string.IsNullOrWhiteSpace(id))
                .ToList();
            return new OnboardingApiKeyTestResult(
                result.Ok,
                result.Summary,
                models,
                result.FriendlyHint);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new OnboardingApiKeyTestResult(
                false,
                SecretRedactor.Shared.Redact(ex.Message),
                [],
                "Start Ollama or LM Studio and check the server URL, then try again.");
        }
        finally
        {
            await backend.DisposeAsync().ConfigureAwait(false);
        }
    }

    private string? ResolveCliBinary(string binaryName)
    {
        if (string.Equals(binaryName, LlmProviderCatalog.Codex, StringComparison.OrdinalIgnoreCase))
        {
            string? codex = TryResolveCodexRuntimePath();
            if (!string.IsNullOrWhiteSpace(codex))
            {
                return codex;
            }
        }

        return CliBinaryResolver.Resolve(binaryName);
    }

    private string? TryResolveCodexRuntimePath()
    {
        try
        {
            string? path = CodexRuntime.ResolveExecutablePath();
            return string.IsNullOrWhiteSpace(path) ? null : path.Trim();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("llm", "Codex executable lookup failed while detecting installed assistants", ex);
            return null;
        }
    }

    private Task<IReadOnlyList<DetectedCliProvider>> DetectOnboardingClisAsync(CancellationToken ct)
    {
        return Task.Run<IReadOnlyList<DetectedCliProvider>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            string? managedCodexPath = TryResolveCodexRuntimePath();
            var results = new List<DetectedCliProvider>();
            bool sawCodex = false;
            foreach (ProviderAvailability availability in ProviderDetector.DetectAll())
            {
                ct.ThrowIfCancellationRequested();
                if (!availability.Installed
                    || !LlmProviderCatalog.IsCliProvider(availability.Provider))
                {
                    continue;
                }

                if (string.Equals(
                        availability.Provider,
                        LlmProviderCatalog.Codex,
                        StringComparison.Ordinal))
                {
                    sawCodex = true;
                }

                string sourceLabel = "Installed";
                if (string.Equals(
                        availability.Provider,
                        LlmProviderCatalog.Codex,
                        StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(managedCodexPath)
                    && PathsEqual(availability.ResolvedPath, managedCodexPath))
                {
                    sourceLabel = "Installed (Backseat managed)";
                }

                results.Add(new DetectedCliProvider(
                    availability.Provider,
                    availability.Label,
                    availability.ResolvedPath,
                    LlmProviderCatalog.DefaultModelFor(availability.Provider),
                    sourceLabel));
            }

            if (!sawCodex
                && !string.IsNullOrWhiteSpace(managedCodexPath)
                && File.Exists(managedCodexPath))
            {
                LlmProviderProfile codexProfile = LlmProviderCatalog.ProfileFor(LlmProviderCatalog.Codex);
                string sourceLabel = PathsEqual(managedCodexPath, AppPaths.CodexExecutablePath)
                    ? "Installed (Backseat managed)"
                    : "Installed";
                results.Add(new DetectedCliProvider(
                    codexProfile.Key,
                    codexProfile.DisplayName,
                    managedCodexPath,
                    codexProfile.DefaultModel,
                    sourceLabel));
            }

            return results;
        }, ct);
    }

    private static bool PathsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        try
        {
            StringComparison comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return string.Equals(
                Path.GetFullPath(left.Trim()),
                Path.GetFullPath(right.Trim()),
                comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private bool HasDetectedCliProvider()
    {
        foreach (ProviderAvailability availability in ProviderDetector.DetectAll())
        {
            if (availability.Installed && LlmProviderCatalog.IsCliProvider(availability.Provider))
            {
                return true;
            }
        }

        string? codexPath = TryResolveCodexRuntimePath();
        return !string.IsNullOrWhiteSpace(codexPath) && File.Exists(codexPath);
    }

    private bool HasSavedApiKey()
    {
        foreach (string key in ApiKeySecretKeys)
        {
            try
            {
                if (SecretStore.HasSecret(key))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn(
                    "security",
                    $"Could not check stored API key '{key}': {SecretRedactor.Shared.Redact(ex.Message)}");
            }
        }

        return false;
    }

    private bool ShouldShowOnboarding()
    {
        if (_freshOnboarding)
        {
            return true;
        }

        UiWindowState state = WindowStateStore.Load().State;
        if (state.OnboardingCompleted || state.OnboardingDismissed)
        {
            return false;
        }

        if (HasDetectedCliProvider())
        {
            return false;
        }

        return !HasSavedApiKey();
    }

    private void WireOnboarding(OnboardingViewModel onboarding)
    {
        onboarding.ProviderSelected += (providerKey, preferredModel) =>
            ApplyOnboardingProviderSelection(providerKey, preferredModel, onboarding.SelectedLocalBaseUrl);
        onboarding.OnboardingFinished += (_, _) =>
        {
            PersistOnboardingState(static state => state with
            {
                OnboardingCompleted = true,
                OnboardingDismissed = false,
                OnboardingVersion = 2,
            });
            Shell.HideOnboarding();
            if (_pendingPersonalizeAfterOnboarding)
            {
                _pendingPersonalizeAfterOnboarding = false;
                Shell.ShowLive();
                TriggerPostOnboardingPersonalize();
            }
        };
        onboarding.OnboardingSkipped += (_, _) =>
        {
            _pendingPersonalizeAfterOnboarding = false;
            PersistOnboardingState(static state => state with { OnboardingDismissed = true });
            Shell.HideOnboarding();
        };
    }

    private void TriggerPostOnboardingPersonalize()
    {
        LiveViewModel live = Shell.Live;
        if (!live.StartPlayerProfileInterviewCommand.CanExecute(null))
        {
            Logger.Warn(
                "onboarding",
                $"Skipped auto-starting player profile interview because Live command is unavailable (state={live.State}, supportsMemory={live.SupportsMemory}).");
            return;
        }

        _ = live.StartPlayerProfileInterviewCommand.ExecuteAsync();
    }

    private void ApplyOnboardingProviderSelection(
        string providerKey,
        string? preferredModel,
        string? localBaseUrl = null)
    {
        string normalized = LlmProviderCatalog.NormalizeKey(providerKey);
        if (!LlmProviderCatalog.IsKnown(normalized))
        {
            Logger.Warn("onboarding", $"Ignoring unknown onboarding provider '{providerKey}'");
            return;
        }

        string model = string.IsNullOrWhiteSpace(preferredModel)
            ? LlmProviderCatalog.DefaultModelFor(normalized)
            : preferredModel.Trim();
        PersistOnboardingState(state => state with
        {
            OnboardingCompleted = true,
            LastSelectedOnboardingPath = normalized,
        });

        if (LlmProviderCatalog.IsHttpApiProvider(normalized))
        {
            RegisterSecretValue(ReadStoredApiKey(normalized));
        }

        try
        {
            string? apiBaseUrlPatch = null;
            if (LlmProviderCatalog.IsLocalProvider(normalized))
            {
                string validatedBase = string.Empty;
                try
                {
                    validatedBase = ConfigValidator.ValidateLocalApiBaseUrlValue(localBaseUrl);
                }
                catch (ConfigValidationException)
                {
                    validatedBase = string.Empty;
                }

                apiBaseUrlPatch = validatedBase.Length > 0
                    ? validatedBase
                    : LlmProviderCatalog.LocalDefaultBaseEndpoint;
            }
            else if (LlmProviderCatalog.IsLocalProvider(Config.Llm.Provider))
            {
                apiBaseUrlPatch = string.Empty;
            }

            Task.Run(() => Settings.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch
                {
                    Provider = normalized,
                    Model = model,
                    ApiBaseUrl = apiBaseUrlPatch,
                },
            })).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string safeMessage = SecretRedactor.Shared.Redact(ex.Message);
            Logger.Warn(
                "onboarding",
                $"Failed to apply onboarding provider '{normalized}': {safeMessage}");
            Bus.EmitError(new UiErrorInfo
            {
                Code = "llm_reload_failed",
                Title = "Could not switch AI provider",
                Message = string.IsNullOrWhiteSpace(safeMessage) ? ex.GetType().Name : safeMessage,
                Hint = LlmProviderCatalog.IsLocalProvider(normalized)
                    ? "Start Ollama or LM Studio and check your Local server URL in Settings -> AI & Model, then retry."
                    : LlmProviderCatalog.IsHttpApiProvider(normalized)
                        ? $"Open Settings -> AI & Model to check your {normalized} API key, then test the connection."
                        : "Check the selected provider installation and login, then retry from Settings.",
                Recoverable = true,
            });
        }
    }

    private void PersistOnboardingState(Func<UiWindowState, UiWindowState> update)
    {
        lock (_dismissStateGate)
        {
            UiWindowState state = WindowStateStore.Load().State;
            UiWindowState updated = update(state);
            if (!WindowStateStore.Save(updated))
            {
                Logger.Warn("ui", "Could not persist onboarding state");
            }
        }
    }

    private void PersistOnboardingActiveProfile(string profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
        {
            return;
        }

        lock (_dismissStateGate)
        {
            UiWindowState state = WindowStateStore.Load().State;
            if (string.Equals(state.ActiveProfile, profileKey, StringComparison.Ordinal))
            {
                return;
            }

            if (!WindowStateStore.Save(state with { ActiveProfile = profileKey }))
            {
                Logger.Warn("ui", $"Could not persist active onboarding profile '{profileKey}'");
            }
        }
    }

    private string ResolveOnboardingGuideProfileKey(OnboardingGameStepViewModel? gameStep)
    {
        if (gameStep is not null)
        {
            if (gameStep.IsPoe2Selected && Config.Profiles.ContainsKey("poe2"))
            {
                return "poe2";
            }

            if (gameStep.IsGeneralSelected && Config.Profiles.ContainsKey("general"))
            {
                return "general";
            }

            if (gameStep.IsAnotherGameSelected)
            {
                string name = (gameStep.CustomGameName ?? string.Empty).Trim();
                if (name.Length > 0)
                {
                    foreach (KeyValuePair<string, GameProfile> pair in Config.Profiles)
                    {
                        string displayName = (pair.Value?.DisplayName ?? string.Empty).Trim();
                        if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)
                            || (displayName.Length > 0
                                && string.Equals(displayName, name, StringComparison.OrdinalIgnoreCase)))
                        {
                            return pair.Key;
                        }
                    }
                }
            }
        }

        string active = (Config.ActiveProfileKey ?? string.Empty).Trim();
        if (active.Length > 0 && Config.Profiles.ContainsKey(active))
        {
            return active;
        }

        foreach (string key in Config.Profiles.Keys)
        {
            return key;
        }

        return "poe2";
    }

    private async Task<OnboardingGuideImportResult> ImportOnboardingGuideFileAsync(
        OnboardingGameStepViewModel? gameStep,
        string filePath,
        CancellationToken ct)
    {
        const string emptyPathMessage = "Choose a guide file to import.";
        const string readFailedMessage = "Could not read that guide file. Check the path and try again.";
        const string emptyContentMessage = "That guide file is empty.";
        const string importFailedMessage = "Could not import that guide file.";

        string trimmed = (filePath ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return new OnboardingGuideImportResult(false, null, 0, emptyPathMessage);
        }

        string extension = Path.GetExtension(trimmed).ToLowerInvariant();
        if (extension.Length > 0 && extension is not ".md" and not ".markdown" and not ".txt" and not ".json")
        {
            return new OnboardingGuideImportResult(
                false,
                null,
                0,
                "Unsupported file format. Choose a text, Markdown, or JSON guide file.");
        }

        string content;
        try
        {
            content = await File.ReadAllTextAsync(trimmed, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException
                or System.Security.SecurityException)
        {
            Logger.Warn("onboarding", $"Could not read onboarding guide file '{trimmed}': {ex.Message}");
            return new OnboardingGuideImportResult(false, null, 0, readFailedMessage);
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            return new OnboardingGuideImportResult(false, null, 0, emptyContentMessage);
        }

        string profileKey = ResolveOnboardingGuideProfileKey(gameStep);
        GameProfile profile = Config.Profiles.TryGetValue(profileKey, out GameProfile? resolved)
            && resolved is not null
            ? resolved
            : new GameProfile("poe2", "Path of Exile 2");
        string markdown;
        string title;
        try
        {
            GuideImport imported = BuildGuideImporter.Import(content, null, profile);
            markdown = imported.Markdown ?? string.Empty;
            if (string.IsNullOrWhiteSpace(markdown))
            {
                return new OnboardingGuideImportResult(false, null, 0, importFailedMessage);
            }

            title = string.IsNullOrWhiteSpace(imported.InferredName)
                ? Path.GetFileNameWithoutExtension(trimmed)
                : imported.InferredName.Trim();
            if (title.Length == 0)
            {
                title = "Imported guide";
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("onboarding", $"Could not parse onboarding guide file '{trimmed}': {ex.Message}");
            return new OnboardingGuideImportResult(false, null, 0, importFailedMessage);
        }

        int sections = CountOnboardingGuideSections(markdown);
        try
        {
            await Guides.CreateAsync(
                profileKey,
                new GuideWritePayload
                {
                    Name = title,
                    Content = markdown,
                    Source = GuideStore.FriendlySourceLabel(trimmed),
                    Activate = true,
                }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("onboarding", $"Could not save onboarding guide for '{profileKey}': {ex.Message}");
            return new OnboardingGuideImportResult(false, null, 0, importFailedMessage);
        }

        return new OnboardingGuideImportResult(true, title, sections, $"Saved and activated {title}.");
    }

    private async Task<OnboardingGuideImportResult> DownloadOnboardingMobalyticsGuideAsync(
        OnboardingGameStepViewModel? gameStep,
        string url,
        CancellationToken ct)
    {
        const string failedMessage =
            "Could not download that build from Mobalytics. Open the build in your browser and import the saved file instead.";
        const string emptyMessage =
            "Mobalytics returned an empty build page. Open the build in your browser and import the saved file instead.";
        const string saveFailedMessage =
            "Could not save that Mobalytics build as a guide. Try importing the saved file instead.";

        MobalyticsFetchResult fetched;
        try
        {
            fetched = await MobalyticsBuildFetcher.FetchBuildAsync(url, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("onboarding", $"Mobalytics download failed: {ex.Message}");
            return new OnboardingGuideImportResult(false, null, 0, failedMessage);
        }

        if (!fetched.Ok)
        {
            return new OnboardingGuideImportResult(
                false,
                null,
                0,
                fetched.ErrorMessage,
                fetched.BlockedBySite);
        }

        string markdown = fetched.Markdown ?? string.Empty;
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return new OnboardingGuideImportResult(false, null, 0, emptyMessage);
        }

        string title = string.IsNullOrWhiteSpace(fetched.Title)
            ? "Mobalytics build"
            : fetched.Title.Trim();
        int sections = CountOnboardingGuideSections(markdown);
        string profileKey = ResolveOnboardingGuideProfileKey(gameStep);
        try
        {
            await Guides.CreateAsync(
                profileKey,
                new GuideWritePayload
                {
                    Name = title,
                    Content = markdown,
                    Source = string.IsNullOrWhiteSpace(fetched.SourceUrl) ? url : fetched.SourceUrl,
                    Activate = true,
                }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("onboarding", $"Could not save Mobalytics build guide for '{profileKey}': {ex.Message}");
            return new OnboardingGuideImportResult(false, null, 0, saveFailedMessage);
        }

        return new OnboardingGuideImportResult(true, title, sections, $"Saved and activated {title}.");
    }

    private static int CountOnboardingGuideSections(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return 0;
        }

        int sections = 0;
        foreach (string line in markdown.Split('\n'))
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("## ", StringComparison.Ordinal)
                || trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                sections++;
            }
        }

        return sections > 0 ? sections : 1;
    }

    private async Task<string> CreateOnboardingCustomGameAsync(string gameName, CancellationToken ct)
    {
        ProfileRecord record = await QuickAddGameAsync(gameName, ct).ConfigureAwait(false);
        return record.Key;
    }

    private async Task ApplyOnboardingGameSettingsAsync(
        OnboardingGameApplyRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        string targetKey = (request.TargetProfileKey ?? string.Empty).Trim();
        if (targetKey.Length == 0 || !Config.Profiles.ContainsKey(targetKey))
        {
            throw new KeyNotFoundException($"Unknown profile: {targetKey}");
        }

        bool alreadyActive = string.Equals(
            (Config.ActiveProfileKey ?? string.Empty).Trim(),
            targetKey,
            StringComparison.Ordinal);
        if (!alreadyActive)
        {
            try
            {
                await Profiles.ActivateProfileAsync(targetKey).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn(
                    "onboarding",
                    $"Could not switch active profile through orchestrator to '{targetKey}': {ex.Message}");
                Config.ActiveProfileKey = targetKey;
            }
        }

        PersistOnboardingActiveProfile(targetKey);
        if (request.Choice == OnboardingGameChoice.Poe2)
        {
            string? clientLogPath = string.IsNullOrWhiteSpace(request.ClientLogPath)
                ? null
                : request.ClientLogPath!.Trim();
            await Settings.PatchAsync(new ConfigPatch
            {
                Poe2 = new Poe2ConfigPatch
                {
                    ClientLogPath = clientLogPath,
                    AutoStageCopiedItems = request.AutoStageCopiedItems,
                },
            }).ConfigureAwait(false);
        }
    }

    private async Task ApplyOnboardingVoiceSettingsAsync(
        OnboardingVoiceApplyRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        string engine = TtsEngineCatalog.NormalizeKey(request.TtsEngineId);
        string language = TtsEngineCatalog.NormalizeSupertonicLanguage(request.SupertonicLanguage);
        string inputDevice = string.IsNullOrWhiteSpace(request.InputDevice)
            ? string.Empty
            : request.InputDevice.Trim();
        await Settings.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                InputDevice = inputDevice,
                TtsMuted = request.TtsMuted,
            },
            Tts = new TtsConfigPatch
            {
                Engine = engine,
                SupertonicLanguage = language,
            },
        }).ConfigureAwait(false);
    }

    private async Task ApplyOnboardingControlsSettingsAsync(
        OnboardingControlsApplyRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        ControllerHotkeysConfigPatch patch = new()
        {
            Enabled = request.ControllerEnabled,
            GlyphStyle = NormalizeOnboardingGlyphStyle(request.GlyphStyle),
        };
        if (request.ApplySafePreset
            && request.ControllerEnabled
            && AreOnboardingControllerChordsBlank(Config.ControllerHotkeys))
        {
            ControllerHotkeysConfig preset = ControllerHotkeysConfig.CreateSafePreset();
            patch = patch with
            {
                Conversation = preset.Conversation,
                PttVision = preset.PttVision,
                PttClipboard = preset.PttClipboard,
                PttVoiceOnly = preset.PttVoiceOnly,
                StopSpeaking = preset.StopSpeaking,
                ToggleMute = preset.ToggleMute,
                SnapVision = preset.SnapVision,
            };
        }

        await Settings.PatchAsync(new ConfigPatch
        {
            ControllerHotkeys = patch,
        }).ConfigureAwait(false);
    }

    private static string NormalizeOnboardingGlyphStyle(string? value)
    {
        string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return normalized is "xbox" or "playstation" or "nintendo" ? normalized : "auto";
    }

    private static bool AreOnboardingControllerChordsBlank(ControllerHotkeysConfig? cfg)
    {
        if (cfg is null)
        {
            return true;
        }

        return string.IsNullOrWhiteSpace(cfg.Conversation)
            && string.IsNullOrWhiteSpace(cfg.PttVision)
            && string.IsNullOrWhiteSpace(cfg.PttClipboard)
            && string.IsNullOrWhiteSpace(cfg.PttVoiceOnly)
            && string.IsNullOrWhiteSpace(cfg.StopSpeaking)
            && string.IsNullOrWhiteSpace(cfg.ToggleMute)
            && string.IsNullOrWhiteSpace(cfg.SnapVision);
    }

    private void OpenWikiExternalUri(Uri uri)
    {
        _ = TryLaunchWikiExternalUri(
            uri,
            static startInfo => System.Diagnostics.Process.Start(startInfo),
            message => _toasts.ShowError(message),
            message => Logger.Warn("wiki", message));
    }

    internal static bool TryLaunchWikiExternalUri(
        Uri? uri,
        Func<System.Diagnostics.ProcessStartInfo, System.Diagnostics.Process?> processStarter,
        Action<string>? onError = null,
        Action<string>? onWarn = null)
    {
        ArgumentNullException.ThrowIfNull(processStarter);
        if (uri is null || !Poe2WikiNetworkGuard.IsAllowedWikiPageUri(uri))
        {
            onWarn?.Invoke($"Blocked non-allowlisted PoE2 wiki external URL: {uri?.OriginalString}");
            onError?.Invoke("Blocked invalid poe2wiki.net link.");
            return false;
        }

        try
        {
            using System.Diagnostics.Process? process = processStarter(
                new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri)
                {
                    UseShellExecute = true,
                });
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            onWarn?.Invoke($"Could not open PoE2 wiki external URL: {ex.Message}");
            onError?.Invoke("Could not open poe2wiki.net in your browser.");
            return false;
        }
    }

    private void OpenTrade2ExternalUri(Uri uri)
    {
        _ = TryLaunchTrade2ExternalUri(
            uri,
            static startInfo => System.Diagnostics.Process.Start(startInfo),
            message => _toasts.ShowError(message),
            message => Logger.Warn("trade2", message));
    }

    internal static bool TryLaunchTrade2ExternalUri(
        Uri? uri,
        Func<System.Diagnostics.ProcessStartInfo, System.Diagnostics.Process?> processStarter,
        Action<string>? onError = null,
        Action<string>? onWarn = null)
    {
        ArgumentNullException.ThrowIfNull(processStarter);
        if (uri is null || !Poe2TradeLinkBuilder.IsAllowedTrade2Uri(uri))
        {
            onWarn?.Invoke($"Blocked non-allowlisted Trade2 external URL: {uri?.OriginalString}");
            onError?.Invoke("Blocked invalid Trade2 search link.");
            return false;
        }

        try
        {
            using System.Diagnostics.Process? process = processStarter(
                new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri)
                {
                    UseShellExecute = true,
                });
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            onWarn?.Invoke($"Could not open Trade2 external URL: {ex.Message}");
            onError?.Invoke("Could not open Trade2 search in your browser.");
            return false;
        }
    }

    private void OpenOnboardingExternalUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || (uri.Host != "mobalytics.gg" && uri.Host != "www.mobalytics.gg"))
        {
            Logger.Warn("onboarding", $"Blocked non-allowlisted onboarding external URL: {url}");
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("onboarding", $"Could not open onboarding external URL: {ex.Message}");
        }
    }

    private static string FormatOnboardingAiProviderLabel(string? providerKey)
    {
        string normalized = LlmProviderCatalog.NormalizeKey(providerKey);
        return normalized switch
        {
            LlmProviderCatalog.Codex => "Signed in with ChatGPT",
            LlmProviderCatalog.Gemini => "Google Gemini",
            LlmProviderCatalog.OpenAi => "OpenAI",
            LlmProviderCatalog.OpenRouter => "OpenRouter",
            LlmProviderCatalog.Local => "Local LLM",
            _ => normalized,
        };
    }

    private async Task RefreshOnboardingVoiceDevicesAsync(OnboardingVoiceStepViewModel voiceStep)
    {
        try
        {
            await voiceStep.RefreshDevices().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("onboarding", $"Could not refresh onboarding voice devices: {ex.Message}");
        }
    }

    private async Task<ProfileRecord> QuickAddGameAsync(string gameName, CancellationToken ct)
    {
        ProfileRecord record = await ProfileManager
            .CreateQuickGameProfileAsync(gameName, activate: true, ct)
            .ConfigureAwait(false);
        if (Memory is not null && ProfilePolicies.SupportsMemory(record.Key))
        {
            try
            {
                MemoryView view = Memory.View(record.Key);
                Bus.EmitMemoryUpdated(view, []);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn(
                    "memory",
                    $"Could not refresh memory snapshot after quick-adding profile '{record.Key}'",
                    ex);
            }
        }

        return record;
    }

    public IOrchestrator Orchestrator { get; }

    public IMemoryService? Memory { get; }

    public ISpeechToText SpeechToText { get; }

    public ITextToSpeech TextToSpeech { get; }

    public IPocketTtsModelManager PocketTtsModelManager { get; }

    public ISupertonicModelManager SupertonicModelManager { get; }

    public IZonosModelManager ZonosModelManager { get; }

    public ILlmBackend LlmBackend { get; }

    public IAudioRecorder Recorder { get; }

    public IAudioPlayer Player { get; }

    public IScreenCapture ScreenCapture { get; }

    public IClipboard Clipboard { get; }

    public IClipboardWatcher ClipboardWatcher => _clipboardWatcher;

    public IPob2BuildService Pob2BuildService => _pob2BuildService;

    public SoulStoreImpl SoulStore { get; }

    public GameCoachingStore CoachingStore { get; }

    public TrustedResourceLinksStore ResourceLinksStore { get; }

    public IHotkeyService Hotkeys { get; }

    public IControllerHotkeyService ControllerHotkeys { get; }

    public ChimePlayer? Chimes { get; }

    public ClientLogTracker? ClientLog { get; }

    public ClientLogPoller? ClientLogPoller { get; }

    public LoopbackHttpServer? RpcServer { get; }

    public IConfigService Settings { get; }

    public IGuideService Guides { get; }

    public IProfileDocumentService Profiles { get; }

    public IProfileManager ProfileManager { get; }

    public IAudioDeviceService AudioDevices { get; }

    public IAudioTestService AudioTestService { get; }

    public IVoicePreviewService? VoicePreviewService { get; }

    public IVoiceCatalog VoiceCatalog { get; }

    public ILlmModelDiscoveryService LlmModelDiscovery { get; }

    public IHotkeyDiagnosticsLauncher HotkeyDiagnostics { get; }

    public IVoiceActivityDetector VoiceActivityDetector { get; }

    public IAppUpdateService UpdateService => _updateService;

    public string? MemoryToken { get; }

    public string? MemCliPath { get; }

    public string SessionWorkdir { get; }

    public bool IsShutdown => Volatile.Read(ref _shutdownStarted) != 0;

    public Task StartAsync(CancellationToken ct = default)
    {
        lock (_startGate)
        {
            _startTask ??= Task.Run(() => StartCoreAsync(ct), CancellationToken.None);
            return _startTask;
        }
    }

    public Task InitializeAsync(CancellationToken ct = default) => StartAsync(ct);

    public Task ShutdownAsync()
    {
        lock (_shutdownGate)
        {
            _shutdownTask ??= ShutdownCoreAsync();
            return _shutdownTask;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await ShutdownAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            ShutdownAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Logger.Warn("shutdown", "Shutdown failed", ex);
        }
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        CancellationToken ct = linked.Token;
        await Shell.InitializeAsync().ConfigureAwait(false);
        if (_initError is not null)
        {
            Logger.Error("startup", "Fatal engine initialization failure", _initError);
            Bus.EmitError(new UiErrorInfo
            {
                Code = "startup_failed",
                Title = "Engine startup failed",
                Message = string.IsNullOrWhiteSpace(_initError.Message)
                    ? _initError.GetType().Name
                    : _initError.Message,
                Hint = "Check CUDA drivers, audio devices, and agy login.",
                Recoverable = false,
            });
            return;
        }

        try
        {
            _clipboardAutoStage.Start();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("poe2", "Clipboard auto-stage watcher failed to start", ex);
        }

        var coordinator = new StartupCoordinator(
            Config,
            Bus,
            Orchestrator,
            SpeechToText,
            TextToSpeech,
            LlmBackend,
            Hotkeys,
            Logger,
            RpcServer,
            ClientLogPoller,
            prepareCuda: _prepareCuda,
            prepareCudaWithProgress: _prepareCudaWithProgress,
            vad: VoiceActivityDetector,
            onTtsWarmedUp: () => Shell.Settings.RefreshTtsModelStatuses(),
            secretStore: SecretStore);
        await coordinator.RunAsync(ct).ConfigureAwait(false);
        long startupVersion = Interlocked.Increment(ref _packRuntimeSyncVersion);
        await SyncPackRuntimeAndNotifyAsync(Config.ActiveProfileKey, ct, startupVersion).ConfigureAwait(false);

        // ControllerHotkeyService.Start is a no-op (zero threads, zero XInput
        // calls) when ControllerHotkeys.Enabled is false.
        try
        {
            ControllerHotkeys.Start();
            Logger.Info("controller", "Controller hotkey service started");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("controller", "Controller hotkey service failed to start", ex);
        }

        BeginStartupUpdateCheck();
    }

    private void BeginStartupUpdateCheck()
    {
        CancellationToken hostToken = _lifetime.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Shell.Settings.Updates.RunStartupCheckIfDueAsync(hostToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (hostToken.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn("updates", "Startup update check failed silently", ex);
            }
        }, CancellationToken.None);
    }

    private void RequestDefaultAppShutdown()
    {
        try
        {
            Dispatcher.BeginInvoke(() =>
            {
                Application.Current?.Shutdown();
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("updates", "Could not schedule graceful shutdown for update", ex);
        }
    }

    private async Task ShutdownCoreAsync()
    {
        Interlocked.Exchange(ref _shutdownStarted, 1);
        try
        {
            _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        Task? startTask;
        lock (_startGate)
        {
            startTask = _startTask;
        }

        if (startTask is { IsCompleted: false })
        {
            try
            {
                await startTask.WaitAsync(StartupCancelShutdownTimeout).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Startup is allowed to be mid-flight during a bounded shutdown.
            }
        }

        SwitchableTextToSpeech? switchableTts = Interlocked.Exchange(ref _switchableTts, null);
        Action<TtsEngineStateChange>? stateChangedHandler =
            Interlocked.Exchange(ref _ttsStateChangedHandler, null);
        if (switchableTts is not null && stateChangedHandler is not null)
        {
            try
            {
                switchableTts.StateChanged -= stateChangedHandler;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn("shutdown", "Failed to unsubscribe TTS engine state handler", ex);
            }
        }

        try
        {
            ControllerHotkeys.PttReceived -= HandleControllerPttReceived;
            ControllerHotkeys.ActionReceived -= HandleControllerActionReceived;
        }
        catch (Exception ex)
        {
            Logger.Warn("shutdown", "Controller hotkey unsubscribe failed", ex);
        }

        try
        {
            ControllerHotkeys.Stop();
            Logger.Info("shutdown", "Controller hotkey service stopped");
        }
        catch (Exception ex)
        {
            Logger.Warn("shutdown", "Controller hotkey service stop failed", ex);
        }

        try
        {
            Hotkeys.Stop();
            Logger.Info("shutdown", "Hotkey listener stopped");
        }
        catch (Exception ex)
        {
            Logger.Warn("shutdown", "Hotkey listener stop failed", ex);
        }

        if (EnablePob2Integration)
        {
            _pob2BuildService.SnapshotChanged -= HandlePob2SnapshotChanged;
        }

        _profileSubscription?.Dispose();
        DisposeQuietly(_clipboardAutoStage, "clipboard auto-stage");

        CompleteHotkeyChannel();
        try
        {
            await _hotkeyConsumerTask.WaitAsync(HotkeyDrainShutdownTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Logger.Warn(
                "shutdown",
                $"Hotkey event queue did not drain within {HotkeyDrainShutdownTimeout.TotalMilliseconds:0} ms");
        }
        catch (Exception ex)
        {
            Logger.Warn("shutdown", "Hotkey event queue drain failed", ex);
        }

        if (ClientLogPoller is not null)
        {
            try
            {
                await ClientLogPoller.StopAsync().WaitAsync(PollerStopShutdownTimeout).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.Warn("shutdown", "Client.txt poller stop failed", ex);
            }
        }

        try
        {
            await GamePackRuntime.DisposeAsync().AsTask().WaitAsync(PollerStopShutdownTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Warn("shutdown", "Game pack runtime coordinator stop failed", ex);
        }

        bool orchestratorClosed = false;
        try
        {
            await Orchestrator.CloseAsync().WaitAsync(OrchestratorCloseShutdownTimeout).ConfigureAwait(false);
            orchestratorClosed = true;
            Logger.Info("shutdown", "Orchestrator closed");
        }
        catch (TimeoutException)
        {
            Logger.Warn(
                "shutdown",
                $"Orchestrator close timed out after {OrchestratorCloseShutdownTimeout.TotalSeconds:0.#} seconds");
        }
        catch (Exception ex)
        {
            Logger.Warn("shutdown", "Orchestrator close failed", ex);
        }
        finally
        {
            if (!orchestratorClosed)
            {
                try
                {
                    await LlmBackend.CloseAsync()
                        .WaitAsync(LlmFallbackCloseShutdownTimeout)
                        .ConfigureAwait(false);
                    Logger.Info("shutdown", "LLM backend closed during shutdown fallback");
                }
                catch (TimeoutException)
                {
                    Logger.Warn("shutdown", "LLM backend close timed out during shutdown fallback");
                }
                catch (Exception ex)
                {
                    Logger.Warn("shutdown", "LLM backend close failed during shutdown fallback", ex);
                }
            }
        }
        DisposeQuietly(ProfileManager, "profile manager");
        DisposeQuietly(_pob2BuildService, "PoB2 build service");

        if (RpcServer is not null && _ownsRpcServer)
        {
            try
            {
                await RpcServer.StopAsync().WaitAsync(RpcStopShutdownTimeout).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.Warn("shutdown", "Memory RPC server stop failed", ex);
            }

            try
            {
                RpcServer.Dispose();
            }
            catch (Exception ex)
            {
                Logger.Warn("shutdown", "Memory RPC server dispose failed", ex);
            }
        }

        if (Memory is not null)
        {
            try
            {
                Memory.Close();
                Logger.Info("shutdown", "Memory service closed");
            }
            catch (Exception ex)
            {
                Logger.Warn("shutdown", "Memory service close failed", ex);
            }
        }

        DisposeQuietly(SpeechToText, "speech-to-text");
        DisposeQuietly(TextToSpeech, "text-to-speech");
        if (_ownsZonosModelManager && ZonosModelManager is IDisposable disposableZonosModels)
        {
            DisposeQuietly(disposableZonosModels, "ZONOS3-Mini model store");
        }
        DisposeQuietly(Hotkeys, "hotkey listener");
        DisposeQuietly(ControllerHotkeys, "controller hotkey service");
        DisposeQuietly(MobalyticsBuildFetcher, "mobalytics build fetcher");
        DisposeQuietly(Pob2LinkFetcher, "PoB2 link fetcher");
        if (_ownsGameKnowledgeTool && _gameKnowledgeTool is IDisposable disposableKnowledgeTool)
        {
            DisposeQuietly(disposableKnowledgeTool, "PoE2 wiki knowledge tool");
        }

        await DisposeUiResourceAsync(() => _onboarding.Dispose(), "onboarding").ConfigureAwait(false);
        await DisposeUiResourceAsync(() => Shell.Dispose(), "shell").ConfigureAwait(false);
        if (_ownsUpdateService)
        {
            DisposeQuietly(_updateService, "app update service");
        }
        await DisposeUiResourceAsync(
            () => DisposeQuietly(HotkeyDiagnostics, "hotkey diagnostics"),
            "hotkey diagnostics").ConfigureAwait(false);
        DisposeQuietly(AudioTestService, "audio test");
        DisposeQuietly(Settings, "settings service");
        DisposeQuietly(LlmModelDiscovery, "model discovery");
        if (VoiceActivityDetector is IDisposable disposableVad)
        {
            DisposeQuietly(disposableVad, "voice activity detector");
        }

        await DisposeUiResourceAsync(() => _character.Dispose(), "character").ConfigureAwait(false);
        await DisposeUiResourceAsync(() => _toasts.Dispose(), "toasts").ConfigureAwait(false);
        Logger.Info("shutdown", "UI resources disposed");

        if (_ownsLogger)
        {
            Logger.Dispose();
        }

        _lifetime.Dispose();
    }

    private bool IsPlayerProfilePromptDismissed(string profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
        {
            return false;
        }

        string normalized = profileKey.Trim().ToLowerInvariant();
        lock (_dismissStateGate)
        {
            UiWindowState state = WindowStateStore.Load().State;
            if (state.DismissedPlayerProfilePrompts is null)
            {
                return false;
            }

            foreach (string? stored in state.DismissedPlayerProfilePrompts)
            {
                if (string.Equals(
                    stored?.Trim().ToLowerInvariant(),
                    normalized,
                    StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private void SaveCompanionWidth(int width)
    {
        lock (_dismissStateGate)
        {
            UiWindowState state = WindowStateStore.Load().State;
            UiWindowState updated = state with
            {
                CompanionWidth = UiWindowState.ClampCompanionWidth(width),
            };
            if (!WindowStateStore.Save(updated))
            {
                Logger.Warn("ui", "Could not persist companion width");
            }
        }
    }

    private void DismissPlayerProfilePrompt(string profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
        {
            return;
        }

        string normalized = profileKey.Trim().ToLowerInvariant();
        if (normalized.Length == 0)
        {
            return;
        }

        lock (_dismissStateGate)
        {
            UiWindowState state = WindowStateStore.Load().State;
            var keys = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (state.DismissedPlayerProfilePrompts is not null)
            {
                foreach (string? stored in state.DismissedPlayerProfilePrompts)
                {
                    string key = (stored ?? string.Empty).Trim().ToLowerInvariant();
                    if (key.Length > 0 && seen.Add(key))
                    {
                        keys.Add(key);
                    }
                }
            }

            if (seen.Add(normalized))
            {
                keys.Add(normalized);
            }

            UiWindowState updated = state with { DismissedPlayerProfilePrompts = keys };
            if (!WindowStateStore.Save(updated))
            {
                Logger.Warn(
                    "ui",
                    $"Could not persist dismissed player profile prompt for '{normalized}'");
            }
        }
    }

    private void DismissFirstRunHints()
    {
        lock (_dismissStateGate)
        {
            UiWindowState state = WindowStateStore.Load().State;
            if (state.FirstRunHintsDismissed)
            {
                return;
            }

            UiWindowState updated = state with { FirstRunHintsDismissed = true };
            if (!WindowStateStore.Save(updated))
            {
                Logger.Warn("ui", "Could not persist dismissed first-run hints state");
            }
        }
    }

    private void PublishInitialPob2Build()
    {
        try
        {
            Bus.EmitPob2Build(_pob2BuildService.GetSummary(Config.ActiveProfileKey));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("poe2", "Failed to publish initial PoB2 build summary", ex);
        }
    }

    private void HandlePob2SnapshotChanged(string profileKey, Pob2BuildSnapshot? snapshot)
    {
        if (!string.Equals(profileKey, Config.ActiveProfileKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            Bus.EmitPob2Build(snapshot?.ToSummary());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("poe2", "Failed to publish PoB2 build summary", ex);
        }

        try
        {
            Orchestrator.NotifyPob2BuildChanged(snapshot);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("poe2", "Failed to notify orchestrator of PoB2 build change", ex);
        }
    }

    private void HandleHostBusEvent(UiEvent evt)
    {
        if (evt is not UiProfileChangedEvent profileEvent)
        {
            return;
        }

        string activeKey = string.IsNullOrWhiteSpace(profileEvent.ActiveKey)
            ? Config.ActiveProfileKey
            : profileEvent.ActiveKey;
        if (EnablePob2Integration)
        {
            try
            {
                _pob2BuildService.WatchConfiguredPath(
                    activeKey,
                    IsPob2WatchEnabled(activeKey) ? Config.Poe2.Pob2BuildPath : null);
                Bus.EmitPob2Build(_pob2BuildService.GetSummary(activeKey));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn("poe2", "Failed to refresh PoB2 build state on profile switch", ex);
            }
        }

        long version = Interlocked.Increment(ref _packRuntimeSyncVersion);
        _ = Task.Run(async () =>
        {
            try
            {
                await SyncPackRuntimeAndNotifyAsync(activeKey, _lifetime.Token, version)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn("packs", $"Failed to sync game pack runtime for profile '{activeKey}'", ex);
            }
        });
    }

    private void NotifyPackRuntimeChanged()
    {
        try
        {
            _clipboardAutoStage.NotifyConfigChanged();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("packs", "Failed to notify clipboard auto-stage after pack change", ex);
        }

        try
        {
            Shell?.Live.RefreshActivePack();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("packs", "Failed to refresh active pack UI after pack change", ex);
        }
    }

    private void SwitchProfileAfterPackImport(string profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Orchestrator.SwitchProfileToAsync(profileKey).ConfigureAwait(false);
                NotifyPackRuntimeChanged();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn("onboarding", $"Failed to switch to imported pack profile '{profileKey}'", ex);
            }
        });
    }

    private async Task SyncPackRuntimeAndNotifyAsync(
        string profileKey,
        CancellationToken ct,
        long expectedVersion)
    {
        await _packRuntimeSyncGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (expectedVersion != Volatile.Read(ref _packRuntimeSyncVersion)
                || !string.Equals(profileKey, Config.ActiveProfileKey, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string packId = Config.Profiles.TryGetValue(profileKey, out GameProfile? profile)
                ? profile.PackId ?? string.Empty
                : string.Empty;

            await GamePackRuntime.ActivateProfileAsync(profileKey, packId, ct).ConfigureAwait(false);

            if (expectedVersion != Volatile.Read(ref _packRuntimeSyncVersion)
                || !string.Equals(profileKey, Config.ActiveProfileKey, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            NotifyPackRuntimeChanged();
        }
        finally
        {
            _packRuntimeSyncGate.Release();
        }
    }

    private string? ResolvePackDefaultResourceLinks(string profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey)
            || !Config.Profiles.TryGetValue(profileKey, out GameProfile? profile)
            || string.IsNullOrWhiteSpace(profile.PackId))
        {
            return null;
        }

        if (!GamePackStore.TryGetInstalled(profile.PackId, out InstalledGamePack? pack)
            || pack.Manifest.TrustedSites is not { Count: > 0 })
        {
            return null;
        }

        return TrustedResourceLinksStore.FormatPackTrustedSitesMarkdown(
            pack.Manifest.Name,
            pack.Manifest.TrustedSites);
    }

    private IReadOnlyList<string> ResolveGameCoachingFocusOptions(string profileKey, string? displayName)
    {
        Config.Profiles.TryGetValue(profileKey, out GameProfile? profile);
        GamePackManifest? manifest = null;
        string packId = (profile?.PackId ?? string.Empty).Trim();
        if (packId.Length > 0
            && GamePackStore.TryGetInstalled(packId, out InstalledGamePack? pack))
        {
            manifest = pack.Manifest;
        }

        return GameCoachingFocusCatalog.Resolve(
            profileKey,
            string.IsNullOrWhiteSpace(displayName) ? profile?.DisplayName : displayName,
            profile?.MemorySchema,
            manifest);
    }

    private bool IsGearAutoCaptureWatcherDemandOpen()
    {
        if (_character is null || !_character.Gear.IsAutoCaptureEnabled || !Config.Poe2.Enabled)
        {
            return false;
        }

        try
        {
            return Poe2ProfileHelper.IsPoe2Profile(Config.ActiveProfile());
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private bool IsPob2WatchEnabled(string? profileKey)
    {
        if (!Config.Poe2.Enabled)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(profileKey)
            && !string.Equals(profileKey, Config.ActiveProfileKey, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            return Poe2ProfileHelper.IsPoe2Profile(Config.ActiveProfile());
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void ApplyPob2Watch(string? profileKey)
    {
        string key = string.IsNullOrWhiteSpace(profileKey) ? Config.ActiveProfileKey : profileKey;
        _pob2BuildService.WatchConfiguredPath(
            key,
            IsPob2WatchEnabled(key) ? Config.Poe2.Pob2BuildPath : null);
    }

    private void HandlePob2PathChanged(string profileKey, string? nextPath)
    {
        if (!EnablePob2Integration)
        {
            return;
        }

        bool watchEnabled = IsPob2WatchEnabled(profileKey);
        try
        {
            _pob2BuildService.WatchConfiguredPath(profileKey, watchEnabled ? nextPath : null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("poe2", $"Failed to watch PoB2 build path for profile '{profileKey}'", ex);
        }

        if (!watchEnabled || string.IsNullOrWhiteSpace(nextPath))
        {
            return;
        }

        CancellationToken token;
        try
        {
            token = _lifetime.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _pob2BuildService.SyncFromConfiguredPathAsync(profileKey, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn("poe2", $"PoB2 sync from configured path failed for profile '{profileKey}'", ex);
            }
        }, CancellationToken.None);
    }

    private void BeginModelDiscovery(ICliProviderDetector providerDetector)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var providers = new List<string>();
                string active = LlmProviderCatalog.NormalizeKey(Config.Llm.Provider);
                providers.Add(LlmProviderCatalog.IsKnown(active)
                    ? active
                    : LlmProviderCatalog.DefaultProviderKey);
                foreach (ProviderAvailability availability in providerDetector.DetectAll())
                {
                    if (availability.Installed
                        && !providers.Contains(availability.Provider, StringComparer.Ordinal))
                    {
                        providers.Add(availability.Provider);
                    }
                }

                foreach (string provider in providers)
                {
                    if (_lifetime.IsCancellationRequested)
                    {
                        break;
                    }

                    try
                    {
                        await LlmModelDiscovery
                            .RefreshAsync(provider, forceRefresh: false, _lifetime.Token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Logger.Warn("llm", $"Model discovery refresh failed for {provider}", ex);
                    }
                }
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn("llm", "Model discovery startup sweep failed", ex);
            }
        });
    }

    private async Task DisposeUiResourceAsync(Action dispose, string label)
    {
        try
        {
            if (Dispatcher.CheckAccess())
            {
                dispose();
                return;
            }

            Task dispatchTask;
            try
            {
                dispatchTask = Dispatcher.InvokeAsync(dispose);
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
            {
                Logger.Warn("shutdown", $"UI dispatcher unavailable for {label}; disposing directly", ex);
                dispose();
                return;
            }

            try
            {
                await dispatchTask.WaitAsync(UiDisposalShutdownTimeout).ConfigureAwait(false);
            }
            catch (Exception ex) when (dispatchTask.IsCanceled || ex is TimeoutException)
            {
                Logger.Warn("shutdown", $"UI dispatcher did not complete {label} disposal; disposing directly", ex);
                dispose();
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("shutdown", $"UI resource disposal failed ({label})", ex);
        }
    }

    private void DisposeQuietly(object? target, string label)
    {
        if (target is not IDisposable disposable)
        {
            return;
        }

        try
        {
            disposable.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Warn("shutdown", $"Failed to dispose {label}", ex);
        }
    }

    private void HandleKeyboardActionReceived(ActionEvent evt)
    {
        if (evt.Action == HotkeyActionKind.ToggleMute)
        {
            EnqueueOrchestratorEvent(ToggleMuteActionAsync, "toggle mute");
            return;
        }

        if (evt.Action == HotkeyActionKind.ToggleMicMute)
        {
            EnqueueOrchestratorEvent(
                () => Orchestrator.ToggleMicMuteAsync(),
                "toggle mic mute");
            return;
        }

        EnqueueOrchestratorEvent(
            () => Orchestrator.HandleActionAsync(evt),
            "hotkey action");
    }

    private void HandleControllerPttReceived(PttEvent evt)
    {
        EnqueueOrchestratorEvent(
            () => Orchestrator.HandlePttAsync(evt),
            "controller PTT");
    }

    private void HandleControllerActionReceived(ActionEvent evt)
    {
        if (evt.Action == HotkeyActionKind.ToggleMute)
        {
            EnqueueOrchestratorEvent(ToggleMuteActionAsync, "controller toggle mute");
            return;
        }

        if (evt.Action == HotkeyActionKind.ToggleMicMute)
        {
            EnqueueOrchestratorEvent(
                () => Orchestrator.ToggleMicMuteAsync(),
                "controller toggle mic mute");
            return;
        }

        EnqueueOrchestratorEvent(
            () => Orchestrator is CopilotOrchestrator copilot
                ? copilot.HandleControllerActionAsync(evt)
                : Orchestrator.HandleActionAsync(evt),
            "controller action");
    }

    private async Task ToggleMuteActionAsync()
    {
        bool nextMuted = !Config.Audio.TtsMuted;
        if (nextMuted)
        {
            // Play the mute cue before muting so the player hears confirmation.
            PlayControllerChime(ChimeKind.MuteOn);
        }

        try
        {
            await Settings.PatchAsync(new ConfigPatch
            {
                Audio = new AudioConfigPatch { TtsMuted = nextMuted },
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("controller", $"Controller mute toggle failed: {ex.Message}", ex);
            return;
        }

        if (!nextMuted)
        {
            PlayControllerChime(ChimeKind.MuteOff);
        }

        PublishControllerDetail(
            nextMuted ? "Controller: Voice muted" : "Controller: Voice unmuted");
    }

    private void PlayControllerChime(ChimeKind kind)
    {
        if (Chimes is null || !Config.Audio.ChimesEnabled)
        {
            return;
        }

        try
        {
            Chimes.Play(kind);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("audio", $"Failed to play controller chime '{kind.ToCueName()}'", ex);
        }
    }

    private void PublishControllerDetail(string detail)
    {
        if (Orchestrator is CopilotOrchestrator copilot)
        {
            copilot.PublishControllerDetail(detail);
            return;
        }

        try
        {
            UiSnapshot snapshot = Bus.Snapshot;
            if (snapshot.State is UiState.Starting or UiState.Error)
            {
                return;
            }

            Bus.EmitState(snapshot.State, snapshot.Mode, detail, snapshot.StartedAt);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("controller", "Failed to publish controller status detail", ex);
        }
    }

    private void EnqueueOrchestratorEvent(Func<Task> action, string label)
    {
        if (!_hotkeyChannel.Writer.TryWrite(new HotkeyDispatch(action, label)))
        {
            Logger.Warn("hotkeys", $"Hotkey handler dropped ({label}); host is shutting down");
        }
    }

    private void CompleteHotkeyChannel()
    {
        if (Interlocked.Exchange(ref _hotkeyChannelCompleted, 1) == 0)
        {
            _hotkeyChannel.Writer.TryComplete();
        }
    }

    private async Task ProcessHotkeyEventsAsync()
    {
        try
        {
            await foreach (HotkeyDispatch dispatch in _hotkeyChannel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    await dispatch.Action().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Logger.Warn("hotkeys", $"Hotkey handler failed ({dispatch.Label})", ex);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("hotkeys", "Hotkey event dispatcher stopped unexpectedly", ex);
        }
    }

    private readonly record struct HotkeyDispatch(Func<Task> Action, string Label);

    private static RepoRootResult ResolveRepository(string? repositoryRoot, string? configOverride)
    {
        if (!string.IsNullOrWhiteSpace(repositoryRoot))
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repositoryRoot));
            string configPath = !string.IsNullOrWhiteSpace(configOverride)
                ? Path.GetFullPath(configOverride)
                : Path.Combine(root, "config.toml");
            return new RepoRootResult
            {
                RepositoryRoot = root,
                ConfigPath = configPath,
                FromExplicitConfig = !string.IsNullOrWhiteSpace(configOverride),
                CheckedDirectories = [root],
            };
        }

        IReadOnlyList<string> args = !string.IsNullOrWhiteSpace(configOverride)
            ? ["--config", configOverride!]
            : [];
        return RepoRootLocator.Locate(args);
    }

    private static IUiDispatcher ResolveDispatcher()
    {
        Application? application = Application.Current;
        Dispatcher? dispatcher = application?.Dispatcher;
        if (dispatcher is not null && dispatcher.CheckAccess())
        {
            return new WpfUiDispatcher(dispatcher);
        }

        return new ImmediateUiDispatcher();
    }

    private void ApplyThemeLive(string? themeKey)
    {
        // Headless hosts and tests inject a non-WPF IUiDispatcher. Never reach across
        // into Application.Current.Dispatcher from a synthetic dispatcher thread.
        if (Dispatcher is not WpfUiDispatcher)
        {
            return;
        }

        try
        {
            if (Dispatcher.CheckAccess())
            {
                ThemePaletteService.ApplyTheme(themeKey);
            }
            else
            {
                Dispatcher.BeginInvoke(() => ThemePaletteService.ApplyTheme(themeKey));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("ui", $"Failed to apply UI theme '{themeKey}': {ex.Message}", ex);
        }
    }

    private void RefreshTtsEngineStatus(SwitchableTextToSpeech switchableTts)
    {
        if (IsShuttingDownOrDisposed)
        {
            return;
        }

        try
        {
            lock (_ttsEngineStatusGate)
            {
                if (IsShuttingDownOrDisposed)
                {
                    return;
                }

                TtsEngineRuntimeSnapshot snapshot = switchableTts.GetRuntimeSnapshot();
                string engineKey = snapshot.EngineKey;
                bool cpuOnly = TtsEngineCatalog.IsCpuOnly(engineKey);
                string device = cpuOnly ? "cpu" : snapshot.ActiveDevice;
                string voice = snapshot.Voice;
                bool ready = snapshot.IsReady;
                string warmupError = snapshot.WarmupError ?? string.Empty;
                Bus.PatchEngine(engine => engine with
                {
                    TtsEngine = engineKey,
                    TtsDevice = device,
                    TtsVoice = voice,
                    TtsReady = ready,
                    TtsWarmupError = warmupError,
                });
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Logger.Warn("tts", "Failed to refresh engine status after TTS engine switch", ex);
        }
    }

    private void ScheduleSettingsTtsStatusRefresh(SettingsViewModel? settings)
    {
        if (settings is null || IsShuttingDownOrDisposed)
        {
            return;
        }

        void Refresh()
        {
            if (IsShuttingDownOrDisposed)
            {
                return;
            }

            try
            {
                settings.RefreshTtsModelStatuses();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.Warn("tts", "Failed to refresh TTS model status in settings", ex);
            }
        }

        if (Dispatcher.CheckAccess())
        {
            Refresh();
        }
        else
        {
            Dispatcher.BeginInvoke(Refresh);
        }
    }

    private bool IsShuttingDownOrDisposed =>
        Volatile.Read(ref _shutdownStarted) != 0 || Volatile.Read(ref _disposed) != 0;

    internal static async Task PrepareCudaRuntimeAsync(
        AppConfig config,
        ILogger logger,
        AppHostDependencies deps,
        CancellationToken ct,
        IProgress<double>? progress = null)
    {
        if (!CudaRuntimeBootstrap.RequiresCudaRuntime(
                config.Stt.Device,
                config.Tts.Device,
                config.Tts.Engine))
        {
            logger.LogInformation(
                "STT and TTS are configured for CPU; skipping CUDA runtime discovery and cuDNN 9 setup.");
            return;
        }

        bool ttsWantsCuda = CudaRuntimeBootstrap.RequiresCudnn9(
            config.Tts.Device,
            config.Tts.Engine);
        CudaRuntimeDiscovery discovery = CudaRuntimeBootstrap.Initialize(includeCudnn: ttsWantsCuda);
        logger.LogInformation(
            "CUDA discovery: cuda={CudaDirectory} cudnn={CudnnDirectory} complete={Complete}",
            discovery.CudaDirectory ?? "missing",
            discovery.CudnnDirectory ?? "missing",
            discovery.Complete);

        bool realTts = deps.TextToSpeech is null;
        if (ttsWantsCuda
            && realTts
            && deps.AutoInstallCudnn
            && discovery.CudaAvailable
            && !discovery.CudnnAvailable)
        {
            logger.LogInformation(
                "cuDNN 9 is missing; attempting first-run install from NVIDIA redistributable archive.");
            bool available = await CudaRuntimeBootstrap
                .EnsureCudnn9Async(ct, progress: progress, logger: logger)
                .ConfigureAwait(false);
            logger.LogInformation(
                "cuDNN 9 installation {Outcome}; Kokoro TTS will fall back to CPU if unavailable.",
                available ? "succeeded" : "failed");
        }
    }

    private static string LiveCharacterName(ClientLogTracker? tracker)
    {
        if (tracker is null)
        {
            return string.Empty;
        }

        try
        {
            return tracker.Poll().Character ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static string ResolveProfilesDirectory(AppConfig config, string configDirectory)
    {
        foreach (GameProfile profile in config.Profiles.Values)
        {
            string raw = (profile.PromptFile ?? "").Trim();
            if (raw.Length == 0)
            {
                continue;
            }

            string full = Path.GetFullPath(raw);
            string? directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory)
                && string.Equals(Path.GetFileName(directory), "profiles", StringComparison.OrdinalIgnoreCase))
            {
                return directory;
            }
        }

        return Path.GetFullPath(Path.Combine(configDirectory, "profiles"));
    }

    private static string NormalizeDevice(string? device)
    {
        return string.Equals(device?.Trim(), "cuda", StringComparison.OrdinalIgnoreCase) ? "cuda" : "cpu";
    }

    private static string GenerateMemoryToken()
    {
        return Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            .ToLowerInvariant();
    }

    private sealed class OrchestratorRpcEventBus : IMemoryRpcEventBus
    {
        private readonly Func<string?> _activeTurnId;
        private readonly Action<string, string, bool> _emitToolStep;

        public OrchestratorRpcEventBus(
            Func<string?> activeTurnId,
            Action<string, string, bool> emitToolStep)
        {
            _activeTurnId = activeTurnId;
            _emitToolStep = emitToolStep;
        }

        public string? ActiveTurnId() => _activeTurnId();

        public void EmitToolStep(string turnId, string label, bool done) => _emitToolStep(turnId, label, done);
    }

    private sealed class SecretRegisteringStore : ISecretStore
    {
        private readonly ISecretStore _inner;
        private readonly AppHost _owner;

        public SecretRegisteringStore(ISecretStore inner, AppHost owner)
        {
            _inner = inner;
            _owner = owner;
        }

        public bool IsPersistent => _inner.IsPersistent;

        public string StoreDescription => _inner.StoreDescription;

        public bool HasSecret(string key) => _inner.HasSecret(key);

        public string? GetSecret(string key) => _inner.GetSecret(key);

        public void SetSecret(string key, string value)
        {
            _owner.RegisterSecretValue(value);
            _inner.SetSecret(key, value);
        }

        public bool DeleteSecret(string key) => _inner.DeleteSecret(key);

        public IReadOnlyList<string> ListKnownPresentKeys(IEnumerable<string> candidateKeys) =>
            _inner.ListKnownPresentKeys(candidateKeys);
    }

    internal sealed class LazySpeechToText : ISpeechToText, IDisposable
    {
        private readonly object _gate = new();
        private readonly Func<CancellationToken, ISpeechToText> _factory;
        private readonly CancellationTokenSource _cancellation;
        private readonly string _modelName;
        private readonly string _configuredDevice;
        private ISpeechToText? _inner;
        private bool _creating;
        private bool _disposed;

        public LazySpeechToText(
            Func<CancellationToken, ISpeechToText> factory,
            string modelName,
            string configuredDevice,
            CancellationToken startupToken = default)
        {
            ArgumentNullException.ThrowIfNull(factory);
            _factory = factory;
            _modelName = modelName;
            _configuredDevice = configuredDevice;
            _cancellation = startupToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(startupToken)
                : new CancellationTokenSource();
        }

        public string ModelName
        {
            get
            {
                lock (_gate)
                {
                    return _inner?.ModelName ?? _modelName;
                }
            }
        }

        public string ConfiguredDevice
        {
            get
            {
                lock (_gate)
                {
                    return _inner?.ConfiguredDevice ?? _configuredDevice;
                }
            }
        }

        public string ActiveDevice
        {
            get
            {
                lock (_gate)
                {
                    return _inner?.ActiveDevice ?? _configuredDevice;
                }
            }
        }

        public void Warmup() => EnsureInner().Warmup();

        public void Warmup(IProgress<double>? progress) => EnsureInner().Warmup(progress);

        public string Transcribe(float[] audio16kMono, string initialPrompt) =>
            EnsureInner().Transcribe(audio16kMono, initialPrompt);

        public void Dispose()
        {
            ISpeechToText? inner = null;
            bool disposeCancellation = false;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                inner = _inner;
                _inner = null;
                disposeCancellation = !_creating;
                Monitor.PulseAll(_gate);
            }

            try
            {
                _cancellation.Cancel();
            }
            catch (Exception ex) when (ex is ObjectDisposedException or AggregateException)
            {
            }

            if (disposeCancellation)
            {
                _cancellation.Dispose();
            }

            if (inner is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        private ISpeechToText EnsureInner()
        {
            lock (_gate)
            {
                while (true)
                {
                    if (_disposed)
                    {
                        throw new ObjectDisposedException(nameof(LazySpeechToText));
                    }

                    if (_inner is not null)
                    {
                        return _inner;
                    }

                    if (!_creating)
                    {
                        _creating = true;
                        break;
                    }

                    Monitor.Wait(_gate);
                }
            }

            ISpeechToText created;
            try
            {
                created = _factory(_cancellation.Token);
            }
            catch
            {
                bool cancelled = false;
                lock (_gate)
                {
                    _creating = false;
                    cancelled = _disposed;
                    Monitor.PulseAll(_gate);
                }

                if (cancelled)
                {
                    _cancellation.Dispose();
                }

                throw;
            }

            ISpeechToText? discard = null;
            bool disposed;
            lock (_gate)
            {
                _creating = false;
                disposed = _disposed;
                if (disposed)
                {
                    discard = created;
                }
                else
                {
                    _inner = created;
                }

                Monitor.PulseAll(_gate);
            }

            if (disposed)
            {
                if (discard is IDisposable disposable)
                {
                    disposable.Dispose();
                }

                _cancellation.Dispose();
                throw new ObjectDisposedException(nameof(LazySpeechToText));
            }

            return created;
        }
    }

    internal sealed class LazyTextToSpeech : ITextToSpeech, IDisposable
    {
        private readonly object _gate = new();
        private readonly Func<CancellationToken, ITextToSpeech> _factory;
        private readonly CancellationTokenSource _cancellation;
        private readonly string _voice;
        private readonly Func<string>? _voiceProvider;
        private readonly string _configuredDevice;
        private ITextToSpeech? _inner;
        private bool _creating;
        private bool _disposed;

        public LazyTextToSpeech(
            Func<CancellationToken, ITextToSpeech> factory,
            string voice,
            string configuredDevice,
            CancellationToken startupToken = default,
            Func<string>? voiceProvider = null)
        {
            ArgumentNullException.ThrowIfNull(factory);
            _factory = factory;
            _voice = voice;
            _voiceProvider = voiceProvider;
            _configuredDevice = configuredDevice;
            _cancellation = startupToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(startupToken)
                : new CancellationTokenSource();
        }

        public string Voice
        {
            get
            {
                lock (_gate)
                {
                    return _inner?.Voice ?? _voiceProvider?.Invoke() ?? _voice;
                }
            }
        }

        public bool IsReady
        {
            get
            {
                ITextToSpeech? inner;
                lock (_gate)
                {
                    inner = _inner;
                }

                return inner?.IsReady ?? false;
            }
        }

        public string ConfiguredDevice
        {
            get
            {
                lock (_gate)
                {
                    return _inner?.ConfiguredDevice ?? _configuredDevice;
                }
            }
        }

        public string ActiveDevice
        {
            get
            {
                lock (_gate)
                {
                    return _inner?.ActiveDevice ?? _configuredDevice;
                }
            }
        }

        public void Warmup() => EnsureInner().Warmup();

        public void Warmup(IProgress<double>? progress) => EnsureInner().Warmup(progress);

        public SpeechPcm Synthesize(string text) => EnsureInner().Synthesize(text);

        public IReadOnlyList<VoiceOption> ListVoices()
        {
            ITextToSpeech? inner;
            lock (_gate)
            {
                inner = _inner;
            }

            return inner?.ListVoices() ?? [];
        }

        public SpeechPcm SynthesizeWith(string text, string voice, double speed) =>
            EnsureInner().SynthesizeWith(text, voice, speed);

        public void Dispose()
        {
            ITextToSpeech? inner = null;
            bool disposeCancellation = false;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                inner = _inner;
                _inner = null;
                disposeCancellation = !_creating;
                Monitor.PulseAll(_gate);
            }

            try
            {
                _cancellation.Cancel();
            }
            catch (Exception ex) when (ex is ObjectDisposedException or AggregateException)
            {
            }

            if (disposeCancellation)
            {
                _cancellation.Dispose();
            }

            if (inner is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        private ITextToSpeech EnsureInner()
        {
            lock (_gate)
            {
                while (true)
                {
                    if (_disposed)
                    {
                        throw new ObjectDisposedException(nameof(LazyTextToSpeech));
                    }

                    if (_inner is not null)
                    {
                        return _inner;
                    }

                    if (!_creating)
                    {
                        _creating = true;
                        break;
                    }

                    Monitor.Wait(_gate);
                }
            }

            ITextToSpeech created;
            try
            {
                created = _factory(_cancellation.Token);
            }
            catch
            {
                bool cancelled = false;
                lock (_gate)
                {
                    _creating = false;
                    cancelled = _disposed;
                    Monitor.PulseAll(_gate);
                }

                if (cancelled)
                {
                    _cancellation.Dispose();
                }

                throw;
            }

            ITextToSpeech? discard = null;
            bool disposed;
            lock (_gate)
            {
                _creating = false;
                disposed = _disposed;
                if (disposed)
                {
                    discard = created;
                }
                else
                {
                    _inner = created;
                }

                Monitor.PulseAll(_gate);
            }

            if (disposed)
            {
                if (discard is IDisposable disposable)
                {
                    disposable.Dispose();
                }

                _cancellation.Dispose();
                throw new ObjectDisposedException(nameof(LazyTextToSpeech));
            }

            return created;
        }
    }
}
