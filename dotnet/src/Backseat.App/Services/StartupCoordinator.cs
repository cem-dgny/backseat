using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Llm;
using Backseat.Core.Poe2;
using Backseat.Core.Rpc;
using Microsoft.Extensions.Logging;

namespace Backseat.App.Services;

/// <summary>
/// Executes the ordered backend warmup sequence (repository root parity with
/// Python <c>main.py</c>): attach RPC/poller, start audio workers, warm STT,
/// warm TTS, start the LLM backend, start hotkeys, and publish Ready. All fatal
/// failures end in <see cref="UiState.Error"/> with an actionable error card;
/// an LLM startup failure emits <c>llm_startup_failed</c> and still starts
/// hotkeys and reaches <see cref="UiState.Ready"/> with detail
/// <c>LLM unavailable; hotkeys active</c>.
/// </summary>
public sealed class StartupCoordinator
{
    internal static readonly TimeSpan DefaultVadWarmupTimeout = TimeSpan.FromSeconds(15);

    private readonly AppConfig _config;
    private readonly UiEventBus _bus;
    private readonly IOrchestrator _orchestrator;
    private readonly ISpeechToText _speechToText;
    private readonly ITextToSpeech _textToSpeech;
    private readonly ILlmBackend _llmBackend;
    private readonly IHotkeyService _hotkeys;
    private readonly ILogger _logger;
    private readonly LoopbackHttpServer? _rpcServer;
    private readonly ClientLogPoller? _clientLogPoller;
    private readonly Func<CancellationToken, Task>? _prepareCuda;
    private readonly Func<CancellationToken, IProgress<double>?, Task>? _prepareCudaWithProgress;
    private readonly IVoiceActivityDetector? _vad;
    private readonly Action? _onTtsWarmedUp;
    private readonly ISecretStore? _secretStore;
    private readonly TimeSpan _vadWarmupTimeout;

    public StartupCoordinator(
        AppConfig config,
        UiEventBus bus,
        IOrchestrator orchestrator,
        ISpeechToText speechToText,
        ITextToSpeech textToSpeech,
        ILlmBackend llmBackend,
        IHotkeyService hotkeys,
        ILogger logger,
        LoopbackHttpServer? rpcServer = null,
        ClientLogPoller? clientLogPoller = null,
        Func<CancellationToken, Task>? prepareCuda = null,
        Func<CancellationToken, IProgress<double>?, Task>? prepareCudaWithProgress = null,
        IVoiceActivityDetector? vad = null,
        Action? onTtsWarmedUp = null,
        ISecretStore? secretStore = null)
        : this(
            config,
            bus,
            orchestrator,
            speechToText,
            textToSpeech,
            llmBackend,
            hotkeys,
            logger,
            rpcServer,
            clientLogPoller,
            prepareCuda,
            prepareCudaWithProgress,
            vad,
            DefaultVadWarmupTimeout,
            onTtsWarmedUp,
            secretStore)
    {
    }

    internal StartupCoordinator(
        AppConfig config,
        UiEventBus bus,
        IOrchestrator orchestrator,
        ISpeechToText speechToText,
        ITextToSpeech textToSpeech,
        ILlmBackend llmBackend,
        IHotkeyService hotkeys,
        ILogger logger,
        LoopbackHttpServer? rpcServer,
        ClientLogPoller? clientLogPoller,
        Func<CancellationToken, Task>? prepareCuda,
        Func<CancellationToken, IProgress<double>?, Task>? prepareCudaWithProgress,
        IVoiceActivityDetector? vad,
        TimeSpan vadWarmupTimeout,
        Action? onTtsWarmedUp = null,
        ISecretStore? secretStore = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(orchestrator);
        ArgumentNullException.ThrowIfNull(speechToText);
        ArgumentNullException.ThrowIfNull(textToSpeech);
        ArgumentNullException.ThrowIfNull(llmBackend);
        ArgumentNullException.ThrowIfNull(hotkeys);
        ArgumentNullException.ThrowIfNull(logger);
        if (vadWarmupTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(vadWarmupTimeout),
                vadWarmupTimeout,
                "VAD warmup timeout must be positive.");
        }

