using System.Diagnostics;
using Backseat.App.Services;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class LazySpeechTests
{
    [Fact]
    public async Task LazySpeechToText_dispose_does_not_block_on_factory_and_disposes_created_engine()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim(false);
        var engine = new BlockingSpeechToText();
        CancellationToken observedToken = default;
        var lazy = new AppHost.LazySpeechToText(
            token =>
            {
                observedToken = token;
                started.TrySetResult();
                release.Wait();
                return engine;
            },
            "whisper",
            "cuda");

        Task warmup = Task.Run(() => lazy.Warmup());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Stopwatch stopwatch = Stopwatch.StartNew();
        lazy.Dispose();
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(500), $"Dispose blocked for {stopwatch.ElapsedMilliseconds} ms.");
        Assert.True(observedToken.IsCancellationRequested);
        Assert.Equal(0, engine.DisposeCalls);

        release.Set();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => warmup.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, engine.DisposeCalls);
    }

    private sealed class BlockingSpeechToText : ISpeechToText, IDisposable
    {
        public string ModelName => "whisper";

        public string ConfiguredDevice => "cuda";

        public string ActiveDevice => "cuda";

        public int DisposeCalls { get; private set; }

        public void Warmup()
        {
        }

        public string Transcribe(float[] audio16kMono, string initialPrompt) => string.Empty;

        public void Dispose() => DisposeCalls++;
    }
}
