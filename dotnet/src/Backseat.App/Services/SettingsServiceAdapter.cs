using System.Windows;
using Backseat.App.Themes;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Llm;
using Backseat.Core.Poe2;
using Backseat.Core.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.App.Services;

/// <summary>
/// Wraps <see cref="IConfigService"/> so successful patches apply live side
/// effects: hotkey listener reload, snapshot hotkey update, and compaction
/// threshold broadcast. Shared-config hot-reloadable values (chimes volume,
/// TTS speed, TTS volume, memory enabled/history limit) apply automatically
/// because all runtime components read the same <see cref="AppConfig"/> instance.
/// </summary>
public sealed class SettingsServiceAdapter : IConfigService, IDisposable
{
    public static readonly TimeSpan WarmupShutdownTimeout = TimeSpan.FromMilliseconds(200);

    private readonly IConfigService _inner;
    private readonly UiEventBus? _bus;
    private readonly IHotkeyService? _hotkeys;
    private readonly IControllerHotkeyService? _controllerHotkeys;
    private readonly ILogger _logger;
    private readonly IOrchestrator? _orchestrator;
    private readonly IVoiceActivityDetector? _vad;
    private readonly Action? _onAutoStageConfigChanged;
    private readonly Action<string, string?>? _onPob2PathChanged;
    private readonly Func<string, CancellationToken, Task>? _onTtsEngineChanged;
    private readonly Func<bool, int, CancellationToken, Task>? _onZonosOptionsChanged;
    private readonly Action<string>? _onThemeChanged;
    private readonly IAudioPlayer? _player;
    private readonly string _runningSttDevice;
    private readonly string _runningTtsDevice;
    private readonly object _warmupGate = new();
    private readonly List<Task> _warmupTasks = [];
    private CancellationTokenSource? _warmupCts;
    private bool _disposed;

    public SettingsServiceAdapter(
        IConfigService inner,
        UiEventBus? bus = null,
        IHotkeyService? hotkeys = null,
        ILogger? logger = null,
        IOrchestrator? orchestrator = null,
        IVoiceActivityDetector? vad = null,
        Action? onAutoStageConfigChanged = null,
        Action<string, string?>? onPob2PathChanged = null,
        Func<string, CancellationToken, Task>? onTtsEngineChanged = null,
        IControllerHotkeyService? controllerHotkeys = null,
        Action<string>? onThemeChanged = null,
        Func<bool, int, CancellationToken, Task>? onZonosOptionsChanged = null,
        IAudioPlayer? player = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _bus = bus;
        _hotkeys = hotkeys;
        _controllerHotkeys = controllerHotkeys;
        _logger = logger ?? NullLogger.Instance;
        _orchestrator = orchestrator;
        _vad = vad;
        _onAutoStageConfigChanged = onAutoStageConfigChanged;
        _onPob2PathChanged = onPob2PathChanged;
        _onTtsEngineChanged = onTtsEngineChanged;
        _onZonosOptionsChanged = onZonosOptionsChanged;
        _onThemeChanged = onThemeChanged;
        _player = player;
        _runningSttDevice = NormalizeComputeDevice(inner.Config.Stt.Device);
        _runningTtsDevice = NormalizeComputeDevice(inner.Config.Tts.Device);
    }

    public AppConfig Config => _inner.Config;

    public ConfigView GetView() => _inner.GetView();

