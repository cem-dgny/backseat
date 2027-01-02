using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.ViewModels;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Windows.Audio;
using Xunit;

namespace Backseat.App.Tests.Ui;

file sealed class NoopDisposable : IDisposable
{
    public void Dispose()
    {
    }
}

internal sealed class FakeConfigService : IConfigService
{
    public FakeConfigService(ConfigView view)
    {
        View = view;
    }

    public AppConfig Config { get; } = new();

    public ConfigView View { get; set; }

    public int GetViewCalls { get; private set; }

    public List<ConfigPatch> Patches { get; } = [];

    public Func<ConfigPatch, Task<ConfigPatchResult>>? PatchHandler { get; set; }

    public ConfigView GetView()
    {
        GetViewCalls++;
        return View;
    }

    public Task<ConfigPatchResult> PatchAsync(ConfigPatch patch)
    {
        Patches.Add(patch);
        if (PatchHandler is not null)
        {
            return PatchHandler(patch);
        }

        ApplyPatch(View, patch);
        var restart = new List<string>();
        if (patch.Poe2?.Enabled is not null)
        {
            restart.Add("poe2.enabled");
        }

        if (patch.Poe2?.ClientLogPath is not null)
        {
            restart.Add("poe2.client_log_path");
        }

        if (patch.Stt?.Device is not null)
        {
            restart.Add("stt.device");
        }

        if (patch.Tts?.Device is not null)
        {
            restart.Add("tts.device");
        }

        return Task.FromResult(new ConfigPatchResult { Config = View, RestartRequired = restart });
    }

    internal static void ApplyPatch(ConfigView view, ConfigPatch patch)
    {
        if (patch.Audio is not null)
        {
            AudioConfigPatch audio = patch.Audio;
            if (audio.InputDevice is not null) view.Audio.InputDevice = audio.InputDevice;
            if (audio.OutputDevice is not null) view.Audio.OutputDevice = audio.OutputDevice;
            if (audio.ChimesEnabled is bool chimes) view.Audio.ChimesEnabled = chimes;
            if (audio.ChimesVolume is double volume) view.Audio.ChimesVolume = volume;
            if (audio.RecordingMode is not null) view.Audio.RecordingMode = audio.RecordingMode;
            if (audio.SilenceDetector is not null) view.Audio.SilenceDetector = audio.SilenceDetector;
            if (audio.VadThreshold is double vad) view.Audio.VadThreshold = vad;
            if (audio.SilenceStopMs is int stop) view.Audio.SilenceStopMs = stop;
            if (audio.SilenceThresholdRms is double rms) view.Audio.SilenceThresholdRms = rms;
            if (audio.MinSpeechMs is int minSpeech) view.Audio.MinSpeechMs = minSpeech;
            if (audio.NoSpeechTimeoutMs is int timeout) view.Audio.NoSpeechTimeoutMs = timeout;
            if (audio.TtsMuted is bool muted) view.Audio.TtsMuted = muted;
        }

        if (patch.Ui is not null)
        {
            UiConfigPatch ui = patch.Ui;
            if (ui.SpeakTypedReplies is bool speak) view.Ui.SpeakTypedReplies = speak;
            if (ui.MinimizeToTray is bool minimize) view.Ui.MinimizeToTray = minimize;
            if (ui.CloseToTray is bool close) view.Ui.CloseToTray = close;
        }

        if (patch.Llm is not null)
        {
            LlmConfigPatch llm = patch.Llm;
            if (llm.Provider is not null) view.Llm.Provider = llm.Provider;
            if (llm.Model is not null) view.Llm.Model = llm.Model;
            if (llm.Effort is not null) view.Llm.Effort = llm.Effort;
            if (llm.MaxTurns is int max) view.Llm.MaxTurns = max;
            if (llm.IdleResetSeconds is int idle) view.Llm.IdleResetSeconds = idle;
            if (llm.AutoCompact is bool auto) view.Llm.AutoCompact = auto;
            if (llm.CompactAtTurns is int atTurns) view.Llm.CompactAtTurns = atTurns;
            if (llm.CompactIdleSeconds is int compactIdle) view.Llm.CompactIdleSeconds = compactIdle;
            if (llm.CompactPrewarm is bool prewarm) view.Llm.CompactPrewarm = prewarm;
            if (llm.GeminiSearchGrounding is bool grounding) view.Llm.GeminiSearchGrounding = grounding;
            if (llm.ApiBaseUrl is not null) view.Llm.ApiBaseUrl = llm.ApiBaseUrl;
        }

        if (patch.Memory is not null)
        {
            MemoryConfigPatch memory = patch.Memory;
            if (memory.AutoCapture is bool autoCapture) view.Memory.AutoCapture = autoCapture;
            if (memory.ConfirmMassChanges is bool confirm) view.Memory.ConfirmMassChanges = confirm;
        }

        if (patch.Stt is not null)
        {
            if (patch.Stt.Device is not null) view.Stt.Device = patch.Stt.Device;
        }

        if (patch.Tts is not null)
        {
            TtsConfigPatch tts = patch.Tts;
            if (tts.Voice is not null) view.Tts.Voice = tts.Voice;
            if (tts.Speed is double speed) view.Tts.Speed = speed;
            if (tts.Volume is double volume) view.Tts.Volume = volume;
            if (tts.Device is not null) view.Tts.Device = tts.Device;
        }

        if (patch.Poe2 is not null)
        {
            Poe2ConfigPatch poe2 = patch.Poe2;
            if (poe2.Enabled is bool enabled) view.Poe2.Enabled = enabled;
            if (poe2.ClientLogPath is not null) view.Poe2.ClientLogPath = poe2.ClientLogPath;
            if (poe2.WikiLookupEnabled is bool wikiLookup) view.Poe2.WikiLookupEnabled = wikiLookup;
            if (poe2.WikiCacheIcons is bool wikiIcons) view.Poe2.WikiCacheIcons = wikiIcons;
            if (poe2.RequirePoe2ItemOnF10 is bool requireItem) view.Poe2.RequirePoe2ItemOnF10 = requireItem;
        }

        if (patch.Hotkeys is not null)
        {
            HotkeysConfigPatch hotkeys = patch.Hotkeys;
            if (hotkeys.PttVision is not null) view.Hotkeys.PttVision = hotkeys.PttVision;
            if (hotkeys.PttClipboard is not null) view.Hotkeys.PttClipboard = hotkeys.PttClipboard;
            if (hotkeys.Conversation is not null) view.Hotkeys.Conversation = hotkeys.Conversation;
            if (hotkeys.PttVoiceOnly is not null) view.Hotkeys.PttVoiceOnly = hotkeys.PttVoiceOnly;
            if (hotkeys.SnapVision is not null) view.Hotkeys.SnapVision = hotkeys.SnapVision;
            if (hotkeys.SnapClipboard is not null) view.Hotkeys.SnapClipboard = hotkeys.SnapClipboard;
            if (hotkeys.SaveGear is not null) view.Hotkeys.SaveGear = hotkeys.SaveGear;
            if (hotkeys.SwitchProfile is not null) view.Hotkeys.SwitchProfile = hotkeys.SwitchProfile;
            if (hotkeys.ResetMemory is not null) view.Hotkeys.ResetMemory = hotkeys.ResetMemory;
            if (hotkeys.StopSpeaking is not null) view.Hotkeys.StopSpeaking = hotkeys.StopSpeaking;
            if (hotkeys.CompactSession is not null) view.Hotkeys.CompactSession = hotkeys.CompactSession;
            if (hotkeys.ToggleMicMute is not null) view.Hotkeys.ToggleMicMute = hotkeys.ToggleMicMute;
            if (hotkeys.ToggleHotMic is not null) view.Hotkeys.ToggleHotMic = hotkeys.ToggleHotMic;
        }
    }
}

internal sealed class FakeAudioTestService : IAudioTestService
{
    public List<string?> StartDevices { get; } = [];

    public int StartCalls { get; private set; }

    public int StopCalls { get; private set; }

    public int DisposeCalls { get; private set; }

    public Action<float>? LevelCallback { get; set; }

    public Action<string>? ErrorCallback { get; set; }

    public Action<float?>? ProbabilityCallback { get; set; }

    public bool ThrowOnStart { get; set; }

    public Exception? StartException { get; set; }

    public Exception? StopException { get; set; }

    public string? LastChimeDevice { get; private set; }

    public double LastChimeVolume { get; private set; }

    public Func<string?, double, CancellationToken, Task>? ChimeHandler { get; set; }

    public void StartMicTest(string? inputDeviceName, Action<float> onLevel, Action<string> onError)
    {
        StartMicTest(inputDeviceName, onLevel, onError, null);
    }

    public void StartMicTest(
        string? inputDeviceName,
        Action<float> onLevel,
        Action<string> onError,
        Action<float?>? onSpeechProbability)
    {
        StartCalls++;
        StartDevices.Add(inputDeviceName);
        LevelCallback = onLevel;
        ErrorCallback = onError;
        ProbabilityCallback = onSpeechProbability;
        if (ThrowOnStart)
        {
            throw StartException ?? new InvalidOperationException("Microphone unavailable");
        }
    }

    public void EmitProbability(float? probability)
    {
        ProbabilityCallback?.Invoke(probability);
    }

    public void StopMicTest()
    {
        StopCalls++;
        if (StopException is not null)
        {
            throw StopException;
        }
    }

    public Task PlayTestChimeAsync(string? outputDeviceName, double volume, CancellationToken ct = default)
    {
        LastChimeDevice = outputDeviceName;
        LastChimeVolume = volume;
        if (ChimeHandler is not null)
        {
            return ChimeHandler(outputDeviceName, volume, ct);
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        DisposeCalls++;
    }
}

internal sealed class FakeVoiceCatalog : IVoiceCatalog
{
    public List<string?> IncludeVoiceIds { get; } = [];

    public IReadOnlyList<VoiceOption> Options { get; set; } =
    [
        new VoiceOption("af_heart", "af_heart (Heart, US Female)"),
        new VoiceOption("af_bella", "af_bella (Bella, US Female)"),
        new VoiceOption("am_adam", "am_adam (Adam, US Male)"),
    ];

    public Func<string?, IReadOnlyList<VoiceOption>>? Handler { get; set; }

    public IReadOnlyList<VoiceOption> ListVoices(string? includeVoiceId = null)
    {
        IncludeVoiceIds.Add(includeVoiceId);
        return Handler is not null ? Handler(includeVoiceId) : Options;
    }
}

internal sealed class FakeVoicePreviewService : IVoicePreviewService
{
    public bool CanPreview { get; set; } = true;

    public int PlayCalls { get; private set; }

    public int StopCalls { get; private set; }

    public int DisposeCalls { get; private set; }

    public VoicePreviewRequest? LastRequest { get; private set; }

    public CancellationToken LastToken { get; private set; }

    public Func<VoicePreviewRequest, CancellationToken, Task<VoicePreviewResult>>? Handler { get; set; }

    public Exception? StopException { get; set; }

    public Task<VoicePreviewResult> PlayPreviewAsync(VoicePreviewRequest request, CancellationToken ct = default)
    {
        PlayCalls++;
        LastRequest = request;
        LastToken = ct;
        if (Handler is not null)
        {
            return Handler(request, ct);
        }

        return Task.FromResult(new VoicePreviewResult(true));
    }

    public void StopPreview()
    {
        StopCalls++;
        if (StopException is not null)
        {
            throw StopException;
        }
    }

    public void Dispose()
    {
        DisposeCalls++;
    }
}

internal sealed class FakeHotkeyDiagnosticsLauncher : IHotkeyDiagnosticsLauncher
{
    public int ShowCalls { get; private set; }

    public void Show()
    {
        ShowCalls++;
    }
}

internal sealed class FakeVoiceActivityDetector : IVoiceActivityDetector
{
    public bool IsReady { get; set; }

    public string ActiveEngine => IsReady ? "silero_vad" : "rms";

    public int EnsureReadyCalls { get; private set; }

    public Func<Task<bool>>? EnsureReadyHandler { get; set; }

    public int EvaluateCalls { get; private set; }

    public int ResetCalls { get; private set; }

    public float? EvaluateFrame(ReadOnlySpan<short> pcm16k)
    {
        EvaluateCalls++;
        return null;
    }

    public void Reset()
    {
        ResetCalls++;
    }

    public Task<bool> EnsureReadyAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        EnsureReadyCalls++;
        return EnsureReadyHandler is not null
            ? EnsureReadyHandler()
            : Task.FromResult(IsReady);
    }
}

internal sealed class FakeAudioDeviceService : IAudioDeviceService
{
    public FakeAudioDeviceService(DevicesResponse response)
    {
        Response = response;
    }

    public DevicesResponse Response { get; set; }

    public Func<DevicesResponse>? Handler { get; set; }

    public int Calls { get; private set; }

    public Task<DevicesResponse> GetAsync()
    {
        Calls++;
        return Task.FromResult(Handler is not null ? Handler() : Response);
    }
}

internal sealed class FakeProviderDetector : ICliProviderDetector
{
    public Dictionary<string, ProviderAvailability> Map { get; } = new(StringComparer.Ordinal);

    public List<string> Detected { get; } = [];

    public ProviderAvailability Detect(string providerKey)
    {
        Detected.Add(providerKey);
        if (Map.TryGetValue(providerKey, out ProviderAvailability? availability))
        {
            return availability;
        }

        return new ProviderAvailability(providerKey, providerKey, false, string.Empty, "Not found on PATH");
    }

    public IReadOnlyList<ProviderAvailability> DetectAll()
    {
        return
        [
            Detect(LlmProviderCatalog.Agy),
            Detect(LlmProviderCatalog.Claude),
            Detect(LlmProviderCatalog.Codex),
            Detect(LlmProviderCatalog.Pi),
        ];
    }
}

internal sealed class FakeLlmModelDiscoveryService : ILlmModelDiscoveryService
{
    private readonly object _gate = new();
    private readonly Dictionary<string, LlmModelDiscoverySnapshot> _cached = new(StringComparer.OrdinalIgnoreCase);

    public List<(string Provider, bool ForceRefresh)> RefreshCalls { get; } = [];

    public Func<string, bool, CancellationToken, Task<LlmModelDiscoverySnapshot>>? Handler { get; set; }

    public event EventHandler<LlmModelDiscoverySnapshot>? ModelsChanged;

    public LlmModelDiscoverySnapshot? GetCached(string providerKey)
    {
        lock (_gate)
        {
            return _cached.TryGetValue(providerKey, out LlmModelDiscoverySnapshot? snapshot) ? snapshot : null;
        }
    }

    public void SetCached(LlmModelDiscoverySnapshot snapshot)
    {
        lock (_gate)
        {
            _cached[snapshot.Provider] = snapshot;
        }
    }

    public void RaiseModelsChanged(LlmModelDiscoverySnapshot snapshot)
    {
        lock (_gate)
        {
            _cached[snapshot.Provider] = snapshot;
        }

        ModelsChanged?.Invoke(this, snapshot);
    }

    public Task<LlmModelDiscoverySnapshot> RefreshAsync(
        string providerKey,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        lock (_gate)
        {
            RefreshCalls.Add((providerKey, forceRefresh));
        }

        if (Handler is not null)
        {
            return Handler(providerKey, forceRefresh, ct);
        }

        LlmModelDiscoverySnapshot? snapshot;
        lock (_gate)
        {
            _cached.TryGetValue(providerKey, out snapshot);
        }

        if (snapshot is not null)
        {
            return Task.FromResult(snapshot with { FromCache = true });
        }

        return Task.FromResult(new LlmModelDiscoverySnapshot(
            providerKey,
            [],
            DateTimeOffset.UtcNow,
            FromCache: false,
            Stale: false,
            Error: "Model discovery is not configured."));
    }
}

internal static class SettingsHarness
{
    public static ConfigView CreateConfig(Action<ConfigView>? configure = null)
    {
        var config = new ConfigView
        {
            Hotkeys = new HotkeysConfigView
            {
                PttVision = "F9",
                PttClipboard = "",
                Conversation = "F8",
                PttVoiceOnly = "",
                StopSpeaking = "CTRL+SHIFT+X",
                SnapVision = "CTRL+F9",
                SnapClipboard = "CTRL+F10",
                SwitchProfile = "CTRL+SHIFT+P",
                ResetMemory = "CTRL+SHIFT+R",
                SaveGear = "CTRL+SHIFT+G",
                CompactSession = "",
                ToggleMicMute = "",
            },
            Audio = new AudioConfigView
            {
                InputDevice = "",
                OutputDevice = "",
                ChimesEnabled = true,
                ChimesVolume = 0.15,
                MinHoldMs = 250,
                MaxRecordS = 30,
                SilenceDetector = "vad",
                VadThreshold = 0.5,
            },
            Screen = new ScreenConfigView(),
            Stt = new SttConfigView(),
            Tts = new TtsConfigView
            {
                Voice = "af_heart",
                Speed = 1.08,
                Volume = 1.0,
                Device = "cuda",
            },
            Llm = new LlmConfigView
            {
                Backend = "agy",
                Model = "gemini-4-neon-low",
                Effort = "",
                MaxTurns = 20,
                IdleResetSeconds = 600,
                TurnTimeoutSeconds = 45,
                AutoCompact = true,
                CompactAtTurns = 16,
                CompactIdleSeconds = 300,
                CompactPrewarm = true,
            },
            Memory = new MemoryConfigView(),
            Poe2 = new Poe2ConfigView
            {
                Enabled = true,
                ClientLogPath = "",
            },
            ActiveProfile = "poe2",
        };

        configure?.Invoke(config);
        return config;
    }

    public static LlmModelDiscoverySnapshot CreateDiscoverySnapshot(
        string provider,
        params (string Id, string Label)[] models)
    {
        return new LlmModelDiscoverySnapshot(
            provider,
            [.. models.Select(model => new DiscoveredLlmModel(provider, model.Id, model.Label))],
            new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero),
            FromCache: false,
            Stale: false,
            Error: null);
    }

    public static DevicesResponse CreateDevices()
    {
        return new DevicesResponse
        {
            Inputs =
            [
                new AudioDeviceInfo { Index = 0, Name = "Headset Microphone (Arctis Nova 7)", IsDefault = true },
                new AudioDeviceInfo { Index = 1, Name = "Yeti Nano", IsDefault = false },
                new AudioDeviceInfo { Index = 2, Name = "Speakers (WDM-KS)", IsDefault = false },
            ],
            Outputs =
            [
                new AudioDeviceInfo { Index = 0, Name = "Arctis Nova 7", IsDefault = true },
                new AudioDeviceInfo { Index = 1, Name = "Speakers (Realtek Audio)", IsDefault = false },
            ],
        };
    }

    public static ClientLogState CreateClientLog(
        string zone = "Clearfell Encampment",
        bool connected = true,
        string path = "C:\\Path of Exile 2\\logs\\Client.txt")
    {
        return new ClientLogState
        {
            Zone = zone,
            AreaLevel = 15,
            Character = "Herrocem",
            CharacterClass = "Witch",
            Level = 10,
            Deaths = 0,
            Connected = connected,
            Path = path,
        };
    }

    public static EngineStatus CreateEngine(
        bool sttReady = true,
        bool ttsReady = true,
        bool llmReady = true,
        string sttModel = "large-v3-turbo",
        string ttsVoice = "af_heart",
        string llmModel = "gemini-4-neon-low",
        string device = "cuda")
    {
        return new EngineStatus
        {
            SttReady = sttReady,
            TtsReady = ttsReady,
            LlmReady = llmReady,
            ClientLogReady = true,
            SttModel = sttModel,
            TtsVoice = ttsVoice,
            LlmModel = llmModel,
            Device = device,
        };
    }

    public static UiSnapshot CreateSnapshot(ClientLogState? clientLog = null, EngineStatus? engine = null)
    {
        return new UiSnapshot
        {
            ClientLog = clientLog ?? CreateClientLog(),
            Engine = engine ?? CreateEngine(),
        };
    }

    public static ToastService CreateToasts()
    {
        return new ToastService(
            new ImmediateUiDispatcher(),
            TimeSpan.FromMinutes(1),
            (_, _) => new NoopDisposable());
    }

    public static (SettingsViewModel Vm, FakeConfigService Config, FakeAudioDeviceService Devices, ToastService Toasts) CreateLoaded(
        ConfigView? config = null,
        DevicesResponse? devices = null,
        Action<ConfigView>? configureConfig = null,
        IAudioTestService? audioTest = null,
        IHotkeyDiagnosticsLauncher? hotkeyDiagnostics = null,
        IVoicePreviewService? voicePreview = null,
        IVoiceCatalog? voiceCatalog = null,
        IVoiceActivityDetector? vad = null,
        ICliProviderDetector? providerDetector = null,
        ILlmModelDiscoveryService? modelDiscovery = null,
        Action? restartAction = null,
        TimeSpan? autoSaveDebounceDelay = null,
        SoulStore? soulStore = null,
        SoulMemoryViewModel? soulViewModel = null,
        IOrchestrator? orchestrator = null)
    {
        ConfigView view = config ?? CreateConfig(configureConfig);
        var configService = new FakeConfigService(view);
        var deviceService = new FakeAudioDeviceService(devices ?? CreateDevices());
        ToastService toasts = CreateToasts();
        var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            audioTest,
            hotkeyDiagnostics,
            voicePreview,
            voiceCatalog,
            vad,
            providerDetector: providerDetector,
            modelDiscovery: modelDiscovery,
            restartAction: restartAction,
            autoSaveDebounceDelay: autoSaveDebounceDelay,
            soulStore: soulStore,
            soulViewModel: soulViewModel,
            orchestrator: orchestrator);
        vm.EnsureLoadedAsync().GetAwaiter().GetResult();
        return (vm, configService, deviceService, toasts);
    }
}

