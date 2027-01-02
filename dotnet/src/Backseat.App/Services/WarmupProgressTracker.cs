using Backseat.Core.Contracts;

namespace Backseat.App.Services;

/// <summary>
/// Thread-safe five-step startup warmup tracker that publishes deep-cloned
/// <see cref="WarmupProgress"/> snapshots to the UI event sink outside its lock.
/// </summary>
public sealed class WarmupProgressTracker
{
    private readonly object _lock = new();
    private readonly IUiEventSink? _sink;
    private readonly WarmupStepInfo[] _steps;

    public WarmupProgressTracker(
        IUiEventSink? sink = null,
        string provider = "agy",
        string? ttsEngine = null)
    {
        _sink = sink;
        string sessionLabel = provider == "agy" ? "Warming agy session" : $"Warming {provider} session";
        string sessionDetail = provider switch
        {
            "agy" => "agy subscription session",
            "claude" => "Claude subscription session",
            "codex" => "Codex subscription session",
            "pi" => "pi subscription session",
            "gemini" => "Gemini API session",
            "openai" => "OpenAI API session",
            "openrouter" => "OpenRouter API session",
            "local" => "Local LLM session",
            _ => "AI provider session",
        };
        string ttsLabel = TtsWarmupLabel(ttsEngine);
        string ttsDetail = TtsWarmupDetail(ttsEngine);
        _steps =
        [
            new WarmupStepInfo
            {
                Id = WarmupStepIds.Cuda,
                Label = "Checking CUDA runtime & cuDNN",
                Detail = "CUDA 13 runtime and cuDNN 9",
                State = WarmupStepState.Waiting,
            },
            new WarmupStepInfo
            {
                Id = WarmupStepIds.ClientLog,
                Label = "Watching Client.txt",
                Detail = "Path of Exile 2 zone and character tracking",
                State = WarmupStepState.Waiting,
            },
            new WarmupStepInfo
            {
                Id = WarmupStepIds.Whisper,
                Label = "Loading Whisper STT",
                Detail = "Whisper model cache",
                State = WarmupStepState.Waiting,
            },
            new WarmupStepInfo
            {
                Id = WarmupStepIds.Kokoro,
                Label = ttsLabel,
                Detail = ttsDetail,
                State = WarmupStepState.Waiting,
            },
            new WarmupStepInfo
            {
                Id = WarmupStepIds.Agy,
                Label = sessionLabel,
                Detail = sessionDetail,
                State = WarmupStepState.Waiting,
            },
        ];
    }

    internal static string TtsWarmupLabel(string? engineKey) =>
        $"Loading {TtsDisplayName(engineKey)}";

    internal static string TtsWarmupDetail(string? engineKey) =>
        TtsEngineCatalog.NormalizeKey(engineKey) switch
        {
            TtsEngineCatalog.PocketTts => "Pocket TTS model cache",
            TtsEngineCatalog.Supertonic => "Supertonic 3 CPU cache",
            TtsEngineCatalog.Zonos => "ZONOS3-Mini sidecar cache",
            _ => "Kokoro voice cache",
        };

    internal static string TtsDisplayName(string? engineKey) =>
        TtsEngineCatalog.NormalizeKey(engineKey) switch
        {
            TtsEngineCatalog.PocketTts => TtsEngineCatalog.DisplayName(TtsEngineCatalog.PocketTts),
            TtsEngineCatalog.Supertonic => TtsEngineCatalog.DisplayName(TtsEngineCatalog.Supertonic),
            TtsEngineCatalog.Zonos => TtsEngineCatalog.DisplayName(TtsEngineCatalog.Zonos),
            _ => "Kokoro TTS",
        };

    internal static string TtsDownloadDisplayName(string? engineKey) =>
        TtsEngineCatalog.NormalizeKey(engineKey) switch
        {
            TtsEngineCatalog.PocketTts => "Pocket TTS",
            TtsEngineCatalog.Supertonic => "Supertonic 3",
            TtsEngineCatalog.Zonos => "ZONOS3-Mini",
            _ => "Kokoro TTS",
        };

    public WarmupProgress Current
    {
        get
        {
            lock (_lock)
            {
                return CloneLocked();
            }
        }
    }

    public void SetRunning(string id, string? detail = null)
    {
        WarmupProgress? snapshot = null;
        lock (_lock)
        {
            if (TryFindLocked(id, out int index))
            {
                WarmupStepInfo step = _steps[index];
                _steps[index] = step with
                {
                    State = WarmupStepState.Running,
                    ProgressPercent = null,
                    Detail = detail ?? step.Detail,
                };
                snapshot = CloneLocked();
            }
        }

        Emit(snapshot);
    }

    public void SetProgress(string id, double percent)
    {
        if (!double.IsFinite(percent))
        {
            return;
        }

        WarmupProgress? snapshot = null;
        lock (_lock)
        {
            if (TryFindLocked(id, out int index)
                && _steps[index].State == WarmupStepState.Running)
            {
                double rounded = Math.Round(
                    Math.Clamp(percent, 0.0, 100.0),
                    MidpointRounding.AwayFromZero);
                if (_steps[index].ProgressPercent != rounded)
                {
                    _steps[index] = _steps[index] with { ProgressPercent = rounded };
                    snapshot = CloneLocked();
                }
            }
        }

        Emit(snapshot);
    }

    public void SetDone(string id, string? detail = null) => SetTerminal(id, WarmupStepState.Done, detail);

    public void SetFailed(string id, string? detail = null) => SetTerminal(id, WarmupStepState.Failed, detail);

    public void SetWaiting(string id, string? detail = null) => SetTerminal(id, WarmupStepState.Waiting, detail);

    public void FailRunning(string detail)
    {
        WarmupProgress? snapshot = null;
        lock (_lock)
        {
            for (int i = 0; i < _steps.Length; i++)
            {
                if (_steps[i].State == WarmupStepState.Running)
                {
                    _steps[i] = _steps[i] with
                    {
                        State = WarmupStepState.Failed,
                        Detail = detail,
                        ProgressPercent = null,
                    };
                    snapshot = CloneLocked();
                    break;
                }
            }
        }

        Emit(snapshot);
    }

    private void SetTerminal(string id, WarmupStepState state, string? detail)
    {
        WarmupProgress? snapshot = null;
        lock (_lock)
        {
            if (TryFindLocked(id, out int index))
            {
                WarmupStepInfo step = _steps[index];
                _steps[index] = step with
                {
                    State = state,
                    ProgressPercent = null,
                    Detail = detail ?? step.Detail,
                };
                snapshot = CloneLocked();
            }
        }

        Emit(snapshot);
    }

    private bool TryFindLocked(string? id, out int index)
    {
        if (!string.IsNullOrEmpty(id))
        {
            for (int i = 0; i < _steps.Length; i++)
            {
                if (string.Equals(_steps[i].Id, id, StringComparison.Ordinal))
                {
                    index = i;
                    return true;
                }
            }
        }

        index = -1;
        return false;
    }

    private WarmupProgress CloneLocked()
    {
        var steps = new WarmupStepInfo[_steps.Length];
        for (int i = 0; i < _steps.Length; i++)
        {
            WarmupStepInfo step = _steps[i];
            steps[i] = new WarmupStepInfo
            {
                Id = step.Id,
                Label = step.Label,
                Detail = step.Detail,
                State = step.State,
                ProgressPercent = step.ProgressPercent,
            };
        }

        return new WarmupProgress { Steps = steps };
    }

    private void Emit(WarmupProgress? snapshot)
    {
        if (snapshot is not null)
        {
            _sink?.EmitWarmup(snapshot);
        }
    }
}