    public async Task<ConfigPatchResult> PatchAsync(ConfigPatch patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        AppConfig before = _inner.Config;
        string previousProvider = before.Llm.Provider;
        string previousModel = before.Llm.Model;
        string previousEffort = before.Llm.Effort;
        bool previousGeminiSearchGrounding = before.Llm.GeminiSearchGrounding;
        string previousApiBaseUrl = before.Llm.ApiBaseUrl ?? string.Empty;
        int previousAutoAtTurns = SnapshotBuilder.EffectiveAutoAtTurns(before.Llm);
        string previousTtsVoice = before.Tts.Voice;
        string previousTtsEngine = TtsEngineCatalog.NormalizeKey(before.Tts.Engine);
        double previousTtsVolume = before.Tts.Volume;
        string previousPocketVoice = before.Tts.PocketVoice ?? string.Empty;
        string previousSupertonicVoice = before.Tts.SupertonicVoice ?? string.Empty;
        string previousZonosVoice = before.Tts.ZonosVoice ?? string.Empty;
        bool previousZonosUseGpu = before.Tts.ZonosUseGpu;
        int previousZonosIdleUnloadMinutes = before.Tts.ZonosIdleUnloadMinutes;
        bool previousTtsMuted = before.Audio.TtsMuted;
        string previousRecordingMode = before.Audio.RecordingMode;
        string previousDetector = before.Audio.SilenceDetector;
        bool previousControllerTapVoice = before.ControllerHotkeys.Enabled
            && string.Equals(
                (before.ControllerHotkeys.VoiceTriggerMode ?? string.Empty).Trim(),
                "tap",
                StringComparison.OrdinalIgnoreCase);
        string previousInputDevice = before.Audio.InputDevice ?? string.Empty;
        string previousOutputDevice = before.Audio.OutputDevice ?? string.Empty;
        bool previousPoe2Enabled = before.Poe2.Enabled;
        bool previousAutoStage = before.Poe2.AutoStageCopiedItems;
        string previousPob2Path = before.Poe2.Pob2BuildPath ?? string.Empty;
        string previousTheme = ThemeCatalog.NormalizeTheme(before.Ui.Theme);
        UiSettingsView previousUi = SnapshotBuilder.UiSettingsView(before);
        bool hotkeysPatched = patch.Hotkeys is not null;
        bool controllerHotkeysPatched = patch.ControllerHotkeys is not null;

        ConfigPatchResult result = await _inner.PatchAsync(patch).ConfigureAwait(false);
        result = MergeComputeDeviceRestartKeys(patch, result);
        result = StripControllerHotkeyRestartKeys(result);
        AppConfig config = _inner.Config;
        bool geminiSearchGroundingChanged = config.Llm.GeminiSearchGrounding != previousGeminiSearchGrounding;
        bool apiBaseUrlChanged = !string.Equals(
            config.Llm.ApiBaseUrl ?? string.Empty,
            previousApiBaseUrl,
            StringComparison.Ordinal);
        bool? rollbackGeminiSearchGrounding = geminiSearchGroundingChanged
            ? previousGeminiSearchGrounding
            : null;
        string? rollbackApiBaseUrl = apiBaseUrlChanged ? previousApiBaseUrl : null;

        if (hotkeysPatched && _hotkeys is not null)
        {
            try
            {
                _hotkeys.Reload(config.Hotkeys);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to reload hotkeys after config patch");
            }
        }

        if (controllerHotkeysPatched && _controllerHotkeys is not null)
        {
            try
            {
                _controllerHotkeys.Reload(config.ControllerHotkeys);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogError(ex, "Failed to reload controller hotkeys after config patch");
            }
        }

        _bus?.SetHotkeys(SnapshotBuilder.HotkeysView(config.Hotkeys));
        if (Math.Abs(config.Tts.Volume - previousTtsVolume) > 1e-9 && _player is not null)
        {
            try
            {
                _player.SetVolume(config.Tts.Volume);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Failed to apply TTS volume after config patch");
            }
        }

        string nextTheme = ThemeCatalog.NormalizeTheme(config.Ui.Theme);
        if (!string.Equals(previousTheme, nextTheme, StringComparison.Ordinal))
        {
            ApplyThemeLive(nextTheme);
        }

        UiSettingsView nextUi = SnapshotBuilder.UiSettingsView(config);
        if (!Equals(previousUi, nextUi))
        {
            _bus?.SetUiSettings(nextUi);
        }

        if (patch.Audio is not null && _orchestrator is not null)
        {
            try
            {
                _orchestrator.ReloadAudioConfiguration();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Failed to reload audio configuration after config patch");
            }
        }

        if (_vad is not null)
        {
            string recordingMode = (config.Audio.RecordingMode ?? string.Empty).Trim().ToLowerInvariant();
            string detector = (config.Audio.SilenceDetector ?? string.Empty).Trim().ToLowerInvariant();
            string previousMode = (previousRecordingMode ?? string.Empty).Trim().ToLowerInvariant();
            string previousDetectorValue = (previousDetector ?? string.Empty).Trim().ToLowerInvariant();
            bool nextNeedsVad = detector == "vad"
                && (recordingMode is "tap_silence" or "open_mic"
                    || (config.ControllerHotkeys.Enabled
                        && string.Equals(
                            (config.ControllerHotkeys.VoiceTriggerMode ?? string.Empty).Trim(),
                            "tap",
                            StringComparison.OrdinalIgnoreCase)));
            bool wasTapVad = previousDetectorValue == "vad"
                && (previousMode is "tap_silence" or "open_mic" || previousControllerTapVoice);
            if (nextNeedsVad && (!wasTapVad || !_vad.IsReady))
            {
                StartVadWarmup(_vad);
            }
        }

        int nextAutoAtTurns = SnapshotBuilder.EffectiveAutoAtTurns(config.Llm);
        if (nextAutoAtTurns != previousAutoAtTurns)
        {
            _bus?.SetCompactionAutoAtTurns(nextAutoAtTurns);
        }

        string? changedInputDevice = DeviceChange(previousInputDevice, config.Audio.InputDevice);
        string? changedOutputDevice = DeviceChange(previousOutputDevice, config.Audio.OutputDevice);
        if ((changedInputDevice is not null || changedOutputDevice is not null) && _orchestrator is not null)
        {
            try
            {
                _orchestrator.ReloadAudioDevices(changedInputDevice, changedOutputDevice);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogError(ex, "Failed to reload audio devices after config patch");
            }
        }

        string normalizedTtsEngine = TtsEngineCatalog.NormalizeKey(config.Tts.Engine);
        bool ttsEngineChanged = !string.Equals(
            normalizedTtsEngine,
            previousTtsEngine,
            StringComparison.Ordinal);
        bool pocketVoiceChanged = !string.Equals(
            config.Tts.PocketVoice ?? string.Empty,
            previousPocketVoice,
            StringComparison.Ordinal);
        bool supertonicVoiceChanged = !string.Equals(
            config.Tts.SupertonicVoice ?? string.Empty,
            previousSupertonicVoice,
            StringComparison.Ordinal);
        bool zonosVoiceChanged = !string.Equals(
            config.Tts.ZonosVoice ?? string.Empty,
            previousZonosVoice,
            StringComparison.Ordinal);
        bool zonosUseGpuChanged = config.Tts.ZonosUseGpu != previousZonosUseGpu;
        bool zonosIdleUnloadChanged = config.Tts.ZonosIdleUnloadMinutes != previousZonosIdleUnloadMinutes;

        if (ttsEngineChanged && _onTtsEngineChanged is not null)
        {
            try
            {
                await _onTtsEngineChanged(config.Tts.Engine, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "TTS engine change callback failed after config patch");
            }
        }

        if ((zonosUseGpuChanged || zonosIdleUnloadChanged) && _onZonosOptionsChanged is not null)
        {
            try
            {
                await _onZonosOptionsChanged(
                        config.Tts.ZonosUseGpu,
                        config.Tts.ZonosIdleUnloadMinutes,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "ZONOS3-Mini options change callback failed after config patch");
            }
        }

        if (_bus is not null
            && (!string.Equals(previousTtsVoice, config.Tts.Voice, StringComparison.Ordinal)
                || ttsEngineChanged
                || pocketVoiceChanged
                || supertonicVoiceChanged
                || zonosVoiceChanged
                || zonosUseGpuChanged))
        {
            bool cpuOnlyActive = TtsEngineCatalog.IsCpuOnly(normalizedTtsEngine);
            string activeVoice = normalizedTtsEngine switch
            {
                TtsEngineCatalog.PocketTts => TtsEngineCatalog.NormalizePocketVoice(config.Tts.PocketVoice),
                TtsEngineCatalog.Supertonic => TtsEngineCatalog.NormalizeSupertonicVoice(config.Tts.SupertonicVoice),
                TtsEngineCatalog.Zonos => TtsEngineCatalog.NormalizeZonosVoice(config.Tts.ZonosVoice),
                _ => config.Tts.Voice,
            };
            string ttsDevice = TtsEngineCatalog.IsZonos(normalizedTtsEngine)
                ? (config.Tts.ZonosUseGpu ? "cuda" : "cpu")
                : cpuOnlyActive
                    ? "cpu"
                    : NormalizeComputeDevice(config.Tts.Device);
            if (ttsDevice.Length == 0)
            {
                ttsDevice = _bus.Snapshot.Engine.TtsDevice;
            }

            _bus.PatchEngine(engine => engine with
            {
                TtsVoice = activeVoice,
                TtsEngine = normalizedTtsEngine,
                TtsDevice = ttsDevice,
            });
        }

        if (!previousTtsMuted && config.Audio.TtsMuted && _orchestrator is not null)
        {
            if (_bus?.Snapshot.State == UiState.Speaking)
            {
                try
                {
                    await _orchestrator.StopSpeakingAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to stop speaking after muting TTS");
                }
            }

            try
            {
                await _orchestrator.ExitConversationAsync("muted").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to exit conversation mode after muting TTS");
            }
        }

        bool llmChanged = !string.Equals(previousProvider, config.Llm.Provider, StringComparison.Ordinal)
            || !string.Equals(previousModel, config.Llm.Model, StringComparison.Ordinal)
            || !string.Equals(previousEffort, config.Llm.Effort, StringComparison.Ordinal)
            || apiBaseUrlChanged;
        if (llmChanged)
        {
            if (_orchestrator is not null)
            {
                try
                {
                    await _orchestrator.ReloadLlmConfigurationAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await RollbackLlmAsync(
                        previousProvider,
                        previousModel,
                        previousEffort,
                        rollbackGeminiSearchGrounding,
                        rollbackApiBaseUrl).ConfigureAwait(false);
                    throw;
                }
                catch (Exception ex)
                {
                    await RollbackLlmAsync(
                        previousProvider,
                        previousModel,
                        previousEffort,
                        rollbackGeminiSearchGrounding,
                        rollbackApiBaseUrl).ConfigureAwait(false);
                    _logger.LogError(ex, "Failed to reload LLM configuration after config patch");
                    string failedProvider = LlmProviderCatalog.NormalizeKey(config.Llm.Provider);
                    string safeMessage = SecretRedactor.Shared.Redact(ex.Message);
                    _bus?.EmitError(new UiErrorInfo
                    {
                        Code = "llm_reload_failed",
                        Title = "Could not switch models",
                        Message = string.IsNullOrWhiteSpace(safeMessage)
                            ? ex.GetType().Name
                            : safeMessage,
                        Hint = LlmProviderCatalog.IsLocalProvider(failedProvider)
                            ? "Start Ollama or LM Studio and check your Local server URL in Settings -> AI & Model, then retry."
                            : LlmProviderCatalog.IsHttpApiProvider(failedProvider)
                                ? $"Check the {failedProvider} API key in Settings -> AI & Model, test the connection, then retry."
                                : "Check the selected provider CLI (agy, claude, codex, or pi) and its login, then retry or reset the session.",
                        Recoverable = true,
                    });
                    throw;
                }
            }
            else
            {
                _bus?.EmitLlmConfig(
                    config.Llm.Model,
                    config.Llm.Effort,
                    null,
                    config.Llm.MaxTurns,
                    config.Llm.Provider);
            }
        }

        bool poe2EnabledChanged = config.Poe2.Enabled != previousPoe2Enabled;
        bool autoStageChanged = config.Poe2.AutoStageCopiedItems != previousAutoStage || poe2EnabledChanged;
        bool pob2PathChanged = !string.Equals(
                config.Poe2.Pob2BuildPath ?? string.Empty,
                previousPob2Path,
                StringComparison.Ordinal)
            || poe2EnabledChanged;
        if (autoStageChanged)
        {
            InvokeCallback(_onAutoStageConfigChanged, "auto-stage config change");
        }

        if (pob2PathChanged && _onPob2PathChanged is not null)
        {
            string? nextPath = ResolvePob2Path(config);
            string profileKey = config.ActiveProfileKey;
            Action<string, string?> callback = _onPob2PathChanged;
            InvokeCallback(() => callback(profileKey, nextPath), "PoB2 path change");
        }

        return result;
    }

