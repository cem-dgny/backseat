namespace Backseat.Windows.Audio;

public interface IAudioTestService : IDisposable
{
    /// <summary>
    /// Starts live microphone RMS monitoring for the given device name (empty/null = Windows default).
    /// onLevel receives clamped raw RMS in 0..1. onError receives a human-readable error and stops the test.
    /// Never throws for device/open failures.
    /// </summary>
    void StartMicTest(string? inputDeviceName, Action<float> onLevel, Action<string> onError);

    /// <summary>
    /// Same as the 3-argument overload, and additionally reports the latest Silero
    /// VAD speech probability (0..1) per 480-sample block once the detector is
    /// ready, or null when no complete 512-sample window exists yet. Implementations
    /// that do not support VAD keep this default forwarding implementation.
    /// </summary>
    void StartMicTest(
        string? inputDeviceName,
        Action<float> onLevel,
        Action<string> onError,
        Action<float?>? onSpeechProbability) =>
        StartMicTest(inputDeviceName, onLevel, onError);

    void StopMicTest();

    /// <summary>Plays the confirmation chime on the given output device name at the given 0..1 volume.</summary>
    Task PlayTestChimeAsync(string? outputDeviceName, double volume, CancellationToken ct = default);
}