        _config = config;
        _bus = bus;
        _orchestrator = orchestrator;
        _speechToText = speechToText;
        _textToSpeech = textToSpeech;
        _llmBackend = llmBackend;
        _hotkeys = hotkeys;
        _logger = logger;
        _rpcServer = rpcServer;
        _clientLogPoller = clientLogPoller;
        _prepareCuda = prepareCuda;
        _prepareCudaWithProgress = prepareCudaWithProgress;
        _vad = vad;
        _onTtsWarmedUp = onTtsWarmedUp;
        _secretStore = secretStore;
        _vadWarmupTimeout = vadWarmupTimeout;
    }

    public async Task RunAsync(CancellationToken ct = default)
    {
        string provider = LlmProviderCatalog.NormalizeKey(_config.Llm.Provider);
        string ttsEngineKey = TtsEngineCatalog.NormalizeKey(_config.Tts.Engine);
        var warmup = new WarmupProgressTracker(_bus, provider, ttsEngine: ttsEngineKey);
        try
        {
            warmup.SetRunning(WarmupStepIds.Cuda, "Checking CUDA 13 and cuDNN 9");
            _bus.EmitState(UiState.Starting, detail: "Checking CUDA runtime & cuDNN");
            bool sawCudaProgress = false;
            if (_prepareCudaWithProgress is not null || _prepareCuda is not null)
            {
                try
                {
                    if (_prepareCudaWithProgress is not null)
                    {
                        var cudaProgress = new SynchronousProgress<double>(value =>
                        {
                            if (value > 0)
                            {
                                sawCudaProgress = true;
                            }

                            warmup.SetProgress(WarmupStepIds.Cuda, value * 100.0);
                        });
                        await _prepareCudaWithProgress(ct, cudaProgress).ConfigureAwait(false);
                    }
                    else
                    {
                        await _prepareCuda!(ct).ConfigureAwait(false);
                    }

                    warmup.SetDone(
                        WarmupStepIds.Cuda,
                        sawCudaProgress ? "cuDNN 9 downloaded" : "CUDA 13 / cuDNN 9 checked");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "CUDA runtime preparation failed; speech engines will use their CPU fallbacks when available.");
                    warmup.SetFailed(WarmupStepIds.Cuda, "CUDA preparation failed; CPU fallback");
                }
            }
            else
            {
                warmup.SetDone(WarmupStepIds.Cuda, "CUDA 13 / cuDNN 9 checked");
            }

            try
            {
                _bus.EmitGearUpdated(_orchestrator.GetGearSlots());
                _bus.EmitStaging(_orchestrator.GetStagingState());
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to publish initial gear or staging state");
            }

            if (_rpcServer is not null)
            {
                _rpcServer.Start();
                _logger.LogInformation("Memory RPC server listening on {BaseUrl}", _rpcServer.BaseUrl);
            }

            warmup.SetRunning(WarmupStepIds.ClientLog, "Watching Client.txt");
            if (_clientLogPoller is not null)
            {
                try
                {
                    await _clientLogPoller.StartAsync().ConfigureAwait(false);
                    _bus.PatchEngine(current => current with { ClientLogReady = true });
                    warmup.SetDone(WarmupStepIds.ClientLog, "Watching Client.txt");
                }
                catch (Exception)
                {
                    warmup.SetFailed(WarmupStepIds.ClientLog, "Client.txt start failed");
                    throw;
                }
            }
            else
            {
                warmup.SetDone(WarmupStepIds.ClientLog, "Client log disabled");
            }

            await _orchestrator.StartAsync(ct).ConfigureAwait(false);

            _bus.EmitState(UiState.Starting, detail: "Loading Whisper STT");
            warmup.SetRunning(WarmupStepIds.Whisper, $"Preparing {_config.Stt.Model}");
            var whisperProgress = new SynchronousProgress<double>(fraction =>
                warmup.SetProgress(WarmupStepIds.Whisper, fraction * 100.0));
            await Task.Run(() => _speechToText.Warmup(whisperProgress), ct).ConfigureAwait(false);
            string? sttModel = string.IsNullOrWhiteSpace(_speechToText.ModelName)
                ? null
                : _speechToText.ModelName;
            _bus.PatchEngine(current => current with
            {
                SttReady = true,
                SttModel = sttModel ?? current.SttModel,
            });
            _logger.LogInformation(
                "Whisper STT ready (model={Model}, configured={Configured}, active={Active})",
                _speechToText.ModelName,
                _speechToText.ConfiguredDevice,
                _speechToText.ActiveDevice);
            warmup.SetDone(
                WarmupStepIds.Whisper,
                $"{_speechToText.ModelName} on {_speechToText.ActiveDevice}");

            bool cpuOnlyTts = TtsEngineCatalog.IsCpuOnly(ttsEngineKey);
            bool downloadableTts = TtsEngineCatalog.GetDescriptor(ttsEngineKey).RequiresDownload;
            string ttsEngineDisplay = WarmupProgressTracker.TtsDisplayName(ttsEngineKey);
            string ttsDownloadDisplay = WarmupProgressTracker.TtsDownloadDisplayName(ttsEngineKey);
            string engineKeyBeforeTtsWarmup = TtsEngineCatalog.NormalizeKey(_bus.Snapshot.Engine.TtsEngine);
            string ttsVoice = ttsEngineKey switch
            {
                TtsEngineCatalog.PocketTts => TtsEngineCatalog.NormalizePocketVoice(_config.Tts.PocketVoice),
                TtsEngineCatalog.Supertonic => TtsEngineCatalog.NormalizeSupertonicVoice(_config.Tts.SupertonicVoice),
                TtsEngineCatalog.Zonos => TtsEngineCatalog.NormalizeZonosVoice(_config.Tts.ZonosVoice),
                _ => _config.Tts.Voice,
            };
            _bus.EmitState(
                UiState.Starting,
                detail: WarmupProgressTracker.TtsWarmupLabel(ttsEngineKey));
            warmup.SetRunning(WarmupStepIds.Kokoro, $"Preparing {ttsVoice}");
            var ttsProgress = new SynchronousProgress<double>(fraction =>
                warmup.SetProgress(WarmupStepIds.Kokoro, fraction * 100.0));
            bool ttsReady = false;
            try
            {
                await Task.Run(() => _textToSpeech.Warmup(ttsProgress), ct).ConfigureAwait(false);
                ttsReady = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (downloadableTts && ex is not OutOfMemoryException)
            {
                _logger.LogWarning(
                    ex,
                    "{Engine} startup failed; continuing with chat and STT available.",
                    ttsEngineDisplay);
                _bus.EmitError(new UiErrorInfo
                {
                    Code = "tts_startup_failed",
                    Title = $"{ttsDownloadDisplay} failed to start",
                    Message = ErrorMessage(ex),
                    Hint = $"Download {ttsDownloadDisplay} in Settings -> Voice & Audio or switch back to Kokoro-82M.",
                    Recoverable = true,
                });
                warmup.SetFailed(WarmupStepIds.Kokoro, ErrorMessage(ex));
            }

            string activeTtsVoice = string.IsNullOrWhiteSpace(_textToSpeech.Voice)
                ? ttsVoice
                : _textToSpeech.Voice;
            string activeTtsDevice = cpuOnlyTts ? "cpu" : _textToSpeech.ActiveDevice;
            _bus.PatchEngine(current =>
            {
                string currentEngineKey = TtsEngineCatalog.NormalizeKey(current.TtsEngine);
                bool engineChangedDuringWarmup =
                    !string.Equals(currentEngineKey, engineKeyBeforeTtsWarmup, StringComparison.Ordinal)
                    && !string.Equals(currentEngineKey, ttsEngineKey, StringComparison.Ordinal);
                if (engineChangedDuringWarmup)
                {
                    return current;
                }

                if (!string.IsNullOrWhiteSpace(current.TtsWarmupError))
                {
                    return current;
                }

                return current with
                {
                    TtsReady = ttsReady,
                    TtsVoice = activeTtsVoice,
                    TtsEngine = ttsEngineKey,
                    TtsDevice = activeTtsDevice,
                };
            });
            if (ttsReady)
            {
                _logger.LogInformation(
                    "{Engine} ready (voice={Voice}, configured={Configured}, active={Active})",
                    ttsEngineDisplay,
                    _textToSpeech.Voice,
                    _textToSpeech.ConfiguredDevice,
                    _textToSpeech.ActiveDevice);
                warmup.SetDone(
                    WarmupStepIds.Kokoro,
                    $"{activeTtsVoice} on {activeTtsDevice}");
            }

            if (_onTtsWarmedUp is not null)
            {
                try
                {
                    _onTtsWarmedUp();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogWarning(ex, "Post-TTS warmup callback failed");
                }
            }

            string mode = (_config.Audio.RecordingMode ?? string.Empty).Trim().ToLowerInvariant();
            string detector = (_config.Audio.SilenceDetector ?? string.Empty).Trim().ToLowerInvariant();
            bool controllerTapVoice = _config.ControllerHotkeys.Enabled
                && string.Equals(
                    (_config.ControllerHotkeys.VoiceTriggerMode ?? string.Empty).Trim(),
                    "tap",
                    StringComparison.OrdinalIgnoreCase);
            bool needsVadWarmup = detector == "vad"
                && (mode is "tap_silence" or "open_mic" || controllerTapVoice);
            if (needsVadWarmup && _vad is not null)
            {
                _bus.EmitState(UiState.Starting, detail: "Loading Silero VAD");
                using var vadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                vadCts.CancelAfter(_vadWarmupTimeout);
                try
                {
                    bool vadReady = await _vad.EnsureReadyAsync(null, vadCts.Token).ConfigureAwait(false);
                    if (vadReady)
                    {
                        _logger.LogInformation("Silero VAD ready for tap mode.");
                        _orchestrator.ReportVadWarmupStatus(true, null);
                    }
                    else if (vadCts.IsCancellationRequested && !ct.IsCancellationRequested)
                    {
                        _logger.LogWarning(
                            "Silero VAD startup warmup timed out; tap mode will use RMS fallback.");
                        _orchestrator.ReportVadWarmupStatus(
                            false,
                            "Silero VAD startup warmup timed out; using RMS volume fallback.");
                    }
                    else
                    {
                        _logger.LogWarning("Silero VAD unavailable at startup; tap mode will use RMS fallback.");
                        _orchestrator.ReportVadWarmupStatus(
                            false,
                            "Silero VAD unavailable at startup; using RMS volume fallback.");
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException) when (vadCts.IsCancellationRequested)
                {
                    _logger.LogWarning(
                        "Silero VAD startup warmup timed out; tap mode will use RMS fallback.");
                    _orchestrator.ReportVadWarmupStatus(
                        false,
                        "Silero VAD startup warmup timed out; using RMS volume fallback.");
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogWarning(
                        ex,
                        "Silero VAD unavailable at startup; tap mode will use RMS fallback.");
                    _orchestrator.ReportVadWarmupStatus(
                        false,
                        "Silero VAD unavailable at startup; using RMS volume fallback.");
                }
            }

            _bus.EmitState(
                UiState.Starting,
                detail: provider == LlmProviderCatalog.Agy
                    ? "Warming agy session"
                    : $"Warming {provider} session");
            bool httpApiProvider = LlmProviderCatalog.IsHttpApiProvider(provider);
            bool localProvider = LlmProviderCatalog.IsLocalProvider(provider);
            string configuredModel = (_config.Llm.Model ?? string.Empty).Trim();
            string model;
            if (configuredModel.Length > 0)
            {
                model = configuredModel;
            }
            else if (provider == LlmProviderCatalog.Agy || !LlmProviderCatalog.IsKnown(provider))
            {
                model = "agy default";
            }
            else
            {
                string providerDefault = LlmProviderCatalog.DefaultModelFor(provider);
                model = providerDefault.Length > 0
                    ? providerDefault
                    : provider == LlmProviderCatalog.Codex ? "Codex default" : "default";
            }

            string effort = (_config.Llm.Effort ?? string.Empty).Trim().ToLowerInvariant();
            string agyDetail = effort.Length > 0 ? $"{model} \u00b7 effort {effort}" : model;
            warmup.SetRunning(WarmupStepIds.Agy, agyDetail);
            bool llmReady = false;
            bool httpApiKeyMissing = false;
            ISecretStore? secretStore = _secretStore;
            if (httpApiProvider && !localProvider && secretStore is not null)
            {
                string? storedKey;
                try
                {
                    storedKey = secretStore.GetSecret(SecretKeys.ForLlmProvider(provider));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogWarning(ex, "Could not read the stored {Provider} API key at startup.", provider);
                    storedKey = string.Empty;
                }

                httpApiKeyMissing = string.IsNullOrWhiteSpace(storedKey);
            }

            try
            {
                await _llmBackend.StartAsync(_config.ActiveProfile(), ct).ConfigureAwait(false);
                if (httpApiKeyMissing)
                {
                    string displayName = LlmProviderCatalog.LabelForProvider(provider);
                    const string title = "API key needed";
                    string message = $"No API key is saved for {displayName}.";
                    string hint = $"Open Settings -> AI & Model or run the setup wizard to add a {displayName} API key, then retry.";
                    _logger.LogWarning(
                        "LLM backend waiting for {Provider} API key; continuing with hotkeys only",
                        provider);
                    _bus.EmitError(new UiErrorInfo
                    {
                        Code = "llm_startup_failed",
                        Title = title,
                        Message = message,
                        Hint = hint,
                        Recoverable = true,
                    });
                    warmup.SetFailed(WarmupStepIds.Agy, message);
                }
                else
                {
                    llmReady = true;
                    _bus.PatchEngine(current => current with
                    {
                        LlmReady = true,
                        LlmModel = string.IsNullOrWhiteSpace(_config.Llm.Model)
                            ? current.LlmModel
                            : _config.Llm.Model,
                    });
                    _logger.LogInformation(
                        "LLM backend ready (provider={Provider}, model={Model}, profile={Profile})",
                        provider,
                        _config.Llm.Model,
                        _config.ActiveProfileKey);
                    warmup.SetDone(WarmupStepIds.Agy, agyDetail);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Initial LLM startup failed; continuing with hotkeys only");
                _bus.EmitError(new UiErrorInfo
                {
                    Code = "llm_startup_failed",
                    Title = "LLM backend failed to start",
                    Message = ErrorMessage(ex),
                    Hint = localProvider
                        ? "Start Ollama or LM Studio and check your Local server URL in Settings -> AI & Model, then retry."
                        : httpApiProvider
                            ? $"Open Settings -> AI & Model or run the setup wizard to check the {provider} API key, then retry."
                            : provider == LlmProviderCatalog.Agy
                                ? "Check agy installation and login, then retry."
                                : $"Check {provider} installation and login, then retry.",
                    Recoverable = true,
                });
                warmup.SetFailed(WarmupStepIds.Agy, ErrorMessage(ex));
            }

            try
            {
                _hotkeys.Start();
                _logger.LogInformation("Hotkey listener started");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Hotkey listener failed to start");
                if (llmReady)
                {
                    throw;
                }
            }

            _orchestrator.MarkReady();
            if (llmReady)
            {
                string pttVision = string.IsNullOrWhiteSpace(_config.Hotkeys.PttVision)
                    ? "F9"
                    : _config.Hotkeys.PttVision.Trim();
                string conversation = (_config.Hotkeys.Conversation ?? string.Empty).Trim();
                string verb = string.Equals(
                    (_config.Audio.RecordingMode ?? string.Empty).Trim(),
                    "tap_silence",
                    StringComparison.OrdinalIgnoreCase)
                    ? "Tap"
                    : "Hold";
                _bus.EmitState(
                    UiState.Ready,
                    detail: ReadyHintFormatter.Format(verb, pttVision, conversation, mode));
            }
            else
            {
                _bus.EmitState(UiState.Ready, detail: "LLM unavailable; hotkeys active");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.LogInformation("Backend startup cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Backend startup failed");
            warmup.FailRunning(ErrorMessage(ex));
            _bus.EmitError(new UiErrorInfo
            {
                Code = "startup_failed",
                Title = "Engine startup failed",
                Message = ErrorMessage(ex),
                Hint = LlmRecoveryHints.ForStartupFailure(_config.Llm.Provider),
                Recoverable = false,
            });
        }
    }

    private static string ErrorMessage(Exception exception)
    {
        return string.IsNullOrWhiteSpace(exception.Message)
            ? exception.GetType().Name
            : exception.Message;
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