    private ConfigPatchResult MergeComputeDeviceRestartKeys(ConfigPatch patch, ConfigPatchResult result)
    {
        bool patchedStt = patch.Stt?.Device is not null;
        bool patchedTts = patch.Tts?.Device is not null;
        var restart = new List<string>(result.RestartRequired);
        bool changed = restart.RemoveAll(static key =>
            string.Equals(key, "tts.engine", StringComparison.Ordinal)
            || string.Equals(key, "tts.pocket_voice", StringComparison.Ordinal)
            || string.Equals(key, "tts.supertonic_voice", StringComparison.Ordinal)
            || string.Equals(key, "tts.supertonic_lang", StringComparison.Ordinal)
            || string.Equals(key, "tts.supertonic_steps", StringComparison.Ordinal)
            || string.Equals(key, "tts.zonos_voice", StringComparison.Ordinal)
            || string.Equals(key, "tts.zonos_use_gpu", StringComparison.Ordinal)
            || string.Equals(key, "tts.zonos_idle_unload_minutes", StringComparison.Ordinal)) > 0;
        if (!patchedStt && !patchedTts)
        {
            return changed ? result with { RestartRequired = restart } : result;
        }

        if (patchedStt)
        {
            string currentStt = NormalizeComputeDevice(result.Config?.Stt?.Device ?? _inner.Config.Stt.Device);
            if (string.Equals(currentStt, _runningSttDevice, StringComparison.Ordinal))
            {
                changed |= restart.RemoveAll(static key => string.Equals(key, "stt.device", StringComparison.Ordinal)) > 0;
            }
            else if (!restart.Contains("stt.device", StringComparer.Ordinal))
            {
                restart.Add("stt.device");
                changed = true;
            }
        }

        if (patchedTts)
        {
            string currentTts = NormalizeComputeDevice(result.Config?.Tts?.Device ?? _inner.Config.Tts.Device);
            string currentEngine = result.Config?.Tts?.Engine ?? _inner.Config.Tts.Engine;
            if (TtsEngineCatalog.IsCpuOnly(currentEngine) || TtsEngineCatalog.IsZonos(currentEngine))
            {
                changed |= restart.RemoveAll(static key =>
                    string.Equals(key, "tts.device", StringComparison.Ordinal)) > 0;
            }
            else if (string.Equals(currentTts, _runningTtsDevice, StringComparison.Ordinal))
            {
                changed |= restart.RemoveAll(static key => string.Equals(key, "tts.device", StringComparison.Ordinal)) > 0;
            }
            else if (!restart.Contains("tts.device", StringComparer.Ordinal))
            {
                restart.Add("tts.device");
                changed = true;
            }
        }

        return changed ? result with { RestartRequired = restart } : result;
    }