public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task Load_defers_until_requested_and_runs_once()
    {
        var config = SettingsHarness.CreateConfig();
        var configService = new FakeConfigService(config);
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        using ToastService toasts = SettingsHarness.CreateToasts();
        var vm = new SettingsViewModel(new ImmediateUiDispatcher(), toasts, configService, deviceService);

        Assert.True(vm.IsLoading);
        Assert.True(vm.ShowLoading);
        Assert.False(vm.ShowContent);
        Assert.Equal(0, configService.GetViewCalls);
        Assert.Equal(0, deviceService.Calls);

        await vm.EnsureLoadedAsync();
        await vm.EnsureLoadedAsync();

        Assert.Equal(1, configService.GetViewCalls);
        Assert.Equal(1, deviceService.Calls);
        Assert.False(vm.IsLoading);
        Assert.False(vm.ShowLoading);
        Assert.True(vm.ShowContent);
        Assert.NotNull(vm.Draft);
        Assert.NotNull(vm.Baseline);
        Assert.NotSame(vm.Draft, vm.Baseline);
        Assert.NotSame(vm.Draft!.Llm, vm.Baseline!.Llm);
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSave);
    }

    [Fact]
    public void Load_populates_device_options_preserving_custom_configured_device()
    {
        ConfigView config = SettingsHarness.CreateConfig(view =>
        {
            view.Audio.InputDevice = "USB Mic Custom";
            view.Audio.OutputDevice = "Arctis Nova 7";
        });
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(config);

        Assert.Equal(
            ["Default", "Headset Microphone (Arctis Nova 7)", "Yeti Nano", "USB Mic Custom"],
            vm.InputDeviceOptions.Select(option => option.Label));
        Assert.Equal(
            ["Default", "Arctis Nova 7", "Speakers (Realtek Audio)"],
            vm.OutputDeviceOptions.Select(option => option.Label));
        Assert.Equal("USB Mic Custom", vm.InputDevice);
        Assert.Equal("Arctis Nova 7", vm.OutputDevice);
        Assert.Equal(
            SettingsViewModel.DefaultDeviceSentinel,
            vm.InputDeviceOptions[0].Value);
        Assert.Equal(
            ["Default"],
            vm.InputDeviceOptions.Where(o => o.Value == SettingsViewModel.DefaultDeviceSentinel).Select(o => o.Label));
        Assert.Equal(
            SettingsViewModel.DefaultDeviceSentinel,
            vm.OutputDeviceOptions[0].Value);
    }

    [Fact]
    public void Selected_device_sentinel_maps_to_empty_config_values_and_back()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));

        Assert.Equal("", vm.InputDevice);
        Assert.Equal("", vm.OutputDevice);
        Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedInputDevice);
        Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedOutputDevice);
        Assert.Equal(
            ["Default", "Headset Microphone (Arctis Nova 7)", "Yeti Nano"],
            vm.InputDeviceOptions.Select(option => option.Label));
        Assert.Equal(
            ["Default", "Arctis Nova 7", "Speakers (Realtek Audio)"],
            vm.OutputDeviceOptions.Select(option => option.Label));
        Assert.Null(vm.BuildPatch());

        vm.SelectedInputDevice = "Yeti Nano";
        vm.SelectedOutputDevice = "Arctis Nova 7";
        Assert.Equal("Yeti Nano", vm.InputDevice);
        Assert.Equal("Arctis Nova 7", vm.OutputDevice);
        Assert.Equal("Yeti Nano", vm.SelectedInputDevice);
        Assert.Equal("Arctis Nova 7", vm.SelectedOutputDevice);
        AudioConfigPatch audio = Assert.IsType<AudioConfigPatch>(vm.BuildPatch()!.Audio);
        Assert.Equal("Yeti Nano", audio.InputDevice);
        Assert.Equal("Arctis Nova 7", audio.OutputDevice);

        vm.SelectedInputDevice = SettingsViewModel.DefaultDeviceSentinel;
        vm.SelectedOutputDevice = SettingsViewModel.DefaultDeviceSentinel;
        Assert.Equal("", vm.InputDevice);
        Assert.Equal("", vm.OutputDevice);
        Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedInputDevice);
        Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedOutputDevice);
        Assert.Null(vm.BuildPatch());

        vm.SelectedInputDevice = "";
        vm.SelectedOutputDevice = "";
        Assert.Equal("", vm.InputDevice);
        Assert.Equal("", vm.OutputDevice);
    }

    [Fact]
    public async Task Load_failure_surfaces_message_and_retry_recovers()
    {
        var configService = new FakeConfigService(SettingsHarness.CreateConfig());
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices())
        {
            Handler = () => throw new InvalidOperationException("Server offline"),
        };
        using ToastService toasts = SettingsHarness.CreateToasts();
        var vm = new SettingsViewModel(new ImmediateUiDispatcher(), toasts, configService, deviceService);

        await vm.EnsureLoadedAsync();

        Assert.False(vm.IsLoading);
        Assert.True(vm.HasLoadError);
        Assert.True(vm.ShowLoadError);
        Assert.False(vm.ShowContent);
        Assert.Equal("Server offline", vm.LoadError);
        Assert.True(vm.RetryCommand.CanExecute(null));

        deviceService.Handler = null;
        await vm.RetryCommand.ExecuteAsync();

        Assert.False(vm.HasLoadError);
        Assert.False(vm.ShowLoadError);
        Assert.True(vm.ShowContent);
        Assert.NotNull(vm.Draft);
        Assert.Equal(2, deviceService.Calls);
    }

    [Fact]
    public async Task Save_is_disabled_while_saving_and_re_enabled_after_result()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        var pending = new TaskCompletionSource<ConfigPatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        configService.PatchHandler = _ => pending.Task;

        vm.ChimesEnabled = false;

        Assert.True(vm.IsSaving);
        Assert.False(vm.CanSave);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.Equal("Saving...", vm.SaveStatusText);
        Assert.Single(configService.Patches);

        ConfigView updated = SettingsHarness.CreateConfig(view => view.Audio.ChimesEnabled = false);
        pending.SetResult(new ConfigPatchResult { Config = updated, RestartRequired = [] });
        await vm.FlushPendingSaveAsync();

        Assert.False(vm.IsSaving);
        Assert.False(vm.CanSave);
        Assert.False(vm.IsDirty);
        Assert.False(vm.Draft!.Audio.ChimesEnabled);
        Assert.Equal("Saved", vm.SaveStatusText);
    }

    [Fact]
    public void Dirty_tracking_builds_minimal_typed_patch_and_reverts()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();

        Assert.Null(vm.BuildPatch());
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSave);
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));

        vm.ChimesEnabled = false;
        ConfigPatch? single = vm.BuildPatch();
        Assert.NotNull(single);
        Assert.Null(single!.Hotkeys);
        Assert.Null(single.Llm);
        Assert.Null(single.Memory);
        Assert.Null(single.Poe2);
        Assert.Null(single.Tts);
        AudioConfigPatch audio = Assert.IsType<AudioConfigPatch>(single.Audio);
        Assert.False(audio.ChimesEnabled);
        Assert.Null(audio.ChimesVolume);
        Assert.Null(audio.InputDevice);
        Assert.Null(audio.OutputDevice);
        Assert.True(vm.IsDirty);
        Assert.True(vm.CanSave);

        vm.ChimesEnabled = true;
        Assert.Null(vm.BuildPatch());
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSave);

        vm.ChimesVolumePercent = 25;
        vm.TtsVoice = "af_bella";
        vm.TtsSpeedText = "1.2";
        vm.ClientLogPath = "C:\\Game\\Client.txt";
        vm.MemoryAutoCapture = false;
        vm.AutoCompact = false;
        vm.MaxTurnsText = "35";
        vm.IdleResetSecondsText = "900";
        vm.CompactAtTurnsText = "12";
        vm.CompactIdleSecondsText = "120";
        vm.CompactPrewarm = false;
        vm.SelectedModelPreset = "gemini-4-hydrogen-low";
        vm.InputDevice = "Yeti Nano";

        ConfigPatch? patch = vm.BuildPatch();
        Assert.NotNull(patch);
        Assert.Null(patch!.Hotkeys);

        AudioConfigPatch audioPatch = Assert.IsType<AudioConfigPatch>(patch.Audio);
        Assert.Equal(0.25, audioPatch.ChimesVolume!.Value, 9);
        Assert.Equal("Yeti Nano", audioPatch.InputDevice);
        Assert.Null(audioPatch.ChimesEnabled);

        LlmConfigPatch llmPatch = Assert.IsType<LlmConfigPatch>(patch.Llm);
        Assert.Equal("gemini-4-hydrogen-low", llmPatch.Model);
        Assert.Equal(35, llmPatch.MaxTurns);
        Assert.Equal(900, llmPatch.IdleResetSeconds);
        Assert.False(llmPatch.AutoCompact);
        Assert.Equal(12, llmPatch.CompactAtTurns);
        Assert.Equal(120, llmPatch.CompactIdleSeconds);
        Assert.False(llmPatch.CompactPrewarm);

        MemoryConfigPatch memoryPatch = Assert.IsType<MemoryConfigPatch>(patch.Memory);
        Assert.False(memoryPatch.AutoCapture);
        Assert.Null(memoryPatch.ConfirmMassChanges);
        Assert.Null(memoryPatch.Enabled);

        TtsConfigPatch ttsPatch = Assert.IsType<TtsConfigPatch>(patch.Tts);
        Assert.Equal("af_bella", ttsPatch.Voice);
        Assert.Equal(1.2, ttsPatch.Speed!.Value, 9);

        Poe2ConfigPatch poe2Patch = Assert.IsType<Poe2ConfigPatch>(patch.Poe2);
        Assert.Equal("C:\\Game\\Client.txt", poe2Patch.ClientLogPath);
        Assert.Null(poe2Patch.Enabled);
    }

    [Fact]
    public void AutoCompact_toggles_legacy_visibility_without_touching_persisted_values()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.True(vm.AutoCompact);
        Assert.False(vm.AreLegacyTurnLimitsVisible);
        Assert.True(vm.AreAutoCompactThresholdsVisible);
        Assert.Equal("20", vm.MaxTurnsText);
        Assert.Equal("600", vm.IdleResetSecondsText);

        vm.AutoCompact = false;
        Assert.True(vm.AreLegacyTurnLimitsVisible);
        Assert.False(vm.AreAutoCompactThresholdsVisible);
        Assert.Contains(nameof(SettingsViewModel.AreLegacyTurnLimitsVisible), changed);
        Assert.Contains(nameof(SettingsViewModel.AreAutoCompactThresholdsVisible), changed);
        Assert.Equal("20", vm.MaxTurnsText);
        Assert.Equal("600", vm.IdleResetSecondsText);

        ConfigPatch? patch = vm.BuildPatch();
        Assert.NotNull(patch);
        LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(patch!.Llm);
        Assert.False(llm.AutoCompact);
        Assert.Null(llm.MaxTurns);
        Assert.Null(llm.IdleResetSeconds);
        Assert.Equal(20, vm.Draft!.Llm.MaxTurns);
        Assert.Equal(600, vm.Draft.Llm.IdleResetSeconds);

        vm.AutoCompact = true;
        Assert.False(vm.AreLegacyTurnLimitsVisible);
        Assert.True(vm.AreAutoCompactThresholdsVisible);
        Assert.Equal("20", vm.MaxTurnsText);
        Assert.Equal("600", vm.IdleResetSecondsText);
        Assert.Null(vm.BuildPatch());

        vm.AutoCompact = false;
        vm.MaxTurnsText = "25";
        vm.AutoCompact = true;
        ConfigPatch? editedPatch = vm.BuildPatch();
        Assert.NotNull(editedPatch);
        LlmConfigPatch editedLlm = Assert.IsType<LlmConfigPatch>(editedPatch!.Llm);
        Assert.Null(editedLlm.AutoCompact);
        Assert.Equal(25, editedLlm.MaxTurns);
        Assert.Null(editedLlm.IdleResetSeconds);
    }

    [Fact]
    public async Task Raising_compact_thresholds_with_auto_compact_on_syncs_hidden_limits_and_saves_cleanly()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        LlmConfigPatch? capturedPatch = null;
        configService.PatchHandler = patch =>
        {
            capturedPatch = patch.Llm;
            LlmConfig candidate = new()
            {
                MaxTurns = patch.Llm?.MaxTurns ?? vm.Baseline!.Llm.MaxTurns,
                IdleResetSeconds = patch.Llm?.IdleResetSeconds ?? vm.Baseline!.Llm.IdleResetSeconds,
                AutoCompact = patch.Llm?.AutoCompact ?? vm.Baseline!.Llm.AutoCompact,
                CompactAtTurns = patch.Llm?.CompactAtTurns ?? vm.Baseline!.Llm.CompactAtTurns,
                CompactIdleSeconds = patch.Llm?.CompactIdleSeconds ?? vm.Baseline!.Llm.CompactIdleSeconds,
                CompactPrewarm = patch.Llm?.CompactPrewarm ?? vm.Baseline!.Llm.CompactPrewarm,
                Provider = vm.Baseline!.Llm.Provider,
                Model = vm.Baseline!.Llm.Model,
                Effort = vm.Baseline!.Llm.Effort,
            };
            ConfigValidator.ValidateLlmConfig(candidate);
            ConfigView updated = SettingsHarness.CreateConfig(view =>
            {
                view.Llm.MaxTurns = candidate.MaxTurns;
                view.Llm.IdleResetSeconds = candidate.IdleResetSeconds;
                view.Llm.AutoCompact = candidate.AutoCompact;
                view.Llm.CompactAtTurns = candidate.CompactAtTurns;
                view.Llm.CompactIdleSeconds = candidate.CompactIdleSeconds;
            });
            return Task.FromResult(new ConfigPatchResult { Config = updated });
        };

        Assert.True(vm.AutoCompact);
        Assert.Equal(20, vm.Baseline!.Llm.MaxTurns);
        Assert.Equal(600, vm.Baseline.Llm.IdleResetSeconds);

        vm.CompactAtTurnsText = "25";
        Assert.Null(vm.CompactAtTurnsError);
        Assert.Null(vm.MaxTurnsError);
        Assert.True(vm.CanSave);
        await vm.SaveCommand.ExecuteAsync();

        Assert.NotNull(capturedPatch);
        Assert.Equal(25, capturedPatch!.CompactAtTurns);
        Assert.Equal(26, capturedPatch.MaxTurns);
        Assert.False(vm.HasSaveError);
        Assert.Equal(25, vm.Draft!.Llm.CompactAtTurns);
        Assert.Equal(26, vm.Draft.Llm.MaxTurns);

        vm.CompactIdleSecondsText = "900";
        Assert.Null(vm.CompactIdleError);
        Assert.Null(vm.IdleResetError);
        Assert.True(vm.CanSave);
        await vm.SaveCommand.ExecuteAsync();

        Assert.NotNull(capturedPatch);
        Assert.Equal(900, capturedPatch!.CompactIdleSeconds);
        Assert.Equal(901, capturedPatch.IdleResetSeconds);
        Assert.False(vm.HasSaveError);
        Assert.Equal(900, vm.Draft.Llm.CompactIdleSeconds);
        Assert.Equal(901, vm.Draft.Llm.IdleResetSeconds);
    }

    [Fact]
    public void Lowering_hard_reset_limits_with_auto_compact_off_syncs_hidden_compact_thresholds()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));

        vm.AutoCompact = false;
        vm.MaxTurnsText = "10";
        vm.IdleResetSecondsText = "120";

        Assert.Null(vm.MaxTurnsError);
        Assert.Null(vm.IdleResetError);
        Assert.Null(vm.CompactAtTurnsError);
        Assert.Null(vm.CompactIdleError);
        Assert.False(vm.HasValidationErrors);

        ConfigPatch? patch = vm.BuildPatch();
        Assert.NotNull(patch);
        LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(patch!.Llm);
        Assert.False(llm.AutoCompact);
        Assert.Equal(10, llm.MaxTurns);
        Assert.Equal(8, llm.CompactAtTurns);
        Assert.Equal(120, llm.IdleResetSeconds);
        Assert.Equal(60, llm.CompactIdleSeconds);

        var candidate = new LlmConfig
        {
            AutoCompact = false,
            MaxTurns = llm.MaxTurns!.Value,
            CompactAtTurns = llm.CompactAtTurns!.Value,
            IdleResetSeconds = llm.IdleResetSeconds!.Value,
            CompactIdleSeconds = llm.CompactIdleSeconds!.Value,
        };
        ConfigValidator.ValidateLlmConfig(candidate);
    }

    [Fact]
    public void Save_success_adopts_response_shows_restart_banner_and_toast()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) = SettingsHarness.CreateLoaded();
        ConfigView updated = SettingsHarness.CreateConfig(view =>
        {
            view.Audio.ChimesEnabled = false;
            view.Llm.AutoCompact = false;
            view.Llm.MaxTurns = 35;
        });
        configService.PatchHandler = patch =>
        {
            Assert.NotNull(patch.Audio);
            Assert.Equal(false, patch.Audio!.ChimesEnabled);
            return Task.FromResult(new ConfigPatchResult
            {
                Config = updated,
                RestartRequired = ["audio.input_device", "tts.voice", "poe2.enabled"],
            });
        };

        vm.ChimesEnabled = false;

        Assert.Single(configService.Patches);
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSave);
        Assert.False(vm.HasSaveError);
        Assert.True(vm.HasRestartRequired);
        Assert.Equal(["poe2.enabled"], vm.RestartRequired);
        Assert.Equal("Restart Backseat to apply: Path of Exile 2 setting", vm.RestartRequiredText);
        Assert.Equal("Restart needed", vm.SaveStatusText);
        Assert.DoesNotContain(toasts.Toasts, toast => toast.Kind == ToastKind.Success);
        Assert.False(vm.Draft!.Audio.ChimesEnabled);
        Assert.Equal(35, vm.Draft.Llm.MaxTurns);
        Assert.Equal(35, vm.Baseline!.Llm.MaxTurns);

        configService.PatchHandler = _ => Task.FromResult(new ConfigPatchResult
        {
            Config = SettingsHarness.CreateConfig(view =>
            {
                view.Audio.ChimesEnabled = true;
                view.Llm.AutoCompact = false;
                view.Llm.MaxTurns = 35;
            }),
            RestartRequired = [],
        });
        vm.ChimesEnabled = true;

        Assert.True(vm.HasRestartRequired);
        Assert.Equal(["poe2.enabled"], vm.RestartRequired);
        Assert.Equal("Restart needed", vm.SaveStatusText);
    }

    [Fact]
    public async Task Save_validation_error_keeps_draft_and_surfaces_exact_message_everywhere()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) = SettingsHarness.CreateLoaded();
        const string message = "llm.compact_at_turns must be < llm.max_turns, got 20 >= 16";
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(new ConfigValidationException(message));

        vm.CompactAtTurnsText = "20";
        Assert.True(vm.CanSave);

        await vm.SaveCommand.ExecuteAsync();

        Assert.Equal(message, vm.SaveError);
        Assert.True(vm.HasSaveError);
        Assert.Equal("20", vm.CompactAtTurnsText);
        Assert.Equal(20, vm.Draft!.Llm.CompactAtTurns);
        Assert.Equal(message, vm.CompactAtTurnsError);
        Assert.Contains(toasts.Toasts, toast => toast.Message == "Could not save settings: " + message && toast.Kind == ToastKind.Error);
        Assert.False(vm.IsSaving);
        Assert.True(vm.CanSave);

        vm.CompactAtTurnsText = "16";
        Assert.Null(vm.CompactAtTurnsError);
        Assert.Equal(message, vm.SaveError);
    }

    [Fact]
    public void Save_reload_failure_rolls_back_provider_and_model_from_live_config_and_clears_dirty()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) = SettingsHarness.CreateLoaded();
        try
        {
            vm.Update(SettingsHarness.CreateSnapshot());
            int getViewCallsBefore = configService.GetViewCalls;

            const string message = "codex missing";
            configService.PatchHandler = patch =>
            {
                LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(patch.Llm);
                Assert.Equal("codex", llm.Provider);
                Assert.Equal("", llm.Model);
                return Task.FromException<ConfigPatchResult>(new InvalidOperationException(message));
            };

            vm.Provider = "codex";

            Assert.True(configService.GetViewCalls > getViewCallsBefore);
            Assert.Equal("agy", vm.Provider);
            Assert.Equal("gemini-4-neon-low", vm.Model);
            Assert.Equal("", vm.Effort);
            Assert.Equal("agy", vm.Draft!.Llm.Provider);
            Assert.Equal("gemini-4-neon-low", vm.Draft.Llm.Model);
            Assert.Equal("", vm.Draft.Llm.Effort);
            Assert.Equal("agy", vm.Baseline!.Llm.Provider);
            Assert.Equal("gemini-4-neon-low", vm.Baseline.Llm.Model);
            Assert.Equal("", vm.Baseline.Llm.Effort);
            Assert.False(vm.IsDirty);
            Assert.False(vm.CanSave);
            Assert.False(vm.SaveCommand.CanExecute(null));
            Assert.True(vm.HasSaveError);
            Assert.Equal(message, vm.SaveError);
            Assert.Contains(toasts.Toasts, toast => toast.Kind == ToastKind.Error);
            Assert.Contains(toasts.Toasts, toast => toast.Message == "Could not save settings: " + message);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Numeric_inputs_and_cross_field_validation_disable_save_until_resolved()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        vm.ChimesEnabled = false;

        vm.MaxTurnsText = "";
        Assert.NotNull(vm.MaxTurnsError);
        Assert.Equal(20, vm.Draft!.Llm.MaxTurns);
        Assert.True(vm.HasValidationErrors);
        Assert.False(vm.CanSave);
        Assert.False(vm.SaveCommand.CanExecute(null));

        vm.MaxTurnsText = "NaN";
        Assert.NotNull(vm.MaxTurnsError);
        Assert.Equal(20, vm.Draft.Llm.MaxTurns);

        vm.MaxTurnsText = "-5";
        Assert.Null(vm.MaxTurnsError);
        Assert.Equal(0, vm.Draft.Llm.MaxTurns);

        vm.MaxTurnsText = "12.9";
        Assert.Null(vm.MaxTurnsError);
        Assert.Equal(12, vm.Draft.Llm.MaxTurns);

        vm.CompactAtTurnsText = "1";
        Assert.Null(vm.CompactAtTurnsError);
        Assert.Equal(2, vm.Draft.Llm.CompactAtTurns);

        vm.CompactIdleSecondsText = "-10";
        Assert.Null(vm.CompactIdleError);
        Assert.Equal(0, vm.Draft.Llm.CompactIdleSeconds);

        vm.IdleResetSecondsText = "12.9";
        Assert.Null(vm.IdleResetError);
        Assert.Equal(12, vm.Draft.Llm.IdleResetSeconds);

        vm.MaxTurnsText = "20";
        vm.IdleResetSecondsText = "600";
        vm.AutoCompact = false;
        vm.CompactAtTurnsText = "20";
        Assert.Null(vm.CompactAtTurnsError);
        Assert.False(vm.HasValidationErrors);
        Assert.True(vm.CanSave);

        vm.CompactAtTurnsText = "12";
        Assert.Null(vm.CompactAtTurnsError);
        Assert.True(vm.CanSave);

        vm.CompactIdleSecondsText = "600";
        Assert.Null(vm.CompactIdleError);
        Assert.True(vm.CanSave);
        vm.CompactIdleSecondsText = "120";
        Assert.Null(vm.CompactIdleError);
        Assert.True(vm.CanSave);

        vm.AutoCompact = true;
        vm.CompactAtTurnsText = "20";
        Assert.Null(vm.CompactAtTurnsError);
        Assert.True(vm.CanSave);

        vm.TtsSpeedText = "0.3";
        Assert.Equal("TTS speed must be between 0.5 and 2.0.", vm.TtsSpeedError);
        Assert.False(vm.CanSave);
        Assert.Equal(0.3, vm.Draft.Tts.Speed, 9);
        vm.TtsSpeedText = "2.5";
        Assert.NotNull(vm.TtsSpeedError);
        Assert.Equal(2.5, vm.Draft.Tts.Speed, 9);
        vm.TtsSpeedText = "abc";
        Assert.NotNull(vm.TtsSpeedError);
        Assert.Equal(2.5, vm.Draft.Tts.Speed, 9);
        vm.TtsSpeedText = "1.25";
        Assert.Null(vm.TtsSpeedError);
        Assert.Equal(1.25, vm.Draft.Tts.Speed, 9);
        Assert.True(vm.CanSave);
    }

    [Fact]
    public void Live_updates_refresh_status_without_clobbering_draft_edits()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        vm.Model = "custom-model";
        vm.ClientLogPath = "C:\\Draft\\Client.txt";
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        vm.Update(SettingsHarness.CreateSnapshot());

        Assert.Equal("Connected", vm.ClientLogStateText);
        Assert.Equal(UiState.Ready, vm.ClientLogDotState);
        Assert.Equal("Clearfell Encampment \u00B7 Area 15 \u00B7 Herrocem Lv 10", vm.ClientLogSubText);
        Assert.Equal("C:\\Path of Exile 2\\logs\\Client.txt", vm.ClientLogPathText);
        Assert.True(vm.HasClientLogPath);
        Assert.True(vm.HasEngine);
        Assert.False(vm.ShowEngineWaiting);
        Assert.Equal("large-v3-turbo", vm.EngineSttValueText);
        Assert.Equal("Ready", vm.EngineSttStatusText);
        Assert.Equal("af_heart", vm.EngineTtsValueText);
        Assert.Equal("gemini-4-neon-low", vm.EngineLlmValueText);
        Assert.Equal("cuda", vm.EngineDeviceText);
        Assert.Equal("custom-model", vm.Model);
        Assert.Equal("C:\\Draft\\Client.txt", vm.ClientLogPath);
        Assert.Equal("custom-model", vm.Draft!.Llm.Model);
        Assert.Equal("C:\\Draft\\Client.txt", vm.Draft.Poe2.ClientLogPath);
        Assert.Contains(nameof(SettingsViewModel.ClientLogSubText), changed);
        Assert.Contains(nameof(SettingsViewModel.EngineSttValueText), changed);
        Assert.DoesNotContain(nameof(SettingsViewModel.Model), changed);
        Assert.DoesNotContain(nameof(SettingsViewModel.ClientLogPath), changed);

        changed.Clear();
        vm.Update(SettingsHarness.CreateSnapshot());
        Assert.Empty(changed);
        Assert.Equal("custom-model", vm.Model);
        Assert.Equal("C:\\Draft\\Client.txt", vm.ClientLogPath);

        vm.Update(SettingsHarness.CreateSnapshot(
            SettingsHarness.CreateClientLog(zone: "The Grotto", connected: true),
            SettingsHarness.CreateEngine(sttReady: false, sttModel: "", device: "")));

        Assert.Equal("The Grotto \u00B7 Area 15 \u00B7 Herrocem Lv 10", vm.ClientLogSubText);
        Assert.Equal("Not ready", vm.EngineSttStatusText);
        Assert.Equal(UiState.Starting, vm.EngineSttDotState);
        Assert.Equal("Not loaded", vm.EngineSttValueText);
        Assert.Equal("Unknown", vm.EngineDeviceText);
        Assert.Equal("custom-model", vm.Model);
        Assert.Equal("C:\\Draft\\Client.txt", vm.ClientLogPath);

        vm.UpdateLive(SettingsHarness.CreateClientLog(connected: false, path: "C:\\Game\\Client.txt"), null);
        Assert.Equal("Not connected", vm.ClientLogStateText);
        Assert.Equal("C:\\Game\\Client.txt", vm.ClientLogSubText);
        Assert.False(vm.HasClientLogPath);
        Assert.Equal(UiState.Starting, vm.ClientLogDotState);
        Assert.False(vm.HasEngine);
        Assert.True(vm.ShowEngineWaiting);

        vm.UpdateLive(SettingsHarness.CreateClientLog(connected: false, path: ""), null);
        Assert.Equal("Auto-detect pending", vm.ClientLogSubText);

        vm.UpdateLive(null, null);
        Assert.Equal("Waiting for game log", vm.ClientLogSubText);
        Assert.Equal("Not connected", vm.ClientLogStateText);
        Assert.Equal("custom-model", vm.Model);
        Assert.Equal("C:\\Draft\\Client.txt", vm.ClientLogPath);
    }

    [Fact]
    public void Numeric_inputs_parse_with_invariant_culture()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();

            Assert.Equal("1.08", vm.TtsSpeedText);
            Assert.Equal("20", vm.MaxTurnsText);

            vm.TtsSpeedText = "1,25";
            Assert.NotNull(vm.TtsSpeedError);

            vm.TtsSpeedText = "1.25";
            Assert.Null(vm.TtsSpeedError);
            Assert.Equal(1.25, vm.Draft!.Tts.Speed, 9);

            vm.MaxTurnsText = "1.5";
            Assert.Null(vm.MaxTurnsError);
            Assert.Equal(1, vm.Draft.Llm.MaxTurns);
            Assert.Equal("15%", vm.ChimesVolumeLabel);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Chimes_volume_percent_rounds_to_integer_and_stores_fraction()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        Assert.Equal(15, vm.ChimesVolumePercent);
        Assert.Equal("15%", vm.ChimesVolumeLabel);

        vm.ChimesVolumePercent = 25.4;
        Assert.Equal(25, vm.ChimesVolumePercent);
        Assert.Equal("25%", vm.ChimesVolumeLabel);
        Assert.Equal(0.25, vm.Draft!.Audio.ChimesVolume, 9);

        vm.ChimesVolumePercent = 140;
        Assert.Equal(100, vm.ChimesVolumePercent);
        Assert.Equal(1.0, vm.Draft.Audio.ChimesVolume, 9);

        vm.ChimesVolumePercent = -5;
        Assert.Equal(0, vm.ChimesVolumePercent);
        Assert.Equal(0.0, vm.Draft.Audio.ChimesVolume, 9);
    }

    [Fact]
    public void New_audio_and_ui_fields_flow_through_draft_validation_and_patch()
    {
        ConfigView config = SettingsHarness.CreateConfig(view =>
        {
            view.Audio.RecordingMode = "tap_silence";
            view.Audio.SilenceStopMs = 1200;
            view.Audio.SilenceThresholdRms = 0.02;
            view.Audio.MinSpeechMs = 400;
            view.Audio.NoSpeechTimeoutMs = 5000;
            view.Audio.SilenceDetector = "rms";
            view.Audio.VadThreshold = 0.7;
            view.Ui.SpeakTypedReplies = true;
            view.Ui.MinimizeToTray = true;
            view.Ui.CloseToTray = true;
        });
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(config);

        Assert.Equal("tap_silence", vm.RecordingMode);
        Assert.True(vm.ShowSilenceSettings);
        Assert.Equal("1200", vm.SilenceStopMsText);
        Assert.Equal("0.02", vm.SilenceThresholdRmsText);
        Assert.Equal("400", vm.MinSpeechMsText);
        Assert.Equal("5000", vm.NoSpeechTimeoutMsText);
        Assert.Equal("rms", vm.SilenceDetector);
        Assert.Equal("0.7", vm.VadThresholdText);
        Assert.Equal(0.7, vm.Draft!.Audio.VadThreshold, 12);
        Assert.Equal(0.7, vm.VadThresholdMarkerFraction, 9);
        Assert.True(vm.SpeakTypedReplies);
        Assert.True(vm.MinimizeToTray);
        Assert.True(vm.CloseToTray);
        Assert.NotSame(vm.Draft!.Ui, vm.Baseline!.Ui);
        Assert.NotSame(vm.Draft.Audio, vm.Baseline.Audio);
        Assert.Null(vm.BuildPatch());
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));

        vm.RecordingMode = "hold";
        vm.SilenceStopMsText = "1500";
        vm.SilenceThresholdRmsText = "0.05";
        vm.MinSpeechMsText = "500";
        vm.NoSpeechTimeoutMsText = "6000";
        vm.SilenceDetector = "vad";
        vm.VadThresholdText = "0.4";
        vm.SpeakTypedReplies = false;
        vm.MinimizeToTray = false;
        vm.CloseToTray = false;

        ConfigPatch? patch = vm.BuildPatch();
        Assert.NotNull(patch);
        AudioConfigPatch audio = Assert.IsType<AudioConfigPatch>(patch!.Audio);
        Assert.Equal("hold", audio.RecordingMode);
        Assert.Equal(1500, audio.SilenceStopMs);
        Assert.Equal(0.05, audio.SilenceThresholdRms!.Value, 12);
        Assert.Equal(500, audio.MinSpeechMs);
        Assert.Equal(6000, audio.NoSpeechTimeoutMs);
        Assert.Equal("vad", audio.SilenceDetector);
        Assert.Equal(0.4, audio.VadThreshold!.Value, 12);
        Assert.Null(audio.InputDevice);
        Assert.Null(audio.ChimesEnabled);
        UiConfigPatch ui = Assert.IsType<UiConfigPatch>(patch.Ui);
        Assert.False(ui.SpeakTypedReplies);
        Assert.False(ui.MinimizeToTray);
        Assert.False(ui.CloseToTray);
        Assert.Null(patch.Hotkeys);
        Assert.Null(patch.Llm);
        Assert.True(vm.IsDirty);

        vm.RecordingMode = "tap_silence";
        vm.SilenceStopMsText = "1200";
        vm.SilenceThresholdRmsText = "0.02";
        vm.MinSpeechMsText = "400";
        vm.NoSpeechTimeoutMsText = "5000";
        vm.SilenceDetector = "rms";
        vm.VadThresholdText = "0.7";
        vm.SpeakTypedReplies = true;
        vm.MinimizeToTray = true;
        vm.CloseToTray = true;
        Assert.Null(vm.BuildPatch());
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public void Recording_mode_switches_silence_row_visibility_and_threshold_marker_fraction()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.Equal("hold", vm.RecordingMode);
        Assert.Equal("vad", vm.SilenceDetector);
        Assert.False(vm.ShowSilenceSettings);
        Assert.False(vm.ShowRmsThresholdSettings);
        Assert.False(vm.ShowVadThresholdSettings);
        Assert.False(vm.ShowVadThresholdMarker);
        Assert.False(vm.ShowSilenceThresholdMarker);
        Assert.Equal(0.075, vm.SilenceThresholdMarkerFraction, 9);
        Assert.Equal(0.5, vm.VadThresholdMarkerFraction, 9);
        Assert.Equal(
            [
                new SettingOption("hold", "Hold to talk"),
                new SettingOption("tap_silence", "Tap to talk"),
                new SettingOption("open_mic", "Hands-free (open mic)"),
            ],
            vm.RecordingModeOptions);
        Assert.Equal(
            [new SettingOption("vad", "Silero VAD (ignores keyboard noise)"), new SettingOption("rms", "RMS volume threshold")],
            vm.SilenceDetectorOptions);

        vm.RecordingMode = "tap_silence";
        Assert.True(vm.ShowSilenceSettings);
        Assert.False(vm.ShowRmsThresholdSettings);
        Assert.True(vm.ShowVadThresholdSettings);
        Assert.True(vm.ShowVadThresholdMarker);
        Assert.False(vm.ShowSilenceThresholdMarker);
        Assert.Contains(nameof(SettingsViewModel.RecordingMode), changed);
        Assert.Contains(nameof(SettingsViewModel.ShowSilenceSettings), changed);
        Assert.Contains(nameof(SettingsViewModel.ShowRmsThresholdSettings), changed);
        Assert.Contains(nameof(SettingsViewModel.ShowVadThresholdSettings), changed);
        Assert.Contains(nameof(SettingsViewModel.ShowSilenceThresholdMarker), changed);
        Assert.Contains(nameof(SettingsViewModel.SilenceThresholdMarkerFraction), changed);

        vm.RecordingMode = "not-a-mode";
        Assert.Equal("tap_silence", vm.RecordingMode);

        changed.Clear();
        vm.SilenceDetector = "rms";
        Assert.True(vm.ShowRmsThresholdSettings);
        Assert.False(vm.ShowVadThresholdSettings);
        Assert.True(vm.ShowSilenceThresholdMarker);
        Assert.False(vm.ShowVadThresholdMarker);
        Assert.Contains(nameof(SettingsViewModel.SilenceDetector), changed);
        Assert.Contains(nameof(SettingsViewModel.ShowRmsThresholdSettings), changed);
        Assert.Contains(nameof(SettingsViewModel.ShowVadThresholdSettings), changed);
        Assert.Contains(nameof(SettingsViewModel.ShowSilenceThresholdMarker), changed);
        Assert.Contains(nameof(SettingsViewModel.ShowVadThresholdMarker), changed);

        changed.Clear();
        vm.SilenceThresholdRmsText = "0.1";
        Assert.Equal(0.5, vm.SilenceThresholdMarkerFraction, 9);
        Assert.Contains(nameof(SettingsViewModel.SilenceThresholdMarkerFraction), changed);

        vm.SilenceThresholdRmsText = "0.2";
        Assert.Equal(1.0, vm.SilenceThresholdMarkerFraction, 9);

        vm.SilenceDetector = "vad";
        Assert.False(vm.ShowRmsThresholdSettings);
        Assert.True(vm.ShowVadThresholdSettings);
        Assert.False(vm.ShowSilenceThresholdMarker);
        Assert.True(vm.ShowVadThresholdMarker);

        vm.RecordingMode = "hold";
        Assert.False(vm.ShowSilenceSettings);
        Assert.False(vm.ShowRmsThresholdSettings);
        Assert.False(vm.ShowVadThresholdSettings);
        Assert.False(vm.ShowSilenceThresholdMarker);
        Assert.False(vm.ShowVadThresholdMarker);
    }

    [Fact]
    public void Silence_detector_and_vad_threshold_defaults_flow_through_patch_and_revert()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));

        Assert.Equal("vad", vm.SilenceDetector);
        Assert.Equal("0.5", vm.VadThresholdText);
        Assert.Equal(0.5, vm.Draft!.Audio.VadThreshold, 12);
        Assert.Equal(0.5, vm.VadThresholdMarkerFraction, 9);
        Assert.Null(vm.BuildPatch());
        Assert.False(vm.IsDirty);

        vm.SilenceDetector = " BOGUS ";
        Assert.Equal("vad", vm.SilenceDetector);

        vm.SilenceDetector = " RMS ";
        Assert.Equal("rms", vm.SilenceDetector);
        Assert.Equal("rms", vm.Draft.Audio.SilenceDetector);
        Assert.True(vm.IsDirty);
        AudioConfigPatch audio = Assert.IsType<AudioConfigPatch>(vm.BuildPatch()!.Audio);
        Assert.Equal("rms", audio.SilenceDetector);
        Assert.Null(audio.VadThreshold);

        vm.VadThresholdText = "0.7";
        audio = Assert.IsType<AudioConfigPatch>(vm.BuildPatch()!.Audio);
        Assert.Equal("rms", audio.SilenceDetector);
        Assert.Equal(0.7, audio.VadThreshold!.Value, 12);
        Assert.Equal(0.7, vm.VadThresholdMarkerFraction, 9);

        vm.SilenceDetector = "vad";
        vm.VadThresholdText = "0.5";
        Assert.Null(vm.BuildPatch());
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSave);
    }

    [Fact]
    public void Vad_threshold_validation_enforces_bounds_and_keeps_last_valid_draft()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        Assert.Equal("0.5", vm.VadThresholdText);
        Assert.Null(vm.VadThresholdError);

        foreach (string accepted in new[] { "0.1", "0.5", "0.95" })
        {
            vm.VadThresholdText = accepted;
            Assert.Null(vm.VadThresholdError);
            Assert.Equal(
                double.Parse(accepted, CultureInfo.InvariantCulture),
                vm.Draft!.Audio.VadThreshold,
                12);
        }

        vm.VadThresholdText = "0.1";
        Assert.True(vm.CanSave);

        foreach (string rejected in new[] { "0.09", "0.96", "abc", "NaN" })
        {
            vm.VadThresholdText = rejected;
            Assert.Equal("Enter probability between 0.1 and 0.95.", vm.VadThresholdError);
            Assert.Equal(0.1, vm.Draft!.Audio.VadThreshold, 12);
            Assert.True(vm.HasValidationErrors);
            Assert.False(vm.CanSave);
            Assert.False(vm.SaveCommand.CanExecute(null));
        }

        vm.VadThresholdText = "0.95";
        Assert.Null(vm.VadThresholdError);
        Assert.Equal(0.95, vm.Draft!.Audio.VadThreshold, 12);
        Assert.False(vm.HasValidationErrors);
        Assert.True(vm.CanSave);
    }

    [Fact]
    public async Task Vad_status_text_reflects_readiness_downloading_and_redacted_last_error()
    {
        (SettingsViewModel noDetector, _, _, _) = SettingsHarness.CreateLoaded();
        Assert.False(noDetector.IsVadReady);
        Assert.True(noDetector.IsVadUnavailable);
        Assert.False(noDetector.IsVadDownloading);
        Assert.True(noDetector.ShowVadRetryButton);
        Assert.False(noDetector.CanRetryVadWarmup);
        Assert.Equal("Silero VAD unavailable (RMS fallback)", noDetector.VadStatusText);
        Assert.Null(noDetector.VadLastError);

        var notReady = new FakeVoiceActivityDetector();
        (SettingsViewModel vmNotReady, _, _, _) = SettingsHarness.CreateLoaded(vad: notReady);
        Assert.False(vmNotReady.IsVadReady);
        Assert.True(vmNotReady.IsVadUnavailable);
        Assert.True(vmNotReady.ShowVadRetryButton);
        Assert.True(vmNotReady.CanRetryVadWarmup);
        Assert.Equal("Silero VAD unavailable (RMS fallback)", vmNotReady.VadStatusText);

        var ready = new FakeVoiceActivityDetector { IsReady = true };
        (SettingsViewModel vmReady, _, _, _) = SettingsHarness.CreateLoaded(vad: ready);
        Assert.True(vmReady.IsVadReady);
        Assert.False(vmReady.IsVadUnavailable);
        Assert.False(vmReady.IsVadDownloading);
        Assert.False(vmReady.ShowVadRetryButton);
        Assert.False(vmReady.CanRetryVadWarmup);
        Assert.Equal("Silero VAD ready", vmReady.VadStatusText);
        Assert.Equal(UiState.Ready, vmReady.VadStatusDotState);
        Assert.Null(vmReady.VadLastError);

        var changed = new List<string?>();
        vmReady.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        ready.IsReady = false;
        vmReady.Update(SettingsHarness.CreateSnapshot());
        Assert.False(vmReady.IsVadReady);
        Assert.True(vmReady.IsVadUnavailable);
        Assert.Equal("Silero VAD unavailable (RMS fallback)", vmReady.VadStatusText);
        Assert.Equal(UiState.Thinking, vmReady.VadStatusDotState);
        Assert.Contains(nameof(SettingsViewModel.IsVadReady), changed);
        Assert.Contains(nameof(SettingsViewModel.IsVadDownloading), changed);
        Assert.Contains(nameof(SettingsViewModel.IsVadUnavailable), changed);
        Assert.Contains(nameof(SettingsViewModel.ShowVadRetryButton), changed);
        Assert.Contains(nameof(SettingsViewModel.CanRetryVadWarmup), changed);
        Assert.Contains(nameof(SettingsViewModel.VadStatusText), changed);
        Assert.Contains(nameof(SettingsViewModel.VadLastError), changed);
        Assert.Contains(nameof(SettingsViewModel.VadStatusDotState), changed);

        var pendingVad = new FakeVoiceActivityDetector();
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingVad.EnsureReadyHandler = () => pending.Task;
        var orchestrator = new LiveFakeOrchestrator();
        (SettingsViewModel vmDownloading, _, _, _) = SettingsHarness.CreateLoaded(
            vad: pendingVad,
            orchestrator: orchestrator);
        var downloadingUpdated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vmDownloading.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.VadStatusText)
                && !vmDownloading.IsVadDownloading
                && !vmDownloading.IsVadReady)
            {
                downloadingUpdated.TrySetResult();
            }
        };

        vmDownloading.RecordingMode = "tap_silence";
        Assert.True(vmDownloading.IsVadDownloading);
        Assert.Equal("Downloading Silero VAD...", vmDownloading.VadStatusText);
        Assert.False(vmDownloading.ShowVadRetryButton);
        Assert.False(vmDownloading.CanRetryVadWarmup);
        Assert.Equal(UiState.Starting, vmDownloading.VadStatusDotState);

        pending.SetResult(false);
        await downloadingUpdated.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vmDownloading.IsVadDownloading);
        Assert.True(vmDownloading.IsVadUnavailable);
        Assert.True(vmDownloading.ShowVadRetryButton);
        Assert.Equal("Silero VAD unavailable (RMS fallback)", vmDownloading.VadStatusText);
        Assert.Equal(
            "Silero VAD could not be loaded; using RMS fallback.",
            vmDownloading.VadLastError);

        LiveFakeOrchestrator failingOrchestrator = orchestrator;
        failingOrchestrator.LastError =
            $"Could not read key sk-abcdefghijklmnopqrstuvwx at C:\\Users\\{Environment.UserName}\\AppData\\silero_vad.onnx";
        vmDownloading.Update(SettingsHarness.CreateSnapshot());
        string? lastError = vmDownloading.VadLastError;
        Assert.NotNull(lastError);
        Assert.DoesNotContain(Environment.UserName, lastError, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AppData", lastError, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-abcdefghijklmnopqrstuvwx", lastError, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", lastError, StringComparison.Ordinal);
        Assert.Contains("a local file", lastError, StringComparison.Ordinal);

        ready.IsReady = true;
        vmReady.Update(SettingsHarness.CreateSnapshot());
        Assert.True(vmReady.IsVadReady);
        Assert.Equal("Silero VAD ready", vmReady.VadStatusText);
        Assert.Null(vmReady.VadLastError);
    }

    [Fact]
    public void Vad_warmup_triggers_only_for_tap_vad_and_updates_status_after_completion()
    {
        var vad = new FakeVoiceActivityDetector();
        vad.EnsureReadyHandler = () =>
        {
            vad.IsReady = true;
            return Task.FromResult(true);
        };
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(vad: vad);
        Assert.Equal(0, vad.EnsureReadyCalls);
        Assert.False(vm.IsVadReady);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        vm.RecordingMode = "tap_silence";
        Assert.Equal(1, vad.EnsureReadyCalls);
        Assert.True(vm.IsVadReady);
        Assert.Equal("Silero VAD ready", vm.VadStatusText);
        Assert.Contains(nameof(SettingsViewModel.IsVadReady), changed);
        Assert.Contains(nameof(SettingsViewModel.VadStatusText), changed);

        var tapRmsVad = new FakeVoiceActivityDetector();
        tapRmsVad.EnsureReadyHandler = () =>
        {
            tapRmsVad.IsReady = true;
            return Task.FromResult(true);
        };
        (SettingsViewModel vmTapRms, _, _, _) = SettingsHarness.CreateLoaded(
            configureConfig: view =>
            {
                view.Audio.RecordingMode = "tap_silence";
                view.Audio.SilenceDetector = "rms";
            },
            vad: tapRmsVad);
        Assert.Equal(0, tapRmsVad.EnsureReadyCalls);
        vmTapRms.SilenceDetector = "vad";
        Assert.Equal(1, tapRmsVad.EnsureReadyCalls);
        Assert.True(vmTapRms.IsVadReady);

        var micVad = new FakeVoiceActivityDetector();
        var audioTest = new FakeAudioTestService();
        (SettingsViewModel vmMic, _, _, _) = SettingsHarness.CreateLoaded(
            configureConfig: view =>
            {
                view.Audio.RecordingMode = "tap_silence";
                view.Audio.SilenceDetector = "vad";
            },
            audioTest: audioTest,
            vad: micVad);
        Assert.Equal(1, micVad.EnsureReadyCalls);
        Assert.False(vmMic.IsVadReady);
        vmMic.ToggleMicTestCommand.Execute(null);
        Assert.Equal(2, micVad.EnsureReadyCalls);

        var holdVad = new FakeVoiceActivityDetector();
        (SettingsViewModel vmHold, _, _, _) = SettingsHarness.CreateLoaded(vad: holdVad);
        vmHold.RecordingMode = "hold";
        vmHold.SilenceDetector = "rms";
        Assert.Equal(0, holdVad.EnsureReadyCalls);

        var rmsVad = new FakeVoiceActivityDetector();
        (SettingsViewModel _, _, _, _) = SettingsHarness.CreateLoaded(
            configureConfig: view =>
            {
                view.Audio.RecordingMode = "tap_silence";
                view.Audio.SilenceDetector = "rms";
            },
            vad: rmsVad);
        Assert.Equal(0, rmsVad.EnsureReadyCalls);
    }

    [Fact]
    public void Mic_test_speech_probability_updates_text_fraction_and_meter_visibility()
    {
        var audioTest = new FakeAudioTestService();
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
            configureConfig: view => view.Audio.RecordingMode = "tap_silence",
            audioTest: audioTest);
        Assert.Equal("Speech probability: --", vm.MicTestSpeechProbabilityText);
        Assert.Equal(0, vm.SpeechProbabilityBarFraction, 9);
        Assert.False(vm.HasMicTestSpeechProbability);
        Assert.False(vm.ShowSpeechProbabilityMeter);

        vm.ToggleMicTestCommand.Execute(null);
        Assert.True(vm.IsMicTesting);
        Assert.NotNull(audioTest.ProbabilityCallback);
        Assert.False(vm.ShowSpeechProbabilityMeter);

        audioTest.ProbabilityCallback!(0.82f);
        Assert.Equal("Speech probability: 82%", vm.MicTestSpeechProbabilityText);
        Assert.Equal(0.82, vm.SpeechProbabilityBarFraction, 6);
        Assert.True(vm.HasMicTestSpeechProbability);
        Assert.True(vm.ShowSpeechProbabilityMeter);

        audioTest.ProbabilityCallback!(null);
        Assert.Equal("Speech probability: --", vm.MicTestSpeechProbabilityText);
        Assert.Equal(0, vm.SpeechProbabilityBarFraction, 9);
        Assert.False(vm.HasMicTestSpeechProbability);
        Assert.False(vm.ShowSpeechProbabilityMeter);

        audioTest.ProbabilityCallback!(1.5f);
        Assert.Equal("Speech probability: 100%", vm.MicTestSpeechProbabilityText);
        Assert.Equal(1.0, vm.SpeechProbabilityBarFraction, 9);

        vm.StopMicTest();
        Assert.Equal("Speech probability: --", vm.MicTestSpeechProbabilityText);
        Assert.Equal(0, vm.SpeechProbabilityBarFraction, 9);
        Assert.False(vm.HasMicTestSpeechProbability);
        Assert.False(vm.ShowSpeechProbabilityMeter);
    }

    [Fact]
    public void Mic_test_probability_ignores_stale_sessions_and_invalid_values_keep_rms_updates()
    {
        var audioTest = new FakeAudioTestService();
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
            configureConfig: view => view.Audio.RecordingMode = "tap_silence",
            audioTest: audioTest);

        vm.ToggleMicTestCommand.Execute(null);
        Action<float?> firstProbability = audioTest.ProbabilityCallback!;
        firstProbability(0.82f);
        Assert.Equal("Speech probability: 82%", vm.MicTestSpeechProbabilityText);

        vm.StopMicTest();
        Assert.False(vm.HasMicTestSpeechProbability);
        firstProbability(0.9f);
        Assert.False(vm.HasMicTestSpeechProbability);

        vm.ToggleMicTestCommand.Execute(null);
        Action<float?> secondProbability = audioTest.ProbabilityCallback!;
        firstProbability(0.9f);
        Assert.False(vm.HasMicTestSpeechProbability);

        secondProbability(float.NaN);
        Assert.False(vm.HasMicTestSpeechProbability);
        secondProbability(float.PositiveInfinity);
        Assert.False(vm.HasMicTestSpeechProbability);
        audioTest.LevelCallback!(0.05f);
        Assert.Equal("0.050", vm.MicTestLevelText);

        secondProbability(0.55f);
        Assert.Equal("Speech probability: 55%", vm.MicTestSpeechProbabilityText);
        Assert.Equal(0.55, vm.SpeechProbabilityBarFraction, 6);
        Assert.True(vm.ShowSpeechProbabilityMeter);
    }

    [Fact]
    public void Silence_validation_enforces_bounds_and_keeps_last_valid_draft()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        vm.ChimesEnabled = false;

        vm.SilenceStopMsText = "299";
        Assert.Equal("Enter milliseconds between 300 and 5000.", vm.SilenceStopMsError);
        Assert.Equal(900, vm.Draft!.Audio.SilenceStopMs);
        Assert.True(vm.HasValidationErrors);
        Assert.False(vm.CanSave);
        vm.SilenceStopMsText = "5001";
        Assert.Equal("Enter milliseconds between 300 and 5000.", vm.SilenceStopMsError);
        vm.SilenceStopMsText = "abc";
        Assert.Equal("Enter milliseconds between 300 and 5000.", vm.SilenceStopMsError);
        Assert.Equal(900, vm.Draft.Audio.SilenceStopMs);
        vm.SilenceStopMsText = "300";
        Assert.Null(vm.SilenceStopMsError);
        Assert.Equal(300, vm.Draft.Audio.SilenceStopMs);
        vm.SilenceStopMsText = "5000";
        Assert.Null(vm.SilenceStopMsError);
        Assert.Equal(5000, vm.Draft.Audio.SilenceStopMs);
        Assert.True(vm.CanSave);

        vm.SilenceThresholdRmsText = "0.0009";
        Assert.Equal("Enter RMS between 0.001 and 0.2.", vm.SilenceThresholdRmsError);
        Assert.Equal(0.015, vm.Draft.Audio.SilenceThresholdRms, 12);
        vm.SilenceThresholdRmsText = "0.2001";
        Assert.Equal("Enter RMS between 0.001 and 0.2.", vm.SilenceThresholdRmsError);
        vm.SilenceThresholdRmsText = "NaN";
        Assert.Equal("Enter RMS between 0.001 and 0.2.", vm.SilenceThresholdRmsError);
        Assert.False(vm.CanSave);
        vm.SilenceThresholdRmsText = "0.001";
        Assert.Null(vm.SilenceThresholdRmsError);
        Assert.Equal(0.001, vm.Draft.Audio.SilenceThresholdRms, 12);
        vm.SilenceThresholdRmsText = "0.2";
        Assert.Null(vm.SilenceThresholdRmsError);
        Assert.Equal(0.2, vm.Draft.Audio.SilenceThresholdRms, 12);
        Assert.True(vm.CanSave);

        vm.MinSpeechMsText = "49";
        Assert.Equal("Enter milliseconds between 50 and 3000.", vm.MinSpeechMsError);
        Assert.Equal(250, vm.Draft.Audio.MinSpeechMs);
        vm.MinSpeechMsText = "3001";
        Assert.Equal("Enter milliseconds between 50 and 3000.", vm.MinSpeechMsError);
        Assert.False(vm.CanSave);
        vm.MinSpeechMsText = "50";
        Assert.Null(vm.MinSpeechMsError);
        Assert.Equal(50, vm.Draft.Audio.MinSpeechMs);
        vm.MinSpeechMsText = "3000";
        Assert.Null(vm.MinSpeechMsError);
        Assert.Equal(3000, vm.Draft.Audio.MinSpeechMs);
        Assert.True(vm.CanSave);

        vm.NoSpeechTimeoutMsText = "999";
        Assert.Equal("Enter milliseconds between 1000 and 30000.", vm.NoSpeechTimeoutMsError);
        Assert.Equal(4000, vm.Draft.Audio.NoSpeechTimeoutMs);
        vm.NoSpeechTimeoutMsText = "30001";
        Assert.Equal("Enter milliseconds between 1000 and 30000.", vm.NoSpeechTimeoutMsError);
        Assert.False(vm.CanSave);
        vm.NoSpeechTimeoutMsText = "1000";
        Assert.Null(vm.NoSpeechTimeoutMsError);
        Assert.Equal(1000, vm.Draft.Audio.NoSpeechTimeoutMs);
        vm.NoSpeechTimeoutMsText = "30000";
        Assert.Null(vm.NoSpeechTimeoutMsError);
        Assert.Equal(30000, vm.Draft.Audio.NoSpeechTimeoutMs);
        Assert.True(vm.CanSave);
    }

    [Fact]
    public async Task Server_errors_map_to_all_new_audio_and_ui_keys()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        (string Key, string Message, Func<SettingsViewModel, string?> Error)[] cases =
        [
            ("audio.recording_mode", "audio.recording_mode must be 'hold' or 'tap_silence', got 'x'", v => v.RecordingModeError),
            ("audio.silence_detector", "audio.silence_detector must be 'vad' or 'rms', got 'x'", v => v.SilenceDetectorError),
            ("audio.vad_threshold", "audio.vad_threshold must be between 0.1 and 0.95, got 0.96", v => v.VadThresholdError),
            ("audio.silence_stop_ms", "audio.silence_stop_ms must be between 300 and 5000, got 9999", v => v.SilenceStopMsError),
            ("audio.silence_threshold_rms", "audio.silence_threshold_rms must be between 0.001 and 0.2, got 0.5", v => v.SilenceThresholdRmsError),
            ("audio.min_speech_ms", "audio.min_speech_ms must be between 50 and 3000, got 5", v => v.MinSpeechMsError),
            ("audio.no_speech_timeout_ms", "audio.no_speech_timeout_ms must be between 1000 and 30000, got 500", v => v.NoSpeechTimeoutMsError),
            ("ui.speak_typed_replies", "ui.speak_typed_replies must be a boolean", v => v.SpeakTypedRepliesError),
            ("ui.minimize_to_tray", "ui.minimize_to_tray must be a boolean", v => v.MinimizeToTrayError),
            ("ui.close_to_tray", "ui.close_to_tray must be a boolean", v => v.CloseToTrayError),
        ];

        int index = 0;
        foreach ((string _, string message, Func<SettingsViewModel, string?> error) in cases)
        {
            configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(new ConfigValidationException(message));
            vm.ClientLogPath = $"C:\\Game\\Client{++index}.txt";
            Assert.True(vm.IsDirty);
            await vm.FlushPendingSaveAsync();
            Assert.Equal(message, error(vm));
        }

        configService.PatchHandler = null;
        await vm.FlushPendingSaveAsync();

        foreach ((string _, string _, Func<SettingsViewModel, string?> error) in cases)
        {
            Assert.Null(error(vm));
        }
    }

    [Fact]
    public void Update_refreshes_ui_settings_when_clean_without_clobbering_user_edits()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        UiSnapshot snapshot = SettingsHarness.CreateSnapshot() with
        {
            Ui = new UiSettingsView
            {
                RecordingMode = "tap_silence",
                SpeakTypedReplies = true,
                MinimizeToTray = true,
                CloseToTray = true,
            },
        };

        vm.Update(snapshot);

        Assert.Equal("tap_silence", vm.RecordingMode);
        Assert.True(vm.ShowSilenceSettings);
        Assert.True(vm.SpeakTypedReplies);
        Assert.True(vm.MinimizeToTray);
        Assert.True(vm.CloseToTray);
        Assert.Equal("tap_silence", vm.Baseline!.Audio.RecordingMode);
        Assert.True(vm.Baseline.Ui.SpeakTypedReplies);
        Assert.True(vm.Baseline.Ui.MinimizeToTray);
        Assert.True(vm.Baseline.Ui.CloseToTray);
        Assert.False(vm.IsDirty);
        Assert.Null(vm.BuildPatch());

        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));
        vm.TtsSpeedText = "1.25";
        Assert.True(vm.IsDirty);
        vm.Update(SettingsHarness.CreateSnapshot() with
        {
            Ui = new UiSettingsView
            {
                RecordingMode = "hold",
                SpeakTypedReplies = false,
                MinimizeToTray = false,
                CloseToTray = false,
            },
        });

        Assert.True(vm.CloseToTray);
        Assert.True(vm.SpeakTypedReplies);
        Assert.True(vm.MinimizeToTray);
        Assert.Equal("tap_silence", vm.RecordingMode);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public void Update_refreshes_silence_detector_and_vad_threshold_from_ui_snapshot()
    {
        var warmVad = new FakeVoiceActivityDetector();
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(vad: warmVad);
        vm.Update(SettingsHarness.CreateSnapshot() with
        {
            Ui = new UiSettingsView
            {
                RecordingMode = "tap_silence",
                SilenceDetector = "rms",
                VadThreshold = 0.7,
            },
        });

        Assert.Equal("tap_silence", vm.RecordingMode);
        Assert.Equal("rms", vm.SilenceDetector);
        Assert.Equal("0.7", vm.VadThresholdText);
        Assert.Equal(0.7, vm.Draft!.Audio.VadThreshold, 12);
        Assert.Equal(0.7, vm.Baseline!.Audio.VadThreshold, 12);
        Assert.Equal("rms", vm.Draft.Audio.SilenceDetector);
        Assert.Equal("rms", vm.Baseline.Audio.SilenceDetector);
        Assert.True(vm.ShowRmsThresholdSettings);
        Assert.False(vm.ShowVadThresholdSettings);
        Assert.Equal(0.7, vm.VadThresholdMarkerFraction, 9);
        Assert.False(vm.IsDirty);
        Assert.Null(vm.BuildPatch());
        Assert.Equal(0, warmVad.EnsureReadyCalls);
    }

    [Fact]
    public void Mic_test_lifecycle_updates_levels_and_stops_on_listening_and_dispose()
    {
        var audioTest = new FakeAudioTestService();
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(audioTest: audioTest);
        vm.InputDevice = "Yeti Nano";
        Assert.Equal("--", vm.MicTestLevelText);
        Assert.Equal("Test mic", vm.MicTestButtonLabel);
        Assert.False(vm.IsMicTesting);

        vm.ToggleMicTestCommand.Execute(null);
        Assert.Equal(1, audioTest.StartCalls);
        Assert.Equal(["Yeti Nano"], audioTest.StartDevices);
        Assert.True(vm.IsMicTesting);
        Assert.Equal("Stop", vm.MicTestButtonLabel);
        Assert.Equal("0.000", vm.MicTestLevelText);
        Assert.Equal(0, vm.MicTestLevel);

        audioTest.LevelCallback!(0.125f);
        Assert.Equal(0.125, vm.MicTestLevel, 3);
        Assert.Equal("0.125", vm.MicTestLevelText);
        Assert.Equal(0.625, vm.MicTestBarFraction, 9);

        audioTest.LevelCallback!(5f);
        Assert.Equal(1.0, vm.MicTestLevel, 9);
        Assert.Equal("1.000", vm.MicTestLevelText);
        Assert.Equal(1.0, vm.MicTestBarFraction, 9);

        audioTest.LevelCallback!(float.NaN);
        Assert.Equal(0.0, vm.MicTestLevel, 9);
        Assert.Equal("0.000", vm.MicTestLevelText);

        vm.Update(SettingsHarness.CreateSnapshot() with { State = UiState.Listening });
        Assert.Equal(1, audioTest.StopCalls);
        Assert.False(vm.IsMicTesting);
        Assert.Equal("--", vm.MicTestLevelText);
        Assert.Equal("Test mic", vm.MicTestButtonLabel);

        vm.ToggleMicTestCommand.Execute(null);
        Assert.True(vm.IsMicTesting);
        vm.ToggleMicTestCommand.Execute(null);
        Assert.False(vm.IsMicTesting);
        Assert.Equal(2, audioTest.StopCalls);

        vm.ToggleMicTestCommand.Execute(null);
        Assert.True(vm.IsMicTesting);
        vm.Dispose();
        Assert.False(vm.IsMicTesting);
        Assert.Equal(3, audioTest.StopCalls);
        Assert.Equal(0, audioTest.DisposeCalls);

        vm.Dispose();
        Assert.Equal(0, audioTest.DisposeCalls);
    }

    [Fact]
    public void Stale_mic_test_callbacks_are_ignored_after_stop_and_restart()
    {
        var audioTest = new FakeAudioTestService();
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(audioTest: audioTest);

        vm.ToggleMicTestCommand.Execute(null);
        Action<float> firstLevel = audioTest.LevelCallback!;
        Action<string> firstError = audioTest.ErrorCallback!;
        firstLevel(0.25f);
        Assert.Equal("0.250", vm.MicTestLevelText);

        vm.StopMicTest();
        Assert.False(vm.IsMicTesting);
        firstLevel(0.75f);
        firstError("late error");
        Assert.False(vm.IsMicTesting);
        Assert.Equal(0, vm.MicTestLevel);
        Assert.Equal("--", vm.MicTestLevelText);
        Assert.Null(vm.AudioTestError);

        vm.ToggleMicTestCommand.Execute(null);
        Action<float> secondLevel = audioTest.LevelCallback!;
        firstLevel(0.5f);
        Assert.Equal(0, vm.MicTestLevel);
        Assert.Equal("0.000", vm.MicTestLevelText);
        secondLevel(0.125f);
        Assert.Equal(0.125, vm.MicTestLevel, 3);
        Assert.Equal("0.125", vm.MicTestLevelText);
    }

    [Fact]
    public void Mic_test_errors_surface_and_stop_without_clearing_on_manual_stop()
    {
        var audioTest = new FakeAudioTestService();
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(audioTest: audioTest);

        vm.ToggleMicTestCommand.Execute(null);
        audioTest.ErrorCallback!("Microphone unavailable");
        Assert.False(vm.IsMicTesting);
        Assert.Equal("--", vm.MicTestLevelText);
        Assert.Equal("Microphone unavailable", vm.AudioTestError);
        Assert.True(vm.HasAudioTestError);

        vm.StopMicTest();
        Assert.Equal("Microphone unavailable", vm.AudioTestError);

        vm.ToggleMicTestCommand.Execute(null);
        Assert.Null(vm.AudioTestError);
        Assert.False(vm.HasAudioTestError);
        audioTest.ErrorCallback!("   ");
        Assert.Equal("Microphone test failed.", vm.AudioTestError);

        audioTest.ThrowOnStart = true;
        audioTest.StartException = new InvalidOperationException("Device busy");
        vm.ToggleMicTestCommand.Execute(null);
        Assert.False(vm.IsMicTesting);
        Assert.Equal("Device busy", vm.AudioTestError);

        audioTest.StopException = new InvalidOperationException("Stop failed");
        vm.StopMicTest();
        Assert.False(vm.IsMicTesting);
    }

    [Fact]
    public async Task Play_chime_uses_draft_output_and_volume_and_reports_errors()
    {
        var audioTest = new FakeAudioTestService();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        audioTest.ChimeHandler = (_, _, _) => pending.Task;
        (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded(
            configureConfig: view =>
            {
                view.Audio.OutputDevice = "Arctis Nova 7";
                view.Audio.ChimesVolume = 0.35;
            },
            audioTest: audioTest);

        Assert.True(vm.PlayTestChimeCommand.CanExecute(null));
        Task playTask = ((AsyncRelayCommand)vm.PlayTestChimeCommand).ExecuteAsync();
        Assert.True(vm.IsPlayingTestChime);
        Assert.False(vm.PlayTestChimeCommand.CanExecute(null));
        Assert.Equal("Arctis Nova 7", audioTest.LastChimeDevice);
        Assert.Equal(0.35, audioTest.LastChimeVolume, 9);

        pending.SetResult();
        await playTask;
        Assert.False(vm.IsPlayingTestChime);
        Assert.True(vm.PlayTestChimeCommand.CanExecute(null));

        audioTest.ChimeHandler = (_, _, _) => Task.FromException(new InvalidOperationException("No output device"));
        await ((AsyncRelayCommand)vm.PlayTestChimeCommand).ExecuteAsync();

        Assert.Equal("No output device", vm.AudioTestError);
        Assert.Contains(toasts.Toasts, toast => toast.Message.Contains("No output device", StringComparison.Ordinal) && toast.Kind == ToastKind.Error);
        Assert.False(vm.IsPlayingTestChime);

        vm.OutputDevice = "Speakers (Realtek Audio)";
        audioTest.ChimeHandler = (_, _, _) => Task.CompletedTask;
        await ((AsyncRelayCommand)vm.PlayTestChimeCommand).ExecuteAsync();
        Assert.Equal("Speakers (Realtek Audio)", audioTest.LastChimeDevice);
        Assert.Null(vm.AudioTestError);
    }

    [Fact]
    public async Task Test_hotkeys_command_launches_diagnostics_when_loaded()
    {
        var launcher = new FakeHotkeyDiagnosticsLauncher();
        var configService = new FakeConfigService(SettingsHarness.CreateConfig());
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        using ToastService toasts = SettingsHarness.CreateToasts();
        var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            audioTest: null,
            hotkeyDiagnostics: launcher);

        Assert.False(vm.TestHotkeysCommand.CanExecute(null));
        Assert.False(vm.PlayTestChimeCommand.CanExecute(null));

        await vm.EnsureLoadedAsync();

        Assert.True(vm.TestHotkeysCommand.CanExecute(null));
        vm.TestHotkeysCommand.Execute(null);
        Assert.Equal(1, launcher.ShowCalls);

        var noLauncher = SettingsHarness.CreateLoaded();
        Assert.False(noLauncher.Vm.TestHotkeysCommand.CanExecute(null));
    }

    [Fact]
    public void Model_presets_and_effort_options_use_the_curated_catalog()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();

        Assert.Equal(LlmModelCatalog.ModelIds, vm.ModelPresets);
        Assert.Equal(LlmModelCatalog.ModelOptions, vm.ModelPresetOptions);
        Assert.Equal(LlmModelCatalog.EffortOptions, vm.EffortOptions);
        Assert.Equal(23, vm.ModelPresetOptions.Count);
        Assert.Equal("gemini-4-neon-low", vm.ModelPresetOptions[0].Value);
        Assert.Equal("Gemini Neon (Low)", vm.ModelPresetOptions[0].Label);
        Assert.Equal(["", "none", "low", "medium", "high", "xhigh", "max"], vm.EffortOptions.Select(option => option.Value));
        Assert.Equal("Model default", vm.EffortOptions[0].Label);
        Assert.Equal("gemini-4-neon-low", vm.SelectedModelPreset);
        Assert.Equal("", vm.Effort);
    }

    [Fact]
    public void SelectedModelPreset_sets_model_and_returns_null_for_custom_ids()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));

        vm.SelectedModelPreset = "claude-opus-5-5-high";
        Assert.Equal("claude-opus-5-5-high", vm.Model);
        Assert.Equal("claude-opus-5-5-high", vm.SelectedModelPreset);

        vm.Model = "custom-future-model";
        Assert.Null(vm.SelectedModelPreset);
        Assert.Equal("custom-future-model", vm.Draft!.Llm.Model);
    }

    [Fact]
    public void Effort_normalizes_known_values_and_builds_effort_only_patch()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            configureConfig: view => view.Llm.Model = "gemini-4-pro");
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));

        vm.Effort = " HIGH ";
        Assert.Equal("high", vm.Effort);
        Assert.Equal("high", vm.Draft!.Llm.Effort);
        ConfigPatch? effortPatch = vm.BuildPatch();
        Assert.NotNull(effortPatch);
        LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(effortPatch!.Llm);
        Assert.Equal("high", llm.Effort);
        Assert.Null(llm.Model);
        Assert.True(vm.IsDirty);

        vm.Effort = "none";
        LlmConfigPatch nonePatch = Assert.IsType<LlmConfigPatch>(vm.BuildPatch()!.Llm);
        Assert.Equal("none", nonePatch.Effort);

        vm.Effort = "BOGUS";
        Assert.Equal("BOGUS", vm.Effort);
        Assert.Equal("BOGUS", Assert.IsType<LlmConfigPatch>(vm.BuildPatch()!.Llm).Effort);

        vm.Effort = "";
        Assert.Null(vm.BuildPatch());
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public void Model_change_does_not_include_unchanged_effort_in_patch()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));

        vm.Model = "gemini-4-neon-high";
        LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(vm.BuildPatch()!.Llm);
        Assert.Equal("gemini-4-neon-high", llm.Model);
        Assert.Null(llm.Effort);
    }

    [Fact]
    public void Update_syncs_clean_model_and_effort_from_engine_without_clobbering_dirty_edits()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        vm.Update(SettingsHarness.CreateSnapshot(
            engine: SettingsHarness.CreateEngine(llmModel: "gemini-4-neon-high") with { LlmEffort = "medium" }));

        Assert.Equal("gemini-4-neon-high", vm.Model);
        Assert.Equal("medium", vm.Effort);
        Assert.Equal("gemini-4-neon-high", vm.Draft!.Llm.Model);
        Assert.Equal("medium", vm.Draft.Llm.Effort);
        Assert.Equal("gemini-4-neon-high", vm.Baseline!.Llm.Model);
        Assert.Equal("medium", vm.Baseline.Llm.Effort);
        Assert.Equal("gemini-4-neon-high", vm.SelectedModelPreset);
        Assert.False(vm.IsDirty);
        Assert.Null(vm.BuildPatch());

        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        vm.Update(SettingsHarness.CreateSnapshot(
            engine: SettingsHarness.CreateEngine(llmModel: "claude-sonnet-5-5-high") with { LlmEffort = "max" }));
        Assert.Contains(nameof(SettingsViewModel.Model), changed);
        Assert.Contains(nameof(SettingsViewModel.SelectedModelPreset), changed);
        Assert.Contains(nameof(SettingsViewModel.Effort), changed);
        Assert.Equal("claude-sonnet-5-5-high", vm.Model);
        Assert.Equal("max", vm.Effort);
        Assert.False(vm.IsDirty);

        vm.Model = "custom-draft";
        vm.Update(SettingsHarness.CreateSnapshot(
            engine: SettingsHarness.CreateEngine(llmModel: "gemini-4-carbon-low") with { LlmEffort = "low" }));
        Assert.Equal("custom-draft", vm.Model);
        Assert.Equal("max", vm.Effort);
        Assert.Equal("claude-sonnet-5-5-high", vm.Baseline!.Llm.Model);
        Assert.Equal("max", vm.Baseline.Llm.Effort);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task Save_model_and_effort_patch_returns_no_restart_banner()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) = SettingsHarness.CreateLoaded();
        var sent = new List<LlmConfigPatch>();
        configService.PatchHandler = patch =>
        {
            LlmConfigPatch llmPatch = Assert.IsType<LlmConfigPatch>(patch.Llm);
            sent.Add(llmPatch);
            FakeConfigService.ApplyPatch(configService.View, patch);
            return Task.FromResult(new ConfigPatchResult { Config = configService.View, RestartRequired = [] });
        };

        vm.Model = "gemini-pro-orchestrator-neon";
        vm.Effort = "max";
        await vm.FlushPendingSaveAsync();

        Assert.Equal(2, sent.Count);
        Assert.Equal("gemini-pro-orchestrator-neon", sent[0].Model);
        Assert.Null(sent[0].Effort);
        Assert.Equal("max", sent[1].Effort);
        Assert.False(vm.HasRestartRequired);
        Assert.Empty(vm.RestartRequired);
        Assert.False(vm.IsDirty);
        Assert.Equal("gemini-pro-orchestrator-neon", vm.Model);
        Assert.Equal("max", vm.Effort);
        Assert.Equal("max", vm.Baseline!.Llm.Effort);
        Assert.Equal("Saved", vm.SaveStatusText);
        Assert.DoesNotContain(toasts.Toasts, toast => toast.Kind == ToastKind.Success);
    }

    [Fact]
    public async Task Save_keeps_device_collections_and_selection_untouched_when_devices_are_unchanged()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        int inputChanges = 0;
        int outputChanges = 0;
        vm.InputDeviceOptions.CollectionChanged += (_, _) => inputChanges++;
        vm.OutputDeviceOptions.CollectionChanged += (_, _) => outputChanges++;
        DeviceOption[] inputsBefore = vm.InputDeviceOptions.ToArray();
        DeviceOption[] outputsBefore = vm.OutputDeviceOptions.ToArray();
        configService.PatchHandler = patch => Task.FromResult(ApplyAudioAndUiPatch(configService.View, patch));

        vm.MinimizeToTray = true;
        await vm.FlushPendingSaveAsync();

        Assert.Equal(0, inputChanges);
        Assert.Equal(0, outputChanges);
        Assert.Equal(inputsBefore, vm.InputDeviceOptions);
        Assert.Equal(outputsBefore, vm.OutputDeviceOptions);
        Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedInputDevice);
        Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedOutputDevice);
        Assert.Equal("", vm.InputDevice);
        Assert.Equal("", vm.OutputDevice);

        vm.SelectedInputDevice = "Yeti Nano";
        vm.SelectedOutputDevice = "Arctis Nova 7";
        await vm.FlushPendingSaveAsync();

        Assert.Equal(0, inputChanges);
        Assert.Equal(0, outputChanges);
        Assert.Equal(inputsBefore, vm.InputDeviceOptions);
        Assert.Equal(outputsBefore, vm.OutputDeviceOptions);
        Assert.Equal("Yeti Nano", vm.SelectedInputDevice);
        Assert.Equal("Arctis Nova 7", vm.SelectedOutputDevice);
        Assert.Equal("Yeti Nano", vm.InputDevice);
        Assert.Equal("Arctis Nova 7", vm.OutputDevice);

        vm.SelectedInputDevice = SettingsViewModel.DefaultDeviceSentinel;
        vm.SelectedOutputDevice = SettingsViewModel.DefaultDeviceSentinel;
        await vm.FlushPendingSaveAsync();

        Assert.Equal(0, inputChanges);
        Assert.Equal(0, outputChanges);
        Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedInputDevice);
        Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedOutputDevice);

        vm.SelectedInputDevice = null!;
        vm.SelectedOutputDevice = null!;
        Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedInputDevice);
        Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedOutputDevice);
        Assert.Equal("", vm.InputDevice);
        Assert.Equal("", vm.OutputDevice);
    }

    [Fact]
    public async Task Save_rebuilds_device_options_when_saved_device_changes_without_losing_selection()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        int inputChanges = 0;
        int outputChanges = 0;
        vm.InputDeviceOptions.CollectionChanged += (_, _) => inputChanges++;
        vm.OutputDeviceOptions.CollectionChanged += (_, _) => outputChanges++;
        configService.PatchHandler = patch => Task.FromResult(ApplyAudioAndUiPatch(configService.View, patch));

        vm.SelectedInputDevice = "USB Mic Custom";
        await vm.FlushPendingSaveAsync();

        Assert.True(inputChanges > 0);
        Assert.Equal(0, outputChanges);
        Assert.Contains(vm.InputDeviceOptions, option => option.Value == "USB Mic Custom");
        Assert.Equal("USB Mic Custom", vm.SelectedInputDevice);
        Assert.Equal("USB Mic Custom", vm.InputDevice);

        vm.SelectedInputDevice = SettingsViewModel.DefaultDeviceSentinel;
        await vm.FlushPendingSaveAsync();

        Assert.DoesNotContain(vm.InputDeviceOptions, option => option.Value == "USB Mic Custom");
        Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedInputDevice);
        Assert.Equal("", vm.InputDevice);
    }

    [Fact]
    public void Voice_options_load_from_catalog_preserve_custom_ids_and_update_in_place()
    {
        var catalog = new FakeVoiceCatalog();
        ConfigView config = SettingsHarness.CreateConfig(view => view.Tts.Voice = "configured_custom");
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(config, voiceCatalog: catalog);

        Assert.Equal("configured_custom", catalog.IncludeVoiceIds[^1]);
        Assert.Equal(
            ["af_heart", "af_bella", "am_adam", "configured_custom"],
            vm.VoiceOptions.Select(option => option.Id));
        Assert.Equal("af_heart (Heart, US Female)", vm.VoiceOptions[0].Label);
        Assert.Equal("configured_custom (Custom voice)", vm.VoiceOptions[^1].Label);

        int resets = 0;
        int replaces = 0;
        int adds = 0;
        vm.VoiceOptions.CollectionChanged += (_, args) =>
        {
            switch (args.Action)
            {
                case NotifyCollectionChangedAction.Reset:
                    resets++;
                    break;
                case NotifyCollectionChangedAction.Replace:
                    replaces++;
                    break;
                case NotifyCollectionChangedAction.Add:
                    adds++;
                    break;
            }
        };
        VoiceOption heart = vm.VoiceOptions[0];
        VoiceOption configured = vm.VoiceOptions[^1];

        int catalogCallsAfterLoad = catalog.IncludeVoiceIds.Count;
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));
        vm.TtsVoice = "af_bella";
        Assert.Equal(0, resets);
        Assert.Equal(0, replaces);
        Assert.Equal(0, adds);
        Assert.Same(heart, vm.VoiceOptions[0]);
        Assert.Same(configured, vm.VoiceOptions[^1]);
        Assert.Equal(catalogCallsAfterLoad, catalog.IncludeVoiceIds.Count);

        vm.TtsVoice = "typed_custom";
        Assert.Equal(0, resets);
        Assert.Same(heart, vm.VoiceOptions[0]);
        Assert.Same(configured, vm.VoiceOptions[3]);
        Assert.Contains(vm.VoiceOptions, option => option.Id == "configured_custom");
        Assert.Equal("typed_custom (Custom voice)", Assert.Single(vm.VoiceOptions, option => option.Id == "typed_custom").Label);
        Assert.Equal(catalogCallsAfterLoad, catalog.IncludeVoiceIds.Count);

        vm.TtsVoice = "second_custom";
        Assert.Equal(0, resets);
        Assert.Same(heart, vm.VoiceOptions[0]);
        Assert.Same(configured, vm.VoiceOptions[3]);
        Assert.DoesNotContain(vm.VoiceOptions, option => option.Id == "typed_custom");
        Assert.Equal("second_custom (Custom voice)", vm.VoiceOptions[^1].Label);
        Assert.Equal("second_custom", vm.Draft!.Tts.Voice);
        Assert.Equal(catalogCallsAfterLoad, catalog.IncludeVoiceIds.Count);
    }

    [Fact]
    public void TtsVoice_keystrokes_use_cached_catalog_without_rescanning()
    {
        var catalog = new FakeVoiceCatalog();
        ConfigView config = SettingsHarness.CreateConfig(view => view.Tts.Voice = "af_heart");
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(config, voiceCatalog: catalog);
        int callsAfterLoad = catalog.IncludeVoiceIds.Count;
        Assert.True(callsAfterLoad > 0);

        foreach (string keystroke in new[] { "a", "af", "af_", "af_b", "af_be" })
        {
            vm.TtsVoice = keystroke;
        }

        Assert.Equal(callsAfterLoad, catalog.IncludeVoiceIds.Count);
        Assert.Contains(
            vm.VoiceOptions,
            option => option.Id == "af_be" && option.Label == "af_be (Custom voice)");
        Assert.Equal("af_be", vm.Draft!.Tts.Voice);
    }

    [Fact]
    public void Voice_options_fall_back_to_configured_voice_without_catalog()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
            configureConfig: view => view.Tts.Voice = "custom_only");

        VoiceOption option = Assert.Single(vm.VoiceOptions);
        Assert.Equal("custom_only", option.Id);
        Assert.Equal("custom_only", option.Label);

        vm.TtsVoice = "another_custom";
        Assert.Contains(vm.VoiceOptions, item => item.Id == "another_custom");
        Assert.Contains(vm.VoiceOptions, item => item.Id == "custom_only" && item.Label == "custom_only (Custom voice)");
    }

    [Fact]
    public async Task Mute_voice_replies_drafts_builds_audio_patch_and_syncs_from_ui()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        Assert.False(vm.MuteVoiceReplies);
        Assert.Null(vm.MuteVoiceRepliesError);

        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        vm.MuteVoiceReplies = true;

        Assert.True(vm.MuteVoiceReplies);
        Assert.True(vm.Draft!.Audio.TtsMuted);
        Assert.True(vm.IsDirty);
        Assert.True(vm.CanSave);
        Assert.Contains(nameof(SettingsViewModel.MuteVoiceReplies), changed);

        ConfigPatch patch = Assert.IsType<ConfigPatch>(vm.BuildPatch());
        AudioConfigPatch audio = Assert.IsType<AudioConfigPatch>(patch.Audio);
        Assert.True(audio.TtsMuted);
        Assert.Null(audio.InputDevice);
        Assert.Null(audio.OutputDevice);
        Assert.Null(audio.ChimesEnabled);
        Assert.Null(patch.Tts);
        Assert.Null(patch.Ui);
        Assert.Null(patch.Llm);
        Assert.Null(patch.Hotkeys);

        configService.PatchHandler = _ => Task.FromResult(new ConfigPatchResult
        {
            Config = SettingsHarness.CreateConfig(view => view.Audio.TtsMuted = true),
            RestartRequired = [],
        });
        await vm.SaveCommand.ExecuteAsync();

        Assert.False(vm.IsDirty);
        Assert.True(vm.Draft.Audio.TtsMuted);
        Assert.True(vm.Baseline!.Audio.TtsMuted);
        Assert.Null(vm.BuildPatch());

        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));
        vm.MuteVoiceReplies = false;
        Assert.False(vm.Draft.Audio.TtsMuted);
        Assert.True(Assert.IsType<AudioConfigPatch>(vm.BuildPatch()!.Audio).TtsMuted == false);

        (SettingsViewModel cleanVm, FakeConfigService cleanConfigService, _, _) = SettingsHarness.CreateLoaded();
        var cleanChanged = new List<string?>();
        cleanVm.PropertyChanged += (_, args) => cleanChanged.Add(args.PropertyName);
        cleanVm.Update(SettingsHarness.CreateSnapshot() with
        {
            Ui = new UiSettingsView { TtsMuted = true },
        });

        Assert.True(cleanVm.MuteVoiceReplies);
        Assert.True(cleanVm.Draft!.Audio.TtsMuted);
        Assert.True(cleanVm.Baseline!.Audio.TtsMuted);
        Assert.False(cleanVm.IsDirty);
        Assert.Null(cleanVm.BuildPatch());
        Assert.Contains(nameof(SettingsViewModel.MuteVoiceReplies), cleanChanged);

        cleanConfigService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));
        cleanVm.MuteVoiceReplies = false;
        Assert.True(cleanVm.IsDirty);
        cleanVm.Update(SettingsHarness.CreateSnapshot() with
        {
            Ui = new UiSettingsView { TtsMuted = true },
        });
        Assert.False(cleanVm.MuteVoiceReplies);
        Assert.True(cleanVm.IsDirty);
    }

    [Fact]
    public async Task Server_errors_map_tts_muted_and_voice_and_clear_on_edit()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            voiceCatalog: new FakeVoiceCatalog());
        const string mutedMessage = "audio.tts_muted must be a boolean";
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException(mutedMessage));
        vm.MuteVoiceReplies = true;

        Assert.Equal(mutedMessage, vm.MuteVoiceRepliesError);
        Assert.Equal(mutedMessage, vm.SaveError);
        Assert.True(vm.IsDirty);

        configService.PatchHandler = null;
        vm.MuteVoiceReplies = false;
        Assert.Null(vm.MuteVoiceRepliesError);

        const string voiceMessage = "tts.voice must be a string";
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException(voiceMessage));
        vm.TtsVoice = "custom_voice";
        await vm.SaveCommand.ExecuteAsync();

        Assert.Equal(voiceMessage, vm.TtsVoiceError);
        configService.PatchHandler = null;
        vm.TtsVoice = "af_bella";
        Assert.Null(vm.TtsVoiceError);
    }

    [Fact]
    public async Task Voice_preview_command_tracks_availability_and_uses_unsaved_draft_values()
    {
        var preview = new FakeVoicePreviewService { CanPreview = false };
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
            voicePreview: preview,
            voiceCatalog: new FakeVoiceCatalog());

        Assert.False(vm.CanTestVoice);
        Assert.False(vm.ToggleVoiceTestCommand.CanExecute(null));
        await vm.ToggleVoicePreviewAsync();
        Assert.Equal(0, preview.PlayCalls);

        int notifications = 0;
        vm.ToggleVoiceTestCommand.CanExecuteChanged += (_, _) => notifications++;
        preview.CanPreview = true;
        vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(ttsReady: true)));

        Assert.True(vm.CanTestVoice);
        Assert.True(vm.ToggleVoiceTestCommand.CanExecute(null));
        Assert.True(notifications > 0);

        vm.TtsSpeedText = "3.0";
        Assert.NotNull(vm.TtsSpeedError);
        Assert.False(vm.CanTestVoice);
        Assert.False(vm.ToggleVoiceTestCommand.CanExecute(null));

        vm.TtsSpeedText = "1.25";
        Assert.Null(vm.TtsSpeedError);
        Assert.True(vm.CanTestVoice);
        Assert.True(vm.ToggleVoiceTestCommand.CanExecute(null));

        vm.TtsVoice = "";
        Assert.False(vm.CanTestVoice);
        Assert.False(vm.ToggleVoiceTestCommand.CanExecute(null));

        vm.TtsVoice = "af_bella";
        Assert.True(vm.CanTestVoice);

        notifications = 0;
        preview.CanPreview = false;
        vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(ttsReady: false)));
        Assert.False(vm.CanTestVoice);
        Assert.False(vm.ToggleVoiceTestCommand.CanExecute(null));
        Assert.True(notifications > 0);

        preview.CanPreview = true;
        vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(ttsReady: true)));
        Assert.True(vm.CanTestVoice);
        vm.OutputDevice = "Speakers (Realtek Audio)";
        preview.Handler = (_, _) => Task.FromResult(new VoicePreviewResult(true));

        await vm.ToggleVoicePreviewAsync();

        Assert.Equal(1, preview.PlayCalls);
        Assert.NotNull(preview.LastRequest);
        Assert.Equal(VoicePreviewDefaults.SampleText, preview.LastRequest!.Text);
        Assert.Equal("af_bella", preview.LastRequest.Voice);
        Assert.Equal(1.25, preview.LastRequest.Speed, 9);
        Assert.Equal("Speakers (Realtek Audio)", preview.LastRequest.OutputDevice);
        Assert.Equal("Preview complete", vm.VoicePreviewStatus);
        Assert.True(vm.HasVoicePreviewStatus);
        Assert.Equal("Test voice", vm.VoiceTestButtonLabel);
        Assert.False(vm.IsTestingVoice);
        Assert.Null(vm.VoicePreviewError);
        Assert.False(vm.HasVoicePreviewError);

        (SettingsViewModel noPreview, _, _, _) = SettingsHarness.CreateLoaded();
        Assert.False(noPreview.CanTestVoice);
        Assert.False(noPreview.ToggleVoiceTestCommand.CanExecute(null));
        await noPreview.ToggleVoicePreviewAsync();
        Assert.False(noPreview.IsTestingVoice);
    }

    [Fact]
    public async Task Voice_preview_can_stop_in_flight_and_ignores_stale_results()
    {
        var preview = new FakeVoicePreviewService();
        (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded(
            voicePreview: preview,
            voiceCatalog: new FakeVoiceCatalog());
        preview.Handler = (_, ct) =>
        {
            var tcs = new TaskCompletionSource<VoicePreviewResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => tcs.TrySetCanceled(ct));
            return tcs.Task;
        };

        Task play = vm.ToggleVoicePreviewAsync();
        Assert.True(vm.IsTestingVoice);
        Assert.Equal("Stop test", vm.VoiceTestButtonLabel);
        Assert.Equal("Playing voice preview", vm.VoicePreviewStatus);
        Assert.True(vm.HasVoicePreviewStatus);
        Assert.True(vm.ToggleVoiceTestCommand.CanExecute(null));

        preview.CanPreview = false;
        Assert.True(vm.ToggleVoiceTestCommand.CanExecute(null));

        await vm.ToggleVoicePreviewAsync();

        Assert.Equal(1, preview.StopCalls);
        Assert.False(vm.IsTestingVoice);
        Assert.Equal("Test voice", vm.VoiceTestButtonLabel);
        Assert.Equal(string.Empty, vm.VoicePreviewStatus);
        Assert.False(vm.HasVoicePreviewStatus);
        Assert.True(preview.LastToken.IsCancellationRequested);
        await play;
        Assert.Null(vm.VoicePreviewError);
        Assert.Empty(toasts.Toasts);

        preview.CanPreview = true;
        var first = new TaskCompletionSource<VoicePreviewResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<VoicePreviewResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        preview.Handler = (_, _) => ++calls == 1 ? first.Task : second.Task;
        Task firstPlay = vm.ToggleVoicePreviewAsync();
        Assert.True(vm.IsTestingVoice);
        vm.StopVoicePreview();
        Task secondPlay = vm.ToggleVoicePreviewAsync();
        Assert.True(vm.IsTestingVoice);

        first.SetResult(new VoicePreviewResult(false, false, "stale error"));
        await firstPlay;
        Assert.True(vm.IsTestingVoice);
        Assert.Null(vm.VoicePreviewError);
        Assert.Equal("Playing voice preview", vm.VoicePreviewStatus);

        second.SetResult(new VoicePreviewResult(true));
        await secondPlay;
        Assert.False(vm.IsTestingVoice);
        Assert.Equal("Preview complete", vm.VoicePreviewStatus);
    }

    [Fact]
    public async Task Voice_preview_errors_cancellation_and_stop_exceptions_surface_cleanly()
    {
        var preview = new FakeVoicePreviewService();
        (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded(
            voicePreview: preview,
            voiceCatalog: new FakeVoiceCatalog());

        const string loadingError = "Voice is still loading. Try again once TTS is ready.";
        preview.Handler = (_, _) => Task.FromResult(new VoicePreviewResult(false, false, loadingError));
        await vm.ToggleVoicePreviewAsync();

        Assert.False(vm.IsTestingVoice);
        Assert.Equal(loadingError, vm.VoicePreviewError);
        Assert.True(vm.HasVoicePreviewError);
        Assert.False(vm.HasVoicePreviewStatus);
        Assert.Equal(string.Empty, vm.VoicePreviewStatus);
        Assert.Contains(toasts.Toasts, toast => toast.Message == loadingError && toast.Kind == ToastKind.Error);

        toasts.Clear();
        preview.Handler = (_, _) => Task.FromResult(new VoicePreviewResult(false, false, "   "));
        await vm.ToggleVoicePreviewAsync();

        Assert.Equal("Could not play voice preview.", vm.VoicePreviewError);
        Assert.Contains(
            toasts.Toasts,
            toast => toast.Message == "Could not play voice preview." && toast.Kind == ToastKind.Error);

        toasts.Clear();
        preview.Handler = (_, _) => Task.FromResult(new VoicePreviewResult(false, true));
        await vm.ToggleVoicePreviewAsync();

        Assert.False(vm.IsTestingVoice);
        Assert.Equal(string.Empty, vm.VoicePreviewStatus);
        Assert.Null(vm.VoicePreviewError);
        Assert.Empty(toasts.Toasts);

        toasts.Clear();
        preview.Handler = (_, _) => Task.FromException<VoicePreviewResult>(new InvalidOperationException("device busy"));
        await vm.ToggleVoicePreviewAsync();

        Assert.False(vm.IsTestingVoice);
        Assert.Equal("Could not play voice preview: device busy", vm.VoicePreviewError);
        Assert.Contains(
            toasts.Toasts,
            toast => toast.Message == "Could not play voice preview: device busy" && toast.Kind == ToastKind.Error);

        toasts.Clear();
        preview.Handler = (_, _) => Task.FromException<VoicePreviewResult>(new OperationCanceledException());
        await vm.ToggleVoicePreviewAsync();

        Assert.False(vm.IsTestingVoice);
        Assert.Equal(string.Empty, vm.VoicePreviewStatus);
        Assert.Null(vm.VoicePreviewError);
        Assert.Empty(toasts.Toasts);

        preview.Handler = (_, _) => Task.FromResult(new VoicePreviewResult(false, false, "bad voice"));
        await vm.ToggleVoicePreviewAsync();
        Assert.Equal("bad voice", vm.VoicePreviewError);

        preview.StopException = new InvalidOperationException("stop failed");
        vm.StopVoicePreview();
        Assert.Equal("bad voice", vm.VoicePreviewError);

        preview.Handler = (_, _) => Task.FromResult(new VoicePreviewResult(true));
        await vm.ToggleVoicePreviewAsync();
        Assert.Null(vm.VoicePreviewError);
        Assert.Equal("Preview complete", vm.VoicePreviewStatus);
    }

    [Fact]
    public async Task Voice_preview_stops_on_listening_mic_start_dispose_and_mutual_exclusion()
    {
        var audioTest = new FakeAudioTestService();
        var preview = new FakeVoicePreviewService();
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
            audioTest: audioTest,
            voicePreview: preview,
            voiceCatalog: new FakeVoiceCatalog());

        Task PlayPendingAsync()
        {
            preview.Handler = (_, ct) =>
            {
                var tcs = new TaskCompletionSource<VoicePreviewResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => tcs.TrySetCanceled(ct));
                return tcs.Task;
            };
            return vm.ToggleVoicePreviewAsync();
        }

        Task play = PlayPendingAsync();
        Assert.True(vm.IsTestingVoice);
        vm.Update(SettingsHarness.CreateSnapshot() with { State = UiState.Listening });
        Assert.False(vm.IsTestingVoice);
        Assert.Equal(1, preview.StopCalls);
        Assert.Equal(string.Empty, vm.VoicePreviewStatus);
        await play;

        Task micStartPlay = PlayPendingAsync();
        Assert.True(vm.IsTestingVoice);
        vm.ToggleMicTestCommand.Execute(null);
        Assert.False(vm.IsTestingVoice);
        Assert.Equal(2, preview.StopCalls);
        Assert.True(vm.IsMicTesting);
        Assert.Equal(1, audioTest.StartCalls);
        await micStartPlay;

        Task voiceStartPlay = PlayPendingAsync();
        Assert.False(vm.IsMicTesting);
        Assert.True(vm.IsTestingVoice);
        Assert.True(audioTest.StopCalls >= 1);
        preview.Handler = (_, _) => Task.FromResult(new VoicePreviewResult(true));
        vm.StopVoicePreview();
        await voiceStartPlay;

        vm.ToggleMicTestCommand.Execute(null);
        Assert.True(vm.IsMicTesting);
        int audioStops = audioTest.StopCalls;
        Task disposePlay = PlayPendingAsync();
        Assert.True(vm.IsTestingVoice);
        int previewStops = preview.StopCalls;
        vm.Dispose();
        Assert.False(vm.IsTestingVoice);
        Assert.False(vm.IsMicTesting);
        Assert.True(preview.StopCalls > previewStops);
        Assert.True(audioTest.StopCalls > audioStops);
        Assert.Equal(0, preview.DisposeCalls);
        await disposePlay;

        await vm.ToggleVoicePreviewAsync();
        Assert.False(vm.IsTestingVoice);
    }

    [Fact]
    public void Provider_catalog_defaults_and_provider_scoped_presets()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));

        Assert.Equal(
            ["agy", "claude", "codex", "pi", "gemini", "openai", "openrouter", "local"],
            vm.ProviderOptions.Select(option => option.Value));
        Assert.Equal(
            [
                "Antigravity (agy)",
                "Claude Code (claude)",
                "Codex CLI (codex)",
                "pi",
                "Google Gemini (API Key)",
                "OpenAI (API Key)",
                "OpenRouter (API Key)",
                "Local LLM (Ollama / LM Studio)",
            ],
            vm.ProviderOptions.Select(option => option.Label));
        Assert.Equal("agy", vm.Provider);
        Assert.Equal(LlmModelCatalog.ModelIds, vm.ModelPresets);
        Assert.Equal(
            LlmModelCatalog.ModelOptions.Select(option => option.Value),
            vm.ModelPresetOptions.Select(option => option.Value));
        Assert.Equal("gemini-4-neon-low", vm.DefaultModelPlaceholder);
        Assert.Equal("gemini-4-neon-low", vm.SelectedModelPreset);
        Assert.Null(vm.BuildPatch());

        vm.Provider = "claude";

        Assert.Equal("claude", vm.Provider);
        Assert.Equal("sonnet", vm.Model);
        Assert.Equal("sonnet", vm.SelectedModelPreset);
        Assert.Equal("sonnet", vm.DefaultModelPlaceholder);
        Assert.Equal(["sonnet", "opus", "fable"], vm.ModelPresets);
        Assert.Equal(["sonnet", "opus", "fable"], vm.ModelPresetOptions.Select(option => option.Value));
        Assert.Equal("Sonnet (latest)", vm.ModelPresetOptions[0].Label);
        LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(vm.BuildPatch()!.Llm);
        Assert.Equal("claude", llm.Provider);
        Assert.Equal("sonnet", llm.Model);
    }

    [Fact]
    public void Provider_switch_to_codex_leaves_model_empty_and_shows_codex_default_placeholder()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) =
            SettingsHarness.CreateLoaded();
        using (vm)
        using (toasts)
        {
            configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
                new ConfigValidationException("blocked"));

            vm.Provider = "codex";

            Assert.Equal("codex", vm.Provider);
            Assert.Equal("", vm.Model);
            Assert.Null(vm.SelectedModelPreset);
            Assert.Equal("Codex default", vm.DefaultModelPlaceholder);
            Assert.Equal("Codex default", vm.ModelDisplayText);
            Assert.True(vm.IsModelDefaultPlaceholder);
            Assert.Equal(["gpt-6.3-astra", "gpt-6-luna", "gpt-5.6-luna"], vm.ModelPresets);
            Assert.Equal(
                ["gpt-6.3-astra", "gpt-6-luna", "gpt-5.6-luna"],
                vm.ModelPresetOptions.Select(option => option.Value));
        }
    }

    [Fact]
    public void Codex_model_catalog_uses_discovered_models_and_falls_back_to_curated()
    {
        var discovered = new LlmModelDiscoverySnapshot(
            LlmProviderCatalog.Codex,
            [
                new DiscoveredLlmModel(LlmProviderCatalog.Codex, "gpt-6.3-astra", "GPT-6.3-Astra"),
                new DiscoveredLlmModel(LlmProviderCatalog.Codex, "gpt-6.2-sol", "GPT-6.2-Sol"),
            ],
            DateTimeOffset.UtcNow,
            FromCache: false,
            Stale: false,
            Error: null);
        Assert.Equal(
            ["gpt-6.3-astra", "gpt-6.2-sol"],
            LlmModelCatalog.IdsFor(LlmProviderCatalog.Codex, discovered));

        var failed = new LlmModelDiscoverySnapshot(
            LlmProviderCatalog.Codex,
            [],
            DateTimeOffset.UtcNow,
            FromCache: false,
            Stale: false,
            Error: "timed out");
        Assert.Equal(
            ["gpt-6.3-astra", "gpt-6-luna", "gpt-5.6-luna"],
            LlmModelCatalog.IdsFor(LlmProviderCatalog.Codex, failed));
        Assert.Equal(
            ["gpt-6.3-astra", "gpt-6-luna", "gpt-5.6-luna"],
            LlmModelCatalog.IdsFor(LlmProviderCatalog.Codex));
        Assert.Equal(
            ["gpt-6.3-astra", "gpt-6-luna", "gpt-5.6-luna"],
            LlmModelCatalog.IdsFor(LlmProviderCatalog.Codex, null));
    }

    [Fact]
    public void Provider_switch_resolves_models_and_agy_suffix_effort_conflict()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) = SettingsHarness.CreateLoaded(
            configureConfig: view =>
            {
                view.Llm.Provider = "agy";
                view.Llm.Model = "gemini-4-neon-low";
                view.Llm.Effort = "high";
            });
        try
        {
            configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
                new ConfigValidationException("blocked"));
            vm.Provider = "claude";

            Assert.Equal("sonnet", vm.Model);
            Assert.Equal("high", vm.Effort);
            Assert.Equal("sonnet", vm.SelectedModelPreset);
            LlmConfigPatch toClaude = Assert.IsType<LlmConfigPatch>(vm.BuildPatch()!.Llm);
            Assert.Equal("claude", toClaude.Provider);
            Assert.Equal("sonnet", toClaude.Model);
            Assert.Null(toClaude.Effort);

            vm.Provider = "agy";

            Assert.Equal("gemini-4-neon-low", vm.Model);
            Assert.Equal("", vm.Effort);
            Assert.Equal("gemini-4-neon-low", vm.SelectedModelPreset);
            Assert.Equal("", vm.Draft!.Llm.Effort);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Provider_switch_preserves_uncurated_custom_model()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) = SettingsHarness.CreateLoaded(
            configureConfig: view =>
            {
                view.Llm.Provider = "agy";
                view.Llm.Model = "custom-future-model";
                view.Llm.Effort = "high";
            });
        try
        {
            configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
                new ConfigValidationException("blocked"));
            vm.Provider = "claude";

            Assert.Equal("claude", vm.Provider);
            Assert.Equal("custom-future-model", vm.Model);
            Assert.Null(vm.SelectedModelPreset);
            Assert.Equal(["sonnet", "opus", "fable"], vm.ModelPresetOptions.Select(option => option.Value));
            LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(vm.BuildPatch()!.Llm);
            Assert.Equal("claude", llm.Provider);
            Assert.Null(llm.Model);
            Assert.Null(llm.Effort);

            vm.SelectedModelPreset = "opus";
            Assert.Equal("opus", vm.Model);
            Assert.Equal("opus", vm.SelectedModelPreset);
            Assert.Equal("claude", vm.Provider);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Selected_model_preset_follows_provider_catalog()
    {
        (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded(
            configureConfig: view =>
            {
                view.Llm.Provider = "claude";
                view.Llm.Model = "sonnet";
                view.Llm.Effort = "high";
            });
        try
        {
            Assert.Equal("sonnet", vm.SelectedModelPreset);
            Assert.Equal("Sonnet (latest)", vm.ModelPresetOptions.Single(option => option.Value == "sonnet").Label);

            vm.SelectedModelPreset = "fable";

            Assert.Equal("claude", vm.Provider);
            Assert.Equal("fable", vm.Model);
            Assert.Equal("fable", vm.SelectedModelPreset);
            Assert.Equal("high", vm.Effort);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Update_clean_view_syncs_provider_and_dirty_draft_is_not_clobbered()
    {
        (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded();
        try
        {
            vm.Update(SettingsHarness.CreateSnapshot());
            var changed = new List<string?>();
            vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
            EngineStatus engine = SettingsHarness.CreateEngine(llmModel: "sonnet") with
            {
                LlmProvider = "claude",
                LlmEffort = "high",
            };

            vm.Update(SettingsHarness.CreateSnapshot(engine: engine));

            Assert.Equal("claude", vm.Provider);
            Assert.Equal("sonnet", vm.Model);
            Assert.Equal("high", vm.Effort);
            Assert.Equal("claude", vm.Draft!.Llm.Provider);
            Assert.Equal("claude", vm.Baseline!.Llm.Provider);
            Assert.False(vm.IsDirty);
            Assert.False(vm.CanSave);
            Assert.Contains(nameof(SettingsViewModel.Provider), changed);
            Assert.Contains(nameof(SettingsViewModel.Model), changed);
            Assert.Contains(nameof(SettingsViewModel.SelectedModelPreset), changed);
            Assert.Contains(nameof(SettingsViewModel.Effort), changed);
            Assert.Contains(nameof(SettingsViewModel.ModelPresetOptions), changed);
            Assert.Contains(nameof(SettingsViewModel.ModelPresets), changed);
            Assert.Contains(nameof(SettingsViewModel.DefaultModelPlaceholder), changed);
            Assert.Contains(nameof(SettingsViewModel.SelectedProviderStatusText), changed);
            Assert.Contains(nameof(SettingsViewModel.SelectedProviderInstalled), changed);
            Assert.Contains(nameof(SettingsViewModel.HasSelectedProviderStatus), changed);

            changed.Clear();
            vm.Update(SettingsHarness.CreateSnapshot(engine: engine));
            Assert.Empty(changed);

            vm.Model = "custom-draft";
            vm.Update(SettingsHarness.CreateSnapshot(
                engine: SettingsHarness.CreateEngine(llmModel: "gpt-5.4") with
                {
                    LlmProvider = "codex",
                    LlmEffort = "low",
                }));

            Assert.Equal("claude", vm.Provider);
            Assert.Equal("custom-draft", vm.Model);
            Assert.Equal("high", vm.Effort);
            Assert.True(vm.IsDirty);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Provider_availability_badge_tracks_detector_once_per_provider_and_hides_without_detector()
    {
        var detector = new FakeProviderDetector();
        detector.Map[LlmProviderCatalog.Agy] = new ProviderAvailability(
            "agy",
            "Antigravity (agy)",
            true,
            "C:\\bin\\agy.exe",
            "Installed");
        detector.Map[LlmProviderCatalog.Claude] = new ProviderAvailability(
            "claude",
            "Claude Code (claude)",
            false,
            "",
            "Not found on PATH");

        (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded(providerDetector: detector);
        try
        {
            Assert.Equal("Installed", vm.SelectedProviderStatusText);
            Assert.True(vm.SelectedProviderInstalled);
            Assert.True(vm.HasSelectedProviderStatus);
            Assert.Equal("Installed", vm.SelectedProviderStatusText);
            Assert.True(vm.SelectedProviderInstalled);
            Assert.Equal(1, detector.Detected.Count(key => key == "agy"));

            vm.Provider = "claude";

            Assert.Equal("Not found on PATH", vm.SelectedProviderStatusText);
            Assert.False(vm.SelectedProviderInstalled);
            Assert.True(vm.HasSelectedProviderStatus);
            Assert.Equal(1, detector.Detected.Count(key => key == "claude"));

            vm.Provider = "agy";
            Assert.Equal("Installed", vm.SelectedProviderStatusText);
            Assert.Equal(1, detector.Detected.Count(key => key == "agy"));
        }
        finally
        {
            toasts.Dispose();
        }

        (SettingsViewModel noDetector, _, _, ToastService noDetectorToasts) = SettingsHarness.CreateLoaded();
        try
        {
            Assert.Equal(string.Empty, noDetector.SelectedProviderStatusText);
            Assert.True(noDetector.SelectedProviderInstalled);
            Assert.False(noDetector.HasSelectedProviderStatus);
            Assert.Empty(noDetectorToasts.Toasts);
        }
        finally
        {
            noDetectorToasts.Dispose();
        }
    }

    [Fact]
    public async Task Save_provider_switch_sends_combined_patch_without_restart_banner()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) = SettingsHarness.CreateLoaded(
            configureConfig: view =>
            {
                view.Llm.Provider = "claude";
                view.Llm.Model = "sonnet";
                view.Llm.Effort = "high";
            });
        try
        {
            EngineStatus liveEngine = SettingsHarness.CreateEngine(llmModel: "sonnet") with
            {
                LlmProvider = "claude",
                LlmEffort = "high",
            };
            vm.Update(SettingsHarness.CreateSnapshot(engine: liveEngine));
            configService.PatchHandler = patch =>
            {
                LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(patch.Llm);
                Assert.Equal("agy", llm.Provider);
                Assert.Equal("gemini-4-neon-low", llm.Model);
                Assert.Equal("", llm.Effort);
                Assert.Null(patch.Hotkeys);
                Assert.Null(patch.Audio);
                Assert.Null(patch.Memory);
                Assert.Null(patch.Tts);
                Assert.Null(patch.Poe2);
                Assert.Null(patch.Ui);
                ConfigView updated = SettingsHarness.CreateConfig(view =>
                {
                    view.Llm.Provider = "agy";
                    view.Llm.Model = "gemini-4-neon-low";
                    view.Llm.Effort = "";
                });
                return Task.FromResult(new ConfigPatchResult { Config = updated, RestartRequired = [] });
            };

            vm.Provider = "agy";
            Assert.Equal("gemini-4-neon-low", vm.Model);
            Assert.Equal("", vm.Effort);
            await vm.FlushPendingSaveAsync();

            Assert.Single(configService.Patches);
            Assert.False(vm.HasRestartRequired);
            Assert.Empty(vm.RestartRequired);
            Assert.Equal("agy", vm.Provider);
            Assert.Equal("gemini-4-neon-low", vm.Model);
            Assert.Equal("", vm.Effort);
            Assert.False(vm.IsDirty);
            Assert.Equal("Saved", vm.SaveStatusText);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public async Task Settings_model_discovery_overrides_seed_and_forces_refresh()
    {
        var discovery = new FakeLlmModelDiscoveryService();
        LlmModelDiscoverySnapshot discovered = SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Agy,
            ("gemini-5-live", "Gemini 5 Live"),
            ("gemini-5-live-mini", "Gemini 5 Live Mini"));
        discovery.Handler = (provider, _, _) => Task.FromResult(
            provider == LlmProviderCatalog.Agy
                ? discovered
                : new LlmModelDiscoverySnapshot(
                    provider, [], DateTimeOffset.UtcNow, false, false, Error: null));
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(modelDiscovery: discovery);

        Assert.Equal(["gemini-5-live", "gemini-5-live-mini"], vm.ModelPresets);
        Assert.Equal(
            ["Gemini 5 Live", "Gemini 5 Live Mini"],
            vm.ModelPresetOptions.Select(option => option.Label));
        Assert.Equal("gemini-4-neon-low", vm.Model);
        Assert.Equal("Live \u00b7 2 models", vm.ModelDiscoveryStatusText);
        Assert.Contains((LlmProviderCatalog.Agy, false), discovery.RefreshCalls);

        Assert.True(vm.RefreshModelsCommand.CanExecute(null));
        discovery.RefreshCalls.Clear();
        await vm.RefreshModelsCommand.ExecuteAsync();
        Assert.Contains((LlmProviderCatalog.Agy, true), discovery.RefreshCalls);
    }

    [Fact]
    public async Task Settings_model_discovery_failure_falls_back_to_seed_without_throwing()
    {
        var discovery = new FakeLlmModelDiscoveryService
        {
            Handler = (_, _, _) => Task.FromResult(new LlmModelDiscoverySnapshot(
                LlmProviderCatalog.Agy,
                [],
                DateTimeOffset.UtcNow,
                FromCache: false,
                Stale: false,
                Error: "agy models exited with code 1")),
        };
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(modelDiscovery: discovery);

        Assert.Equal(LlmModelCatalog.ModelIds, vm.ModelPresetOptions.Select(option => option.Value));
        Assert.Equal("gemini-4-neon-low", vm.Model);
        Assert.Contains("agy models exited with code 1", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);

        discovery.Handler = (_, _, _) =>
            Task.FromException<LlmModelDiscoverySnapshot>(new InvalidOperationException("probe boom"));
        await vm.RefreshModelsCommand.ExecuteAsync();

        Assert.Equal(LlmModelCatalog.ModelIds, vm.ModelPresetOptions.Select(option => option.Value));
        Assert.Contains("probe boom", vm.ModelDiscoveryStatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_models_changed_rebuilds_options_without_clobbering_typed_model()
    {
        var discovery = new FakeLlmModelDiscoveryService();
        discovery.Handler = (_, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Agy,
            ("gemini-4-neon-low", "Gemini Neon (Low)")));
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(modelDiscovery: discovery);

        vm.Model = "custom-typed-model";
        Assert.True(vm.IsDirty);

        discovery.RaiseModelsChanged(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Agy,
            ("gemini-6-alpha", "Gemini 6 Alpha"),
            ("gemini-6-beta", "Gemini 6 Beta")));

        Assert.Equal("custom-typed-model", vm.Model);
        Assert.Equal("custom-typed-model", vm.Draft!.Llm.Model);
        Assert.Equal(["gemini-6-alpha", "gemini-6-beta"], vm.ModelPresets);
        Assert.Null(vm.SelectedModelPreset);
        Assert.Equal("Live \u00b7 2 models", vm.ModelDiscoveryStatusText);

        discovery.RaiseModelsChanged(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Claude,
            ("sonnet-live", "Sonnet Live")));
        Assert.Equal(["gemini-6-alpha", "gemini-6-beta"], vm.ModelPresets);
    }

    [Fact]
    public void Settings_provider_change_kicks_nonblocking_refresh_for_new_provider()
    {
        var discovery = new FakeLlmModelDiscoveryService();
        discovery.Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
            provider,
            provider == LlmProviderCatalog.Claude
                ? ("sonnet-live", "Sonnet Live")
                : ("gemini-live", "Gemini Live")));
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(modelDiscovery: discovery);

        discovery.RefreshCalls.Clear();
        vm.Provider = "claude";

        Assert.Contains((LlmProviderCatalog.Claude, false), discovery.RefreshCalls);
        Assert.Equal(["sonnet-live"], vm.ModelPresetOptions.Select(option => option.Value));
        Assert.Equal("Live \u00b7 1 models", vm.ModelDiscoveryStatusText);
    }

    [Fact]
    public void Effort_is_locked_for_suffixed_agy_models_and_clears_when_model_changes()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();

        Assert.False(vm.IsEffortEditable);
        Assert.Null(vm.EffortError);
        vm.Effort = "high";
        Assert.Equal(string.Empty, vm.Effort);
        Assert.Equal(string.Empty, vm.Draft!.Llm.Effort);
        Assert.Null(vm.BuildPatch());

        vm.Model = "gemini-4-pro";
        Assert.True(vm.IsEffortEditable);
        vm.Effort = "high";
        Assert.Equal("high", vm.Effort);
        Assert.Equal("high", vm.Draft.Llm.Effort);

        vm.Model = "gemini-4-neon-medium";
        Assert.False(vm.IsEffortEditable);
        Assert.Equal(string.Empty, vm.Effort);
        Assert.Equal(string.Empty, vm.Draft.Llm.Effort);

        vm.Model = "custom-effort-model";
        Assert.True(vm.IsEffortEditable);
        vm.Effort = "low";
        vm.Provider = "claude";
        Assert.Equal("claude", vm.Provider);
        Assert.True(vm.IsEffortEditable);
        Assert.Equal("low", vm.Effort);
        vm.Model = "claude-opus-5-5-high";
        Assert.True(vm.IsEffortEditable);
        Assert.Equal("low", vm.Effort);
        Assert.Equal("low", vm.Draft.Llm.Effort);
    }

    [Fact]
    public void Effort_and_model_server_errors_map_inline_and_clear_on_edit()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            configureConfig: view => view.Llm.Model = "gemini-4-pro");
        const string effortMessage =
            "llm.effort must be empty or one of none, low, medium, high, xhigh, max, got 'ultra'";
        configService.PatchHandler = _ =>
            Task.FromException<ConfigPatchResult>(new ConfigValidationException(effortMessage));

        vm.Effort = "high";

        Assert.Equal(effortMessage, vm.EffortError);
        Assert.Equal(effortMessage, vm.SaveError);
        Assert.Null(vm.ModelError);

        configService.PatchHandler = null;
        vm.Effort = "low";
        Assert.Null(vm.EffortError);

        const string modelMessage = "llm.model must be a non-empty string";
        configService.PatchHandler = _ =>
            Task.FromException<ConfigPatchResult>(new ConfigValidationException(modelMessage));
        vm.Model = "gemini-4-neon-low";

        Assert.Equal(modelMessage, vm.ModelError);
        Assert.Null(vm.EffortError);

        configService.PatchHandler = null;
        vm.Model = "gemini-4-pro-2";
        Assert.Null(vm.ModelError);
    }

    [Fact]
    public void Effort_conflict_error_surfaces_when_draft_holds_suffixed_model_with_effort()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();

        vm.Draft!.Llm.Effort = "high";
        vm.MinimizeToTray = true;

        Assert.NotNull(vm.EffortError);
        Assert.True(vm.HasValidationErrors);
        Assert.False(vm.CanSave);
        Assert.False(vm.SaveCommand.CanExecute(null));

        vm.Draft.Llm.Effort = string.Empty;
        vm.MinimizeToTray = false;

        Assert.Null(vm.EffortError);
        Assert.False(vm.HasValidationErrors);
    }

    [Fact]
    public async Task Reentering_settings_refreshes_audio_devices_without_clobbering_dirty_draft()
    {
        (SettingsViewModel vm, FakeConfigService configService, FakeAudioDeviceService devices, _) = SettingsHarness.CreateLoaded();
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
            new ConfigValidationException("blocked"));
        vm.SelectedInputDevice = "Yeti Nano";
        vm.SelectedOutputDevice = "Arctis Nova 7";
        Assert.True(vm.IsDirty);
        int calls = devices.Calls;
        devices.Response = new DevicesResponse
        {
            Inputs =
            [
                new AudioDeviceInfo { Index = 0, Name = "New USB Mic", IsDefault = true },
                new AudioDeviceInfo { Index = 1, Name = "Headset Microphone (Arctis Nova 7)", IsDefault = false },
            ],
            Outputs =
            [
                new AudioDeviceInfo { Index = 0, Name = "New DAC", IsDefault = true },
                new AudioDeviceInfo { Index = 1, Name = "Arctis Nova 7", IsDefault = false },
            ],
        };

        await vm.ActivateAsync();

        Assert.Equal(calls + 1, devices.Calls);
        Assert.Contains(vm.InputDeviceOptions, option => option.Value == "New USB Mic");
        Assert.Contains(vm.InputDeviceOptions, option => option.Value == "Yeti Nano");
        Assert.Contains(vm.OutputDeviceOptions, option => option.Value == "New DAC");
        Assert.Equal("Yeti Nano", vm.SelectedInputDevice);
        Assert.Equal("Yeti Nano", vm.Draft!.Audio.InputDevice);
        Assert.Equal("Arctis Nova 7", vm.SelectedOutputDevice);
        Assert.Equal("Arctis Nova 7", vm.Draft.Audio.OutputDevice);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public void Voice_preview_hint_and_voice_catalog_refresh_when_TtsReady_flips_true()
    {
        var preview = new FakeVoicePreviewService { CanPreview = false };
        var catalog = new FakeVoiceCatalog
        {
            Options =
            [
                new VoiceOption("af_heart", "af_heart (Heart, US Female)"),
                new VoiceOption("af_bella", "af_bella (Bella, US Female)"),
            ],
        };
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
            voicePreview: preview,
            voiceCatalog: catalog);

        Assert.False(vm.CanTestVoice);
        Assert.False(string.IsNullOrWhiteSpace(vm.VoicePreviewHint));
        Assert.Contains("loading", vm.VoicePreviewHint, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, vm.VoiceOptions.Count);

        int notifications = 0;
        vm.ToggleVoiceTestCommand.CanExecuteChanged += (_, _) => notifications++;
        int catalogCalls = catalog.IncludeVoiceIds.Count;
        catalog.Options =
        [
            .. catalog.Options,
            new VoiceOption("af_nicole", "af_nicole (Nicole, US Female)"),
        ];
        preview.CanPreview = true;

        vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(ttsReady: true)));

        Assert.True(vm.CanTestVoice);
        Assert.Equal(string.Empty, vm.VoicePreviewHint);
        Assert.True(catalog.IncludeVoiceIds.Count > catalogCalls);
        Assert.Contains(vm.VoiceOptions, option => option.Id == "af_nicole");
        Assert.True(notifications > 0);
        Assert.True(vm.ToggleVoiceTestCommand.CanExecute(null));
    }

    [Fact]
    public void Hotkey_rows_split_into_three_core_and_ten_more_preserving_index_order()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();

        Assert.Equal(
            [
                "conversation",
                "ptt_vision",
                "ptt_clipboard",
                "stop_speaking",
                "toggle_mic_mute",
                "toggle_hot_mic",
                "ptt_voice_only",
                "snap_vision",
                "snap_clipboard",
                "save_gear",
                "switch_profile",
                "reset_memory",
                "compact_session",
            ],
            vm.HotkeyRows.Select(row => row.Field));
        Assert.Equal(
            ["conversation", "ptt_vision", "stop_speaking"],
            vm.CoreHotkeyRows.Select(row => row.Field));
        Assert.Equal(
            [
                "ptt_clipboard",
                "toggle_mic_mute",
                "toggle_hot_mic",
                "ptt_voice_only",
                "snap_vision",
                "snap_clipboard",
                "save_gear",
                "switch_profile",
                "reset_memory",
                "compact_session",
            ],
            vm.MoreHotkeyRows.Select(row => row.Field));
        Assert.Equal(
            "10 more: Voice + Clipboard, Pause open mic, Hot Mic, Voice only, Stage, Save gear, Profile, Clear chat, Compact",
            vm.MoreHotkeysSummaryText);
        Assert.Contains("Clear chat", vm.MoreHotkeysSummaryText);
        Assert.DoesNotContain("Reset", vm.MoreHotkeysSummaryText);
        Assert.Equal(13, vm.CoreHotkeyRows.Concat(vm.MoreHotkeyRows).Count());
        Assert.All(vm.CoreHotkeyRows.Concat(vm.MoreHotkeyRows), row => Assert.Contains(row, vm.HotkeyRows));

        KeybindFieldViewModel conversation = vm.CoreHotkeyRows.Single(row => row.Field == "conversation");
        Assert.Equal("Talk", conversation.Label);
        Assert.Equal("Hands-free voice talk; staged clipboard items attach automatically", conversation.Description);
        Assert.Equal("F8", conversation.Binding);

        KeybindFieldViewModel vision = vm.CoreHotkeyRows.Single(row => row.Field == "ptt_vision");
        Assert.Equal("Talk + Screenshot", vision.Label);
        Assert.Equal("F9", vision.Binding);

        KeybindFieldViewModel clipboard = vm.MoreHotkeyRows.Single(row => row.Field == "ptt_clipboard");
        Assert.Equal("Voice + Clipboard", clipboard.Label);
        Assert.Contains("F8 Talk", clipboard.Description, StringComparison.Ordinal);
        Assert.Contains("staged items", clipboard.Description, StringComparison.Ordinal);
        Assert.Equal(string.Empty, clipboard.Binding);
        Assert.Equal("Not set", clipboard.DisplayText);

        KeybindFieldViewModel resetMemory = vm.MoreHotkeyRows.Single(row => row.Field == "reset_memory");
        Assert.Equal("Clear chat", resetMemory.Label);
        Assert.Equal("Clear current chat history and start fresh context", resetMemory.Description);
        Assert.Equal("CTRL+SHIFT+R", resetMemory.Binding);
    }

    [Fact]
    public void Voice_with_clipboard_row_binds_clears_and_persists_through_config_patches()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            autoSaveDebounceDelay: TimeSpan.FromHours(1));
        configService.PatchHandler = patch =>
        {
            FakeConfigService.ApplyPatch(configService.View, patch);
            return Task.FromResult(new ConfigPatchResult
            {
                Config = configService.View,
                RestartRequired = ["hotkeys.ptt_clipboard"],
            });
        };

        KeybindFieldViewModel row = vm.MoreHotkeyRows.Single(item => item.Field == "ptt_clipboard");
        Assert.Equal("Voice + Clipboard", row.Label);
        Assert.Contains("F8 Talk", row.Description, StringComparison.Ordinal);
        Assert.Contains("staged items", row.Description, StringComparison.Ordinal);
        Assert.Equal(string.Empty, row.Binding);
        Assert.Equal("Not set", row.DisplayText);
        Assert.False(row.HasBinding);
        Assert.False(row.CanClear);

        Assert.True(vm.Recorder.BeginCapture("ptt_clipboard"));
        Assert.True(vm.HandleKeyInput("F10", ctrl: false, shift: false, alt: false));

        Assert.False(row.IsRecording);
        Assert.Equal("F10", row.Binding);
        Assert.Equal("F10", row.DisplayText);
        Assert.True(row.HasBinding);
        Assert.True(row.CanClear);
        Assert.Null(row.Error);
        Assert.Equal("F10", vm.Draft!.Hotkeys.PttClipboard);
        Assert.False(vm.HasRestartRequired);
        Assert.Equal("Saved", vm.SaveStatusText);
        ConfigPatch boundPatch = Assert.Single(configService.Patches);
        Assert.Equal("F10", Assert.IsType<HotkeysConfigPatch>(boundPatch.Hotkeys).PttClipboard);
        Assert.Equal("F10", configService.View.Hotkeys.PttClipboard);

        row.ClearCommand.Execute(null);

        Assert.Equal(string.Empty, row.Binding);
        Assert.Equal("Not set", row.DisplayText);
        Assert.False(row.HasBinding);
        Assert.False(row.CanClear);
        Assert.Equal(string.Empty, vm.Draft.Hotkeys.PttClipboard);
        Assert.False(vm.HasRestartRequired);
        Assert.Equal("Saved", vm.SaveStatusText);
        Assert.Equal(2, configService.Patches.Count);
        Assert.Equal(
            string.Empty,
            Assert.IsType<HotkeysConfigPatch>(configService.Patches[^1].Hotkeys).PttClipboard);
        Assert.Equal(string.Empty, configService.View.Hotkeys.PttClipboard);
    }

    [Fact]
    public void Request_clear_chat_enters_confirmation_without_executing_command()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        int executions = 0;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.False(vm.IsClearChatAvailable);
        Assert.False(vm.RequestClearChatCommand.CanExecute(null));

        vm.ClearChatCommand = new RelayCommand(() => executions++);

        Assert.True(vm.IsClearChatAvailable);
        Assert.True(vm.RequestClearChatCommand.CanExecute(null));
        Assert.Contains(nameof(SettingsViewModel.ClearChatCommand), changed);
        Assert.Contains(nameof(SettingsViewModel.IsClearChatAvailable), changed);

        vm.RequestClearChatCommand.Execute(null);

        Assert.True(vm.IsConfirmingClearChat);
        Assert.Equal(0, executions);
    }

    [Fact]
    public void Cancel_clear_chat_exits_confirmation_without_executing_command()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        int executions = 0;
        vm.ClearChatCommand = new RelayCommand(() => executions++);
        vm.RequestClearChatCommand.Execute(null);
        Assert.True(vm.IsConfirmingClearChat);

        vm.CancelClearChatCommand.Execute(null);

        Assert.False(vm.IsConfirmingClearChat);
        Assert.Equal(0, executions);
    }

    [Fact]
    public void Confirm_clear_chat_exits_confirmation_and_executes_command_once()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        int executions = 0;
        vm.ClearChatCommand = new RelayCommand(() => executions++);
        vm.RequestClearChatCommand.Execute(null);
        Assert.True(vm.IsConfirmingClearChat);

        vm.ConfirmClearChatCommand.Execute(null);

        Assert.False(vm.IsConfirmingClearChat);
        Assert.Equal(1, executions);
    }

    [Fact]
    public void Compact_now_command_binds_and_executes_cleanly()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        int executions = 0;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.False(vm.IsCompactNowAvailable);

        vm.CompactNowCommand = new RelayCommand(() => executions++);

        Assert.True(vm.IsCompactNowAvailable);
        Assert.Contains(nameof(SettingsViewModel.CompactNowCommand), changed);
        Assert.Contains(nameof(SettingsViewModel.IsCompactNowAvailable), changed);

        vm.CompactNowCommand.Execute(null);

        Assert.Equal(1, executions);
    }

    [Fact]
    public void Engine_health_summary_tracks_loading_ready_and_attention_states()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.Equal("System health: Loading...", vm.EngineHealthSummaryText);
        Assert.Equal(UiState.Starting, vm.EngineHealthDotState);

        changed.Clear();
        vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(device: "cuda")));

        Assert.Equal("System health: Ready \u00B7 CUDA \u00B7 Whisper \u00B7 Kokoro", vm.EngineHealthSummaryText);
        Assert.Equal(UiState.Ready, vm.EngineHealthDotState);
        Assert.Contains(nameof(SettingsViewModel.EngineHealthSummaryText), changed);
        Assert.Contains(nameof(SettingsViewModel.EngineHealthDotState), changed);

        vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(ttsReady: false, device: "cpu")));

        Assert.Equal("System health: Attention needed", vm.EngineHealthSummaryText);
        Assert.Equal(UiState.Error, vm.EngineHealthDotState);

        vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(device: "cpu")));

        Assert.Equal("System health: Ready \u00B7 CPU \u00B7 Whisper \u00B7 Kokoro", vm.EngineHealthSummaryText);
        Assert.Equal(UiState.Ready, vm.EngineHealthDotState);
    }

    [Fact]
    public void Tts_speed_and_vad_threshold_slider_values_update_draft_and_labels()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.Equal(1.08, vm.TtsSpeedValue, 9);
        Assert.Equal("1.08x", vm.TtsSpeedLabel);
        Assert.Equal(0.8, vm.TtsSpeedSliderMinimum, 9);
        Assert.Equal(1.5, vm.TtsSpeedSliderMaximum, 9);
        Assert.Equal(string.Empty, vm.TtsSpeedOutOfRangeHint);

        vm.TtsSpeedValue = 1.25;

        Assert.Equal(1.25, vm.Draft!.Tts.Speed, 9);
        Assert.Equal("1.25", vm.TtsSpeedText);
        Assert.Equal("1.25x", vm.TtsSpeedLabel);
        Assert.Null(vm.TtsSpeedError);
        Assert.True(vm.IsDirty);
        Assert.Contains(nameof(SettingsViewModel.TtsSpeedValue), changed);

        Assert.Equal(0.5, vm.VadThresholdValue, 9);
        Assert.Equal("Balanced", vm.VadThresholdLabel);

        vm.VadThresholdValue = 0.3;

        Assert.Equal(0.3, vm.Draft.Audio.VadThreshold, 9);
        Assert.Equal("0.3", vm.VadThresholdText);
        Assert.Equal("Low", vm.VadThresholdLabel);
        Assert.Equal(0.3, vm.VadThresholdMarkerFraction, 9);

        vm.VadThresholdValue = 0.8;

        Assert.Equal("0.8", vm.VadThresholdText);
        Assert.Equal("Strict", vm.VadThresholdLabel);

        vm.VadThresholdText = "0.99";

        Assert.NotNull(vm.VadThresholdError);
        Assert.Equal(0.8, vm.VadThresholdValue, 9);

        vm.VadThresholdValue = 0.5;

        Assert.Equal("0.5", vm.VadThresholdText);
        Assert.Equal("Balanced", vm.VadThresholdLabel);
        Assert.Null(vm.VadThresholdError);
    }

    [Fact]
    public void Tts_speed_slider_widens_to_include_configured_values_outside_default_range()
    {
        (SettingsViewModel slow, _, _, ToastService slowToasts) = SettingsHarness.CreateLoaded(
            configureConfig: view => view.Tts.Speed = 0.5);
        using (slowToasts)
        {
            Assert.Equal(0.5, slow.TtsSpeedValue, 9);
            Assert.Equal(0.5, slow.TtsSpeedSliderMinimum, 9);
            Assert.Equal(1.5, slow.TtsSpeedSliderMaximum, 9);
            Assert.Equal("0.5x", slow.TtsSpeedLabel);
            Assert.Equal("Configured speed is outside 0.8x to 1.5x", slow.TtsSpeedOutOfRangeHint);
            Assert.Null(slow.TtsSpeedError);
            Assert.Null(slow.BuildPatch());
        }

        (SettingsViewModel fast, _, _, ToastService fastToasts) = SettingsHarness.CreateLoaded(
            configureConfig: view => view.Tts.Speed = 1.8);
        using (fastToasts)
        {
            Assert.Equal(1.8, fast.TtsSpeedValue, 9);
            Assert.Equal(0.8, fast.TtsSpeedSliderMinimum, 9);
            Assert.Equal(1.8, fast.TtsSpeedSliderMaximum, 9);
            Assert.Equal("1.8x", fast.TtsSpeedLabel);
            Assert.Equal("Configured speed is outside 0.8x to 1.5x", fast.TtsSpeedOutOfRangeHint);
            Assert.Null(fast.TtsSpeedError);
            Assert.Null(fast.BuildPatch());
        }
    }

    [Fact]
    public void Client_log_summary_text_reflects_connection_and_game_context()
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.Equal("Not detected", vm.ClientLogSummaryText);

        vm.Update(SettingsHarness.CreateSnapshot(clientLog: SettingsHarness.CreateClientLog()));

        Assert.Equal(
            "Connected \u00B7 Clearfell Encampment \u00B7 Area 15 \u00B7 Herrocem Lv 10",
            vm.ClientLogSummaryText);
        Assert.Contains(nameof(SettingsViewModel.ClientLogSummaryText), changed);

        vm.Update(SettingsHarness.CreateSnapshot(
            clientLog: SettingsHarness.CreateClientLog(connected: false)));

        Assert.Equal("Not detected", vm.ClientLogSummaryText);
    }

    [Fact]
    public async Task Auto_save_debounce_coalesces_rapid_edits_into_single_patch()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            autoSaveDebounceDelay: TimeSpan.FromMilliseconds(60));
        var firstPatch = new TaskCompletionSource<ConfigPatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        configService.PatchHandler = patch =>
        {
            FakeConfigService.ApplyPatch(configService.View, patch);
            firstPatch.TrySetResult(patch);
            return Task.FromResult(new ConfigPatchResult { Config = configService.View, RestartRequired = [] });
        };

        vm.TtsSpeedText = "1.10";
        vm.TtsSpeedText = "1.20";
        vm.ClientLogPath = "C:\\Game\\Client.txt";
        vm.ChimesVolumePercent = 25;

        Assert.Empty(configService.Patches);
        Assert.Equal("Saving...", vm.SaveStatusText);
        Assert.True(vm.HasPendingDebouncedSave);

        ConfigPatch sent = await firstPatch.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitUntilAsync(() => configService.Patches.Count == 1
            && !vm.IsSaving
            && vm.SaveStatusText == "Saved");

        Assert.Single(configService.Patches);
        Assert.Equal(0.25, sent.Audio!.ChimesVolume!.Value, 9);
        Assert.Equal(1.2, sent.Tts!.Speed!.Value, 9);
        Assert.Equal("C:\\Game\\Client.txt", sent.Poe2!.ClientLogPath);
    }

    [Fact]
    public void Auto_save_immediate_triggers_save_toggles_combos_devices_and_hotkeys()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            voiceCatalog: new FakeVoiceCatalog(),
            autoSaveDebounceDelay: TimeSpan.FromHours(1));
        configService.PatchHandler = patch =>
        {
            FakeConfigService.ApplyPatch(configService.View, patch);
            return Task.FromResult(new ConfigPatchResult { Config = configService.View, RestartRequired = [] });
        };

        void ExpectPatch(Action change)
        {
            int before = configService.Patches.Count;
            change();
            Assert.Equal(before + 1, configService.Patches.Count);
        }

        ExpectPatch(() => vm.ChimesEnabled = false);
        ExpectPatch(() => vm.SpeakTypedReplies = true);
        ExpectPatch(() => vm.AutoCompact = false);
        ExpectPatch(() => vm.CompactPrewarm = false);
        ExpectPatch(() => vm.MinimizeToTray = true);
        ExpectPatch(() => vm.CloseToTray = true);
        ExpectPatch(() => vm.MemoryAutoCapture = false);
        ExpectPatch(() => vm.MemoryConfirmMassChanges = false);
        ExpectPatch(() => vm.Poe2Enabled = false);
        ExpectPatch(() => vm.RequirePoe2ItemOnF10 = false);

        ExpectPatch(() => vm.SelectedInputDevice = "Yeti Nano");
        ExpectPatch(() => vm.SelectedOutputDevice = "Arctis Nova 7");
        ExpectPatch(() => vm.RecordingMode = "tap_silence");
        ExpectPatch(() => vm.SilenceDetector = "rms");
        ExpectPatch(() => vm.Provider = "claude");
        ExpectPatch(() => vm.Effort = "high");
        ExpectPatch(() => vm.Model = "opus");
        ExpectPatch(() => vm.TtsVoice = "af_bella");

        KeybindFieldViewModel voiceOnly = vm.HotkeyRows.Single(row => row.Field == "ptt_voice_only");
        ExpectPatch(() =>
        {
            Assert.True(vm.Recorder.BeginCapture("ptt_voice_only"));
            Assert.True(vm.HandleKeyInput("F7", false, false, false));
        });
        Assert.Equal("F7", voiceOnly.Binding);
        ExpectPatch(() => voiceOnly.ClearCommand.Execute(null));
        Assert.Equal(string.Empty, voiceOnly.Binding);
        Assert.Equal("Saved", vm.SaveStatusText);
    }

    [Fact]
    public void Conversation_hotkey_auto_saves_patch_and_hot_reloads_without_restart_banner()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            autoSaveDebounceDelay: TimeSpan.FromHours(1));
        configService.PatchHandler = patch =>
        {
            FakeConfigService.ApplyPatch(configService.View, patch);
            return Task.FromResult(new ConfigPatchResult
            {
                Config = configService.View,
                RestartRequired = ["hotkeys.conversation"],
            });
        };

        KeybindFieldViewModel row = vm.HotkeyRows.Single(item => item.Field == "conversation");
        Assert.Equal("F8", row.Binding);
        Assert.Equal("Talk", row.Label);

        Assert.True(vm.Recorder.BeginCapture("conversation"));
        Assert.True(vm.HandleKeyInput("F7", false, false, false));
        Assert.False(row.IsRecording);
        Assert.Equal("F7", row.Binding);
        Assert.Equal("F7", vm.Draft!.Hotkeys.Conversation);
        Assert.Null(row.Error);
        Assert.Null(vm.BuildPatch());
        Assert.False(vm.HasRestartRequired);
        Assert.Equal("Saved", vm.SaveStatusText);

        ConfigPatch patch = Assert.Single(configService.Patches);
        HotkeysConfigPatch hotkeys = Assert.IsType<HotkeysConfigPatch>(patch.Hotkeys);
        Assert.Equal("F7", hotkeys.Conversation);
        Assert.False(vm.CanSave);

        row.ClearCommand.Execute(null);
        Assert.Equal(string.Empty, row.Binding);
        Assert.Equal(string.Empty, vm.Draft.Hotkeys.Conversation);
        Assert.Equal(2, configService.Patches.Count);
        Assert.Equal(
            string.Empty,
            Assert.IsType<HotkeysConfigPatch>(configService.Patches[^1].Hotkeys).Conversation);
        Assert.False(vm.HasRestartRequired);
        Assert.Equal("Saved", vm.SaveStatusText);
    }

    [Fact]
    public async Task Auto_save_flush_on_deactivate_and_shutdown_skips_invalid_drafts()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            autoSaveDebounceDelay: TimeSpan.FromHours(1));
        configService.PatchHandler = patch =>
        {
            FakeConfigService.ApplyPatch(configService.View, patch);
            return Task.FromResult(new ConfigPatchResult { Config = configService.View, RestartRequired = [] });
        };

        vm.TtsSpeedText = "1.25";
        Assert.Empty(configService.Patches);
        await vm.DeactivateAsync();

        Assert.Single(configService.Patches);
        Assert.Equal(1.25, configService.Patches[^1].Tts!.Speed!.Value, 9);
        Assert.Equal("Saved", vm.SaveStatusText);

        vm.ClientLogPath = "C:\\Game\\Client.txt";
        Assert.Single(configService.Patches);
        await vm.FlushPendingSaveAsync();

        Assert.Equal(2, configService.Patches.Count);
        Assert.Equal("C:\\Game\\Client.txt", configService.Patches[^1].Poe2!.ClientLogPath);

        vm.MaxTurnsText = "not-a-number";
        Assert.True(vm.HasValidationErrors);
        await vm.FlushPendingSaveAsync();

        Assert.Equal(2, configService.Patches.Count);
        Assert.Equal("not-a-number", vm.MaxTurnsText);
        Assert.Equal("Not saved", vm.SaveStatusText);
    }

    [Fact]
    public async Task Auto_save_validation_failure_preserves_draft_marks_not_saved_and_reverts()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            autoSaveDebounceDelay: TimeSpan.FromHours(1));

        vm.TtsSpeedText = "3.0";

        Assert.True(vm.HasValidationErrors);
        Assert.False(vm.HasSaveError);
        Assert.True(vm.HasSaveErrorBanner);
        Assert.Equal("Changes not saved", vm.SaveErrorBannerTitle);
        Assert.Contains("0.5 and 2.0", vm.SaveErrorBannerMessage);
        Assert.Equal("Not saved", vm.SaveStatusText);
        Assert.True(vm.SaveStatusIsError);
        Assert.Equal("3.0", vm.TtsSpeedText);
        Assert.Equal(3.0, vm.Draft!.Tts.Speed, 9);

        await vm.FlushPendingSaveAsync();

        Assert.Empty(configService.Patches);
        Assert.Equal("3.0", vm.TtsSpeedText);
        Assert.Equal(3.0, vm.Draft.Tts.Speed, 9);
        Assert.Equal("Not saved", vm.SaveStatusText);

        vm.RevertCommand.Execute(null);

        Assert.Equal("1.08", vm.TtsSpeedText);
        Assert.Null(vm.TtsSpeedError);
        Assert.False(vm.HasValidationErrors);
        Assert.False(vm.HasSaveErrorBanner);
        Assert.Equal("Changes save automatically", vm.SaveStatusText);
        Assert.Null(vm.BuildPatch());
    }

    [Fact]
    public async Task Auto_save_server_failure_shows_retry_and_revert_actions()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            autoSaveDebounceDelay: TimeSpan.FromHours(1));
        const string message = "Settings directory is not writable";
        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(new IOException(message));

        vm.TtsSpeedText = "1.25";
        await vm.FlushPendingSaveAsync();

        Assert.True(vm.HasSaveError);
        Assert.Equal(message, vm.SaveError);
        Assert.Equal("Not saved", vm.SaveStatusText);
        Assert.Equal("Could not save settings", vm.SaveErrorBannerTitle);
        Assert.Equal(message, vm.SaveErrorBannerMessage);
        Assert.Equal("Retry", vm.SaveErrorPrimaryActionText);
        Assert.NotNull(vm.SaveErrorPrimaryActionCommand);

        configService.PatchHandler = patch =>
        {
            FakeConfigService.ApplyPatch(configService.View, patch);
            return Task.FromResult(new ConfigPatchResult { Config = configService.View, RestartRequired = [] });
        };
        await vm.RetrySaveCommand.ExecuteAsync();

        Assert.False(vm.HasSaveError);
        Assert.Equal("Saved", vm.SaveStatusText);
        Assert.Equal(1.25, vm.Draft!.Tts.Speed, 9);

        configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(new IOException(message));
        vm.ClientLogPath = "C:\\Game\\Client.txt";
        await vm.FlushPendingSaveAsync();
        Assert.True(vm.HasSaveError);
        Assert.Equal(message, vm.SaveErrorBannerMessage);

        vm.RevertCommand.Execute(null);

        Assert.False(vm.HasSaveError);
        Assert.Equal(string.Empty, vm.ClientLogPath);
        Assert.Equal("Saved", vm.SaveStatusText);
    }

    [Fact]
    public async Task Auto_save_race_guard_persists_edit_during_inflight_patch_without_stale_overwrite()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            autoSaveDebounceDelay: TimeSpan.FromHours(1));
        var persisted = SettingsHarness.CreateConfig();
        var firstPatch = new TaskCompletionSource<ConfigPatch>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        configService.PatchHandler = async patch =>
        {
            int call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                FakeConfigService.ApplyPatch(persisted, patch);
                firstPatch.TrySetResult(patch);
                await releaseFirst.Task.ConfigureAwait(false);
                return new ConfigPatchResult { Config = CloneForTest(persisted), RestartRequired = [] };
            }

            FakeConfigService.ApplyPatch(persisted, patch);
            return new ConfigPatchResult { Config = CloneForTest(persisted), RestartRequired = [] };
        };

        vm.ChimesEnabled = false;
        ConfigPatch first = await firstPatch.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(first.Audio!.ChimesEnabled);

        vm.MinimizeToTray = true;
        Assert.True(vm.Draft!.Ui.MinimizeToTray);

        releaseFirst.SetResult();
        await WaitUntilAsync(() => calls >= 2
            && !vm.IsSaving
            && vm.SaveStatusText == "Saved");

        Assert.Equal(2, calls);
        Assert.Equal(2, configService.Patches.Count);
        Assert.True(configService.Patches[1].Ui!.MinimizeToTray);
        Assert.False(vm.Draft!.Audio.ChimesEnabled);
        Assert.True(vm.Draft.Ui.MinimizeToTray);
        Assert.False(vm.Baseline!.Audio.ChimesEnabled);
        Assert.True(vm.Baseline.Ui.MinimizeToTray);
    }

    [Fact]
    public async Task Restart_required_only_for_poe2_keys_and_restart_now_flushes_then_invokes_action()
    {
        int restarts = 0;
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            autoSaveDebounceDelay: TimeSpan.FromHours(1),
            restartAction: () => restarts++);
        IReadOnlyList<string> restartKeys = [];
        configService.PatchHandler = patch =>
        {
            FakeConfigService.ApplyPatch(configService.View, patch);
            return Task.FromResult(new ConfigPatchResult
            {
                Config = configService.View,
                RestartRequired = restartKeys,
            });
        };

        restartKeys = ["audio.input_device"];
        vm.SelectedInputDevice = "Yeti Nano";
        Assert.False(vm.HasRestartRequired);
        Assert.Equal("Saved", vm.SaveStatusText);

        restartKeys = ["audio.output_device"];
        vm.SelectedOutputDevice = "Arctis Nova 7";
        Assert.False(vm.HasRestartRequired);

        restartKeys = ["llm.model"];
        vm.Model = "gemini-4-pro";
        Assert.False(vm.HasRestartRequired);

        restartKeys = ["llm.effort"];
        vm.Effort = "high";
        Assert.False(vm.HasRestartRequired);

        restartKeys = ["tts.voice"];
        vm.TtsVoice = "af_bella";
        Assert.False(vm.HasRestartRequired);

        restartKeys = ["hotkeys.ptt_vision"];
        Assert.True(vm.Recorder.BeginCapture("ptt_voice_only"));
        Assert.True(vm.HandleKeyInput("F7", false, false, false));
        Assert.False(vm.HasRestartRequired);

        restartKeys = ["hotkeys.conversation"];
        Assert.True(vm.Recorder.BeginCapture("conversation"));
        Assert.True(vm.HandleKeyInput("F6", false, false, false));
        Assert.False(vm.HasRestartRequired);

        restartKeys = ["poe2.enabled"];
        vm.Poe2Enabled = false;
        Assert.True(vm.HasRestartRequired);
        Assert.Equal(["poe2.enabled"], vm.RestartRequired);
        Assert.Equal("Restart needed", vm.SaveStatusText);
        Assert.Contains("Path of Exile 2", vm.RestartRequiredText, StringComparison.Ordinal);
        Assert.True(vm.RestartAppCommand.CanExecute(null));

        restartKeys = ["poe2.client_log_path"];
        vm.ClientLogPath = "C:\\Game\\Client.txt";
        await vm.RestartAppCommand.ExecuteAsync();

        Assert.Equal(1, restarts);
        Assert.Equal(["poe2.enabled", "poe2.client_log_path"], vm.RestartRequired);
        Assert.Contains("Client.txt", vm.RestartRequiredText, StringComparison.Ordinal);
        Assert.Equal("Restart needed", vm.SaveStatusText);
        Assert.Equal("C:\\Game\\Client.txt", configService.Patches[^1].Poe2!.ClientLogPath);
    }

    [Fact]
    public async Task Draft_live_audio_tests_flush_pending_patch_and_use_draft_values()
    {
        var audioTest = new FakeAudioTestService();
        var preview = new FakeVoicePreviewService();
        (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
            audioTest: audioTest,
            voicePreview: preview,
            voiceCatalog: new FakeVoiceCatalog(),
            autoSaveDebounceDelay: TimeSpan.FromHours(1));
        configService.PatchHandler = patch =>
        {
            FakeConfigService.ApplyPatch(configService.View, patch);
            return Task.FromResult(new ConfigPatchResult { Config = configService.View, RestartRequired = [] });
        };

        vm.SelectedOutputDevice = "Arctis Nova 7";
        vm.SelectedInputDevice = "Yeti Nano";
        vm.TtsVoice = "af_bella";
        vm.TtsSpeedText = "1.25";
        int beforePreview = configService.Patches.Count;

        await vm.ToggleVoicePreviewAsync();

        Assert.Equal(beforePreview + 1, configService.Patches.Count);
        Assert.Equal(1.25, configService.Patches[^1].Tts!.Speed!.Value, 9);
        Assert.NotNull(preview.LastRequest);
        Assert.Equal("af_bella", preview.LastRequest!.Voice);
        Assert.Equal(1.25, preview.LastRequest.Speed, 9);
        Assert.Equal("Arctis Nova 7", preview.LastRequest.OutputDevice);

        vm.ChimesVolumePercent = 35;
        int beforeChime = configService.Patches.Count;
        await ((AsyncRelayCommand)vm.PlayTestChimeCommand).ExecuteAsync();

        Assert.Equal(beforeChime + 1, configService.Patches.Count);
        Assert.Equal(0.35, configService.Patches[^1].Audio!.ChimesVolume!.Value, 9);
        Assert.Equal("Arctis Nova 7", audioTest.LastChimeDevice);
        Assert.Equal(0.35, audioTest.LastChimeVolume, 9);

        vm.SilenceStopMsText = "1500";
        int beforeMic = configService.Patches.Count;
        vm.ToggleMicTestCommand.Execute(null);

        Assert.Equal(beforeMic + 1, configService.Patches.Count);
        Assert.Equal(1500, configService.Patches[^1].Audio!.SilenceStopMs);
        Assert.Equal(["Yeti Nano"], audioTest.StartDevices);
        vm.StopMicTest();
    }

    [Fact]
    public void Section_navigation_opens_subpages_and_HandleEscape_unwinds_confirmations_before_overview()
    {
        (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded();
        using (toasts)
        {
            Assert.Equal(SettingsSection.Overview, vm.ActiveSection);
            Assert.True(vm.IsOverview);
            Assert.False(vm.IsSubPage);
            Assert.Equal("Settings", vm.ActiveSectionTitle);
            Assert.False(vm.BackToOverviewCommand.CanExecute(null));
            Assert.False(vm.HandleEscape());

            vm.OpenSectionCommand.Execute(SettingsSection.AiAndModel);
            Assert.Equal(SettingsSection.AiAndModel, vm.ActiveSection);
            Assert.False(vm.IsOverview);
            Assert.True(vm.IsSubPage);
            Assert.True(vm.IsAiAndModelSection);
            Assert.Equal("AI & Model", vm.ActiveSectionTitle);
            Assert.True(vm.BackToOverviewCommand.CanExecute(null));

            vm.ClearChatCommand = new RelayCommand(() => { });
            vm.RequestClearChatCommand.Execute(null);
            Assert.True(vm.IsConfirmingClearChat);
            Assert.True(vm.HandleEscape());
            Assert.False(vm.IsConfirmingClearChat);
            Assert.Equal(SettingsSection.AiAndModel, vm.ActiveSection);

            Assert.True(vm.HandleEscape());
            Assert.Equal(SettingsSection.Overview, vm.ActiveSection);
            Assert.True(vm.IsOverview);
            Assert.False(vm.HandleEscape());

            vm.OpenSectionCommand.Execute("VoiceAndAudio");
            Assert.Equal(SettingsSection.VoiceAndAudio, vm.ActiveSection);
            Assert.Equal("Voice & Audio", vm.ActiveSectionTitle);
            vm.BackToOverviewCommand.Execute(null);
            Assert.Equal(SettingsSection.Overview, vm.ActiveSection);

            vm.RequestProfilesSection();
            Assert.Equal(SettingsSection.GamesAndProfiles, vm.ActiveSection);
            Assert.Equal("Games & Profiles", vm.ActiveSectionTitle);
            Assert.True(vm.HasPendingProfilesScroll);
        }
    }

    [Fact]
    public void Stt_and_tts_compute_devices_patch_immediately_and_trigger_restart_required()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) = SettingsHarness.CreateLoaded(
            autoSaveDebounceDelay: TimeSpan.FromHours(1));
        using (toasts)
        {
            Assert.Equal("cuda", vm.SttDevice);
            Assert.Equal("cuda", vm.TtsDevice);
            Assert.Equal(
                [new SettingOption("cuda", "NVIDIA CUDA (GPU)"), new SettingOption("cpu", "CPU")],
                vm.ComputeDeviceOptions);
            Assert.Equal("Whisper STT \u00B7 CUDA", vm.EngineSttDescription);
            Assert.Equal("Kokoro TTS \u00B7 CUDA", vm.EngineTtsDescription);
            Assert.Equal("STT: CUDA \u00B7 TTS: CUDA", vm.EngineComputeDevicesText);
            Assert.False(vm.HasRestartRequired);

            vm.SttDevice = "bogus";
            Assert.Equal("cuda", vm.SttDevice);
            Assert.Empty(configService.Patches);

            vm.SttDevice = "cpu";
            Assert.Single(configService.Patches);
            Assert.Equal("cpu", configService.Patches[0].Stt!.Device);
            Assert.Null(configService.Patches[0].Tts);
            Assert.True(vm.HasRestartRequired);
            Assert.Contains("stt.device", vm.RestartRequired);
            Assert.Contains("Speech-to-text device", vm.RestartRequiredText, StringComparison.Ordinal);
            Assert.Equal("Restart needed", vm.SaveStatusText);
            Assert.Equal("Whisper STT \u00B7 CPU", vm.EngineSttDescription);
            Assert.Equal("STT: CPU \u00B7 TTS: CUDA", vm.EngineComputeDevicesText);
            Assert.Contains("CPU/CUDA", vm.VoiceAudioSummaryText, StringComparison.Ordinal);

            vm.TtsDevice = "cpu";
            Assert.Equal(2, configService.Patches.Count);
            Assert.Equal("cpu", configService.Patches[1].Tts!.Device);
            Assert.Contains("tts.device", vm.RestartRequired);
            Assert.Contains("Text-to-speech device", vm.RestartRequiredText, StringComparison.Ordinal);
            Assert.Equal("Kokoro TTS \u00B7 CPU", vm.EngineTtsDescription);
            Assert.Equal("STT: CPU \u00B7 TTS: CPU", vm.EngineComputeDevicesText);
            Assert.Contains("CPU", vm.VoiceAudioSummaryText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Soul_subpage_saves_resets_and_handles_null_store_safely()
    {
        (SettingsViewModel nullStoreVm, _, _, ToastService nullToasts) = SettingsHarness.CreateLoaded();
        using (nullToasts)
        {
            nullStoreVm.OpenSection(SettingsSection.Soul);
            Assert.Equal(SettingsSection.Soul, nullStoreVm.ActiveSection);
            Assert.Equal("Soul", nullStoreVm.ActiveSectionTitle);
            Assert.False(string.IsNullOrWhiteSpace(nullStoreVm.SoulEditor.SoulDraftText));
            Assert.False(nullStoreVm.SoulEditor.SaveSoulCommand.CanExecute(null));
            Assert.Equal("Calm & direct \u00B7 Light hints \u00B7 Global", nullStoreVm.SoulSummaryText);
            Assert.DoesNotContain("SOUL.md", nullStoreVm.SoulSummaryText, StringComparison.OrdinalIgnoreCase);
            nullStoreVm.SoulEditor.BackCommand.Execute(null);
            Assert.Equal(SettingsSection.Overview, nullStoreVm.ActiveSection);
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "backseat-soul-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string soulPath = Path.Combine(tempDir, "SOUL.md");
            var store = new SoulStore(soulPath);
            store.EnsureSeeded();

            (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded(soulStore: store);
            using (toasts)
            {
                vm.OpenSection(SettingsSection.Soul);
                Assert.True(vm.SoulEditor.SaveSoulCommand.CanExecute(null));
                Assert.Equal("Calm & direct \u00B7 Light hints \u00B7 Global", vm.SoulSummaryText);
                vm.SoulEditor.SelectSoulToneCommand.Execute(SoulTone.HypeFriendly);
                Assert.Equal("Unsaved changes", vm.SoulSummaryText);

                vm.SoulEditor.SaveSoulCommand.Execute(null);
                Assert.Equal("Saved", vm.SoulEditor.SoulStatusText);
                Assert.Equal("Hype & friendly \u00B7 Light hints \u00B7 Global", vm.SoulSummaryText);
                Assert.Contains("- Tone: Hype & friendly", File.ReadAllText(soulPath), StringComparison.Ordinal);

                vm.SoulEditor.SoulDraftText = "# Custom Coach Soul\nKeep answers crisp.\n";
                Assert.Equal("Unsaved changes", vm.SoulSummaryText);

                vm.SoulEditor.SaveSoulCommand.Execute(null);
                Assert.Equal("Saved", vm.SoulEditor.SoulStatusText);
                Assert.Equal("Calm & direct \u00B7 Light hints \u00B7 Global", vm.SoulSummaryText);
                Assert.DoesNotContain("SOUL.md", vm.SoulSummaryText, StringComparison.OrdinalIgnoreCase);
                Assert.Equal("# Custom Coach Soul\nKeep answers crisp.\n", File.ReadAllText(soulPath));

                vm.SoulEditor.RequestResetSoulCommand.Execute(null);
                Assert.True(vm.SoulEditor.IsConfirmingResetSoul);
                Assert.True(vm.HandleEscape());
                Assert.False(vm.SoulEditor.IsConfirmingResetSoul);
                Assert.Equal(SettingsSection.Soul, vm.ActiveSection);

                vm.SoulEditor.RequestResetSoulCommand.Execute(null);
                vm.SoulEditor.ConfirmResetSoulCommand.Execute(null);
                Assert.False(vm.SoulEditor.IsConfirmingResetSoul);
                Assert.Equal(SoulStore.LoadDefaultTemplate(), File.ReadAllText(soulPath));
                Assert.Equal("Calm & direct \u00B7 Light hints \u00B7 Global", vm.SoulSummaryText);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Soul_editor_exposes_split_global_and_game_coaching_scope()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "backseat-soul-split-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string soulPath = Path.Combine(tempDir, "SOUL.md");
            var store = new SoulStore(soulPath);
            store.EnsureSeeded();
            (SettingsViewModel vm, FakeConfigService config, _, ToastService toasts) =
                SettingsHarness.CreateLoaded(soulStore: store);
            using (toasts)
            {
                vm.OpenSection(SettingsSection.Soul);
                SettingsSoulEditorViewModel editor = vm.SoulEditor;
                Assert.Equal("Path of Exile 2", editor.ActiveGameDisplayName);
                Assert.True(editor.HasCoachingFocusOptions);
                Assert.Equal(4, editor.CoachingFocusOptions.Count);

                editor.SelectGlobalSoulToneCommand.Execute(SoulTone.HypeFriendly);
                editor.SelectGlobalSoulReplyLengthCommand.Execute(SoulReplyLength.Balanced);
                Assert.True(editor.IsGlobalSoulDirty);
                editor.SaveGlobalSoulCommand.Execute(null);
                Assert.False(editor.IsGlobalSoulDirty);
                string soulText = File.ReadAllText(soulPath);
                Assert.Contains("- Tone: Hype & friendly", soulText, StringComparison.Ordinal);
                Assert.Contains("- Reply length: Balanced", soulText, StringComparison.Ordinal);

                editor.SelectCoachingSpoilerGuardCommand.Execute(SoulSpoilerGuard.NoSpoilers);
                editor.CoachingFocusOptions.Single(option => option.Label == "Boss Mechanics").ToggleCommand.Execute(null);
                editor.CoachingCustomInstructions = "Call out slams.";
                Assert.True(editor.IsGameCoachingDirty);
                editor.SaveGameCoachingCommand.Execute(null);
                Assert.False(editor.IsGameCoachingDirty);
                string coachingPath = store.CoachingStore.GetPath("poe2");
                Assert.True(File.Exists(coachingPath));
                string coachingText = File.ReadAllText(coachingPath);
                Assert.Contains("- Spoiler guard: No spoilers", coachingText, StringComparison.Ordinal);
                Assert.Contains("- Coaching focus: Boss Mechanics", coachingText, StringComparison.Ordinal);
                Assert.Contains("Call out slams.", coachingText, StringComparison.Ordinal);
                Assert.DoesNotContain("- Spoiler guard:", soulText, StringComparison.Ordinal);
                Assert.DoesNotContain("## Custom Instructions", soulText, StringComparison.Ordinal);

                config.Config.ActiveProfileKey = "general";
                UiSnapshot snapshot = SettingsHarness.CreateSnapshot() with { ActiveProfile = "general" };
                vm.Update(snapshot);
                Assert.Equal("General Gaming", editor.ActiveGameDisplayName);
                Assert.False(editor.HasCoachingFocusOptions);
                Assert.Empty(editor.CoachingFocusOptions);
                Assert.Equal(SoulSpoilerGuard.LightHints, editor.SelectedCoachingSpoilerGuard);
                Assert.Equal("", editor.CoachingCustomInstructions);
                Assert.DoesNotContain(
                    "chaos resistance",
                    editor.CoachingCustomInstructionsPlaceholder,
                    StringComparison.OrdinalIgnoreCase);
                Assert.Equal(SoulTone.HypeFriendly, editor.SelectedGlobalSoulTone);
                Assert.Equal(SoulReplyLength.Balanced, editor.SelectedGlobalSoulReplyLength);
                Assert.False(editor.IsGameCoachingDirty);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Engine_provider_label_and_overview_summaries_track_active_provider()
    {
        (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded();
        using (toasts)
        {
            vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine() with { LlmProvider = "agy" }));
            Assert.Equal("Antigravity CLI", vm.EngineLlmProviderLabel);
            Assert.Contains("Antigravity", vm.AiModelSummaryText, StringComparison.Ordinal);
            Assert.Equal("F8 \u00B7 F9", vm.HotkeysSummaryText);
            Assert.Equal("All ready \u00B7 CUDA", vm.SystemHealthOverviewText);

            vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(llmModel: "sonnet") with { LlmProvider = "claude" }));
            Assert.Equal("Claude Code CLI", vm.EngineLlmProviderLabel);

            vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(llmModel: "gpt-5.4") with { LlmProvider = "codex" }));
            Assert.Equal("Codex CLI", vm.EngineLlmProviderLabel);

            vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(llmModel: "opencode-go/deepseek-v4.1-flash") with { LlmProvider = "pi" }));
            Assert.Equal("pi CLI", vm.EngineLlmProviderLabel);
        }
    }

    [Fact]
    public async Task Reverting_compute_device_to_startup_value_clears_restart_required()
    {
        (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded();
        using (toasts)
        {
            vm.TtsDevice = "cpu";
            await vm.FlushPendingSaveAsync();
            Assert.True(vm.HasRestartRequired);
            Assert.Contains("tts.device", vm.RestartRequired);

            vm.TtsDevice = "cuda";
            await vm.FlushPendingSaveAsync();
            Assert.False(vm.HasRestartRequired);
            Assert.Empty(vm.RestartRequired);
        }
    }

    [Fact]
    public async Task RequirePoe2ItemOnF10_loads_gates_saves_resets_and_reloads_cleanly()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) =
            SettingsHarness.CreateLoaded(autoSaveDebounceDelay: TimeSpan.FromHours(1));
        using (vm)
        using (toasts)
        {
            Assert.True(vm.RequirePoe2ItemOnF10);
            Assert.True(vm.CanEditRequirePoe2ItemOnF10);
            Assert.False(vm.IsDirty);
            Assert.Null(vm.BuildPatch());

            vm.RequirePoe2ItemOnF10 = false;
            Assert.False(vm.RequirePoe2ItemOnF10);
            Poe2ConfigPatch pendingPoe2 = Assert.IsType<Poe2ConfigPatch>(
                Assert.Single(configService.Patches).Poe2);
            Assert.False(pendingPoe2.RequirePoe2ItemOnF10);

            await vm.FlushPendingSaveAsync();
            Assert.False(configService.View.Poe2.RequirePoe2ItemOnF10);
            Assert.False(vm.IsDirty);
            Assert.Null(vm.BuildPatch());
            Assert.Empty(vm.RestartRequired);
            Assert.True(vm.CanResetGamesAndProfiles);

            vm.ResetGamesAndProfilesCommand.Execute(null);
            await WaitUntilAsync(() => vm.RequirePoe2ItemOnF10 && !vm.CanResetGamesAndProfiles);
            Assert.True(configService.View.Poe2.RequirePoe2ItemOnF10);
            Assert.Equal("Reset to defaults", vm.SaveStatusText);

            vm.Poe2Enabled = false;
            await vm.FlushPendingSaveAsync();
            Assert.False(vm.CanEditRequirePoe2ItemOnF10);
            vm.Poe2Enabled = true;
            await vm.FlushPendingSaveAsync();
            Assert.True(vm.CanEditRequirePoe2ItemOnF10);

            configService.View.Poe2.RequirePoe2ItemOnF10 = false;
            await vm.LoadAsync();
            Assert.False(vm.RequirePoe2ItemOnF10);
            Assert.False(vm.IsDirty);

            configService.View.Poe2.RequirePoe2ItemOnF10 = true;
            await vm.LoadAsync();
            Assert.True(vm.RequirePoe2ItemOnF10);
            Assert.True(vm.CanEditRequirePoe2ItemOnF10);
            Assert.True(ConfigDefaultsCatalog.IsGamesAndProfilesDefault(configService.View));
        }
    }

    [Fact]
    public async Task Voice_compute_controls_show_only_for_active_engine_even_when_zonos_weights_installed()
    {
        const long totalCoreBytes = 1_115_922_128L;
        var zonosManager = new StubZonosModelManager
        {
            AreWeightsInstalled = true,
            IsServerBinaryInstalled = true,
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                totalCoreBytes,
                totalCoreBytes,
                1.0,
                ["savannah"]),
        };
        ConfigView initial = SettingsHarness.CreateConfig();
        var configService = new PocketTtsFakeConfigService(initial);
        var devices = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        using ToastService toasts = SettingsHarness.CreateToasts();
        using var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            devices,
            voicePreview: new FakeVoicePreviewService(),
            voiceCatalog: new FakeVoiceCatalog(),
            autoSaveDebounceDelay: TimeSpan.Zero,
            zonosModelManager: zonosManager);

        await vm.EnsureLoadedAsync();

        // Kokoro-82M active: Kokoro TTS device shown, ZONOS3-Mini and Supertonic hidden
        Assert.True(vm.IsKokoroTtsSelected);
        Assert.True(vm.IsTtsDeviceEnabled);
        Assert.False(vm.ShowZonosOptionsCard);
        Assert.False(vm.IsSupertonicSelected);

        // ZONOS3-Mini active: ZONOS3-Mini performance shown, Kokoro TTS device and Supertonic hidden
        vm.TtsEngine = TtsEngineCatalog.Zonos;
        await vm.FlushPendingSaveAsync();
        Assert.True(vm.IsZonosSelected);
        Assert.True(vm.ShowZonosOptionsCard);
        Assert.False(vm.IsKokoroTtsSelected);
        Assert.False(vm.IsTtsDeviceEnabled);
        Assert.False(vm.IsSupertonicSelected);

        // Pocket TTS active: neither Kokoro nor ZONOS3-Mini nor Supertonic controls shown
        vm.TtsEngine = TtsEngineCatalog.PocketTts;
        await vm.FlushPendingSaveAsync();
        Assert.True(vm.IsPocketTtsSelected);
        Assert.False(vm.IsKokoroTtsSelected);
        Assert.False(vm.IsTtsDeviceEnabled);
        Assert.False(vm.ShowZonosOptionsCard);
        Assert.False(vm.IsSupertonicSelected);

        // Supertonic active: Supertonic quality shown, Kokoro and ZONOS3-Mini hidden
        vm.TtsEngine = TtsEngineCatalog.Supertonic;
        await vm.FlushPendingSaveAsync();
        Assert.True(vm.IsSupertonicSelected);
        Assert.False(vm.IsKokoroTtsSelected);
        Assert.False(vm.IsTtsDeviceEnabled);
        Assert.False(vm.ShowZonosOptionsCard);
    }

    private sealed class StubZonosModelManager : IZonosModelManager
    {
        public string EngineKey => TtsEngineCatalog.Zonos;

        public bool IsServerBinaryInstalled { get; set; }

        public bool AreWeightsInstalled { get; set; }

        public string ServerExecutablePath => @"C:\temp\zonos3-server.exe";

        public string ModelsDirectory => @"C:\temp\zonos3-mini";

        public TtsEngineDownloadStatus Status { get; set; } = new(
            TtsEngineDownloadState.NotDownloaded,
            false,
            0,
            1_115_922_128L,
            0.0,
            []);

        public TtsEngineDownloadStatus GetStatus() => Status;

        public Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default) => Task.FromResult(Status);

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default) => Task.FromResult($@"C:\temp\voices\{voiceId}.safetensors");

        public void CancelActiveDownload() { }
    }

    private static ConfigView CloneForTest(ConfigView source)
    {
        ConfigView copy = SettingsHarness.CreateConfig();
        FakeConfigService.ApplyPatch(copy, new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                InputDevice = source.Audio.InputDevice,
                OutputDevice = source.Audio.OutputDevice,
                ChimesEnabled = source.Audio.ChimesEnabled,
                ChimesVolume = source.Audio.ChimesVolume,
                RecordingMode = source.Audio.RecordingMode,
                SilenceDetector = source.Audio.SilenceDetector,
                VadThreshold = source.Audio.VadThreshold,
                SilenceStopMs = source.Audio.SilenceStopMs,
                SilenceThresholdRms = source.Audio.SilenceThresholdRms,
                MinSpeechMs = source.Audio.MinSpeechMs,
                NoSpeechTimeoutMs = source.Audio.NoSpeechTimeoutMs,
                TtsMuted = source.Audio.TtsMuted,
            },
            Ui = new UiConfigPatch
            {
                SpeakTypedReplies = source.Ui.SpeakTypedReplies,
                MinimizeToTray = source.Ui.MinimizeToTray,
                CloseToTray = source.Ui.CloseToTray,
            },
        });
        return copy;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting for expected ViewModel state.");
    }

    private static ConfigPatchResult ApplyAudioAndUiPatch(ConfigView view, ConfigPatch patch)
    {
        FakeConfigService.ApplyPatch(view, patch);
        return new ConfigPatchResult { Config = view, RestartRequired = [] };
    }
}
