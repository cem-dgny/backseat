using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace Backseat.Core.Tests.Audio;

internal sealed class FakeAudioPlayer : IAudioPlayer
{
    public List<SpeechPcm> Enqueued { get; } = [];

    public Exception? EnqueueError { get; set; }

    public void Start()
    {
    }

    public void Enqueue(SpeechPcm pcm)
    {
        if (EnqueueError is not null)
        {
            throw EnqueueError;
        }

        Enqueued.Add(pcm);
    }

    public void Cancel()
    {
    }

    public Task<bool> WaitUntilDoneAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
        Task.FromResult(true);

    public void Close()
    {
    }

    public void Dispose()
    {
    }
}

internal sealed class ListLogger : ILogger
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Entries.Add((logLevel, formatter(state, exception)));
    }
}