    private static ConfigPatchResult StripControllerHotkeyRestartKeys(ConfigPatchResult result)
    {
        if (result.RestartRequired.Count == 0)
        {
            return result;
        }

        bool hasControllerKey = false;
        foreach (string key in result.RestartRequired)
        {
            if (key.StartsWith("controller_hotkeys.", StringComparison.Ordinal))
            {
                hasControllerKey = true;
                break;
            }
        }

        if (!hasControllerKey)
        {
            return result;
        }

        var restart = new List<string>(result.RestartRequired.Count);
        foreach (string key in result.RestartRequired)
        {
            if (!key.StartsWith("controller_hotkeys.", StringComparison.Ordinal))
            {
                restart.Add(key);
            }
        }

        return result with { RestartRequired = restart };
    }

    private static string NormalizeComputeDevice(string? device) =>
        (device ?? string.Empty).Trim().ToLowerInvariant();

    private void InvokeCallback(Action? callback, string label)
    {
        if (callback is null)
        {
            return;
        }

        try
        {
            callback();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Settings {Callback} callback failed after config patch", label);
        }
    }

    private void ApplyThemeLive(string themeKey)
    {
        try
        {
            if (_onThemeChanged is not null)
            {
                _onThemeChanged(themeKey);
                return;
            }

            Application? app = Application.Current;
            if (app?.Dispatcher is not null && !app.Dispatcher.CheckAccess())
            {
                _ = app.Dispatcher.BeginInvoke(() => ThemePaletteService.ApplyTheme(themeKey));
                return;
            }

            ThemePaletteService.ApplyTheme(themeKey);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Failed to apply UI theme '{ThemeKey}' after config patch", themeKey);
        }
    }

