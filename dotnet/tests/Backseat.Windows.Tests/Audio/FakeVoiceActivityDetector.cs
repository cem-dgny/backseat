using Backseat.Core.Contracts;

namespace Backseat.Windows.Tests.Audio;

internal delegate float? VoiceActivityEvaluateHandler(ReadOnlySpan<short> pcm16k);

internal sealed class FakeVoiceActivityDetector : IVoiceActivityDetector, IDisposable
{
    private readonly object _gate = new();

    public bool IsReady { get; set; } = true;

    public string ActiveEngine => IsReady ? "silero_vad" : "rms";

    public int ResetCalls { get; private set; }

    public int EvaluateCalls { get; private set; }

    public int EnsureReadyCalls { get; private set; }

    public bool Disposed { get; private set; }

    public Exception? ResetError { get; set; }

    public Exception? EvaluateError { get; set; }

    public Exception? EnsureReadyError { get; set; }

    public VoiceActivityEvaluateHandler? EvaluateHandler { get; set; }

    public Queue<float?> Results { get; } = new();

    public float? EvaluateResult { get; set; } = 0.5f;

    public List<short[]> Inputs { get; } = [];

    public float? EvaluateFrame(ReadOnlySpan<short> pcm16k)
    {
        EvaluateCalls++;
        lock (_gate)
        {
            Inputs.Add(pcm16k.ToArray());
        }

        if (EvaluateError is not null)
        {
            throw EvaluateError;
        }

        if (EvaluateHandler is not null)
        {
            return EvaluateHandler(pcm16k);
        }

        float? result;
        lock (_gate)
        {
            result = Results.Count > 0 ? Results.Dequeue() : EvaluateResult;
        }

        return result;
    }

    public void Reset()
    {
        ResetCalls++;
        if (ResetError is not null)
        {
            throw ResetError;
        }
    }

    public Task<bool> EnsureReadyAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        EnsureReadyCalls++;
        if (EnsureReadyError is not null)
        {
            return Task.FromException<bool>(EnsureReadyError);
        }

        return Task.FromResult(IsReady);
    }

    public void Dispose()
    {
        Disposed = true;
    }
}