    private static string? ResolvePob2Path(AppConfig config)
    {
        if (!config.Poe2.Enabled)
        {
            return null;
        }

        if (!config.Profiles.TryGetValue(config.ActiveProfileKey, out GameProfile? profile)
            || !Poe2ProfileHelper.IsPoe2Profile(profile))
        {
            return null;
        }

        return config.Poe2.Pob2BuildPath;
    }

    private static string? DeviceChange(string? previous, string? next)
    {
        if (string.Equals(previous ?? string.Empty, next ?? string.Empty, StringComparison.Ordinal))
        {
            return null;
        }

        return next ?? string.Empty;
    }

    private void StartVadWarmup(IVoiceActivityDetector vad)
    {
        lock (_warmupGate)
        {
            if (_disposed)
            {
                return;
            }

            _warmupCts ??= new CancellationTokenSource();
            CancellationToken ct = _warmupCts.Token;
            _warmupTasks.RemoveAll(static task => task.IsCompleted);
            Task warmup = Task.Run(async () =>
            {
                bool ok = false;
                string? error = null;
                try
                {
                    ok = await vad.EnsureReadyAsync(null, ct).ConfigureAwait(false);
                    if (!ok && !ct.IsCancellationRequested)
                    {
                        error = "Silero VAD warmup after settings change failed; using RMS volume fallback.";
                        _logger.LogWarning(
                            "Silero VAD warmup after settings change failed; tap mode will use RMS fallback.");
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        error = "Silero VAD warmup after settings change failed; using RMS volume fallback.";
                        _logger.LogWarning(ex, "Silero VAD warmup after settings change failed");
                    }
                }

                if (!ct.IsCancellationRequested)
                {
                    try
                    {
                        _orchestrator?.ReportVadWarmupStatus(ok, ok ? null : error);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        _logger.LogDebug(ex, "Failed to report VAD warmup status to orchestrator");
                    }
                }
            }, CancellationToken.None);
            _warmupTasks.Add(warmup);
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        Task[] pending;
        lock (_warmupGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            cts = _warmupCts;
            _warmupCts = null;
            pending = [.. _warmupTasks];
            _warmupTasks.Clear();
        }

        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            if (pending.Length > 0)
            {
                Task.WhenAll(pending).Wait(WarmupShutdownTimeout);
            }
        }
        catch (Exception ex) when (ex is AggregateException or ObjectDisposedException)
        {
            // Best effort shutdown wait; warmups are cancelled and bounded.
        }
        finally
        {
            cts?.Dispose();
        }
    }

    private async Task RollbackLlmAsync(
        string provider,
        string model,
        string effort,
        bool? geminiSearchGrounding = null,
        string? apiBaseUrl = null)
    {
        try
        {
            await _inner.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch
                {
                    Provider = provider,
                    Model = model,
                    Effort = effort,
                    GeminiSearchGrounding = geminiSearchGrounding,
                    ApiBaseUrl = apiBaseUrl,
                },
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to roll back LLM configuration after reload failure");
        }

        AppConfig restored = _inner.Config;
        _bus?.EmitLlmConfig(
            restored.Llm.Model,
            restored.Llm.Effort,
            null,
            restored.Llm.MaxTurns,
            restored.Llm.Provider);
    }
}
