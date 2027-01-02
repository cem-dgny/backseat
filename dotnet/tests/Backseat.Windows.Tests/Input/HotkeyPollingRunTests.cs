using System.Diagnostics;
using Backseat.Windows.Input;
using Xunit;

namespace Backseat.Windows.Tests.Input;

public sealed class HotkeyPollingRunTests
{
    [Fact]
    public void RequestStop_wakes_a_thread_waiting_for_the_next_poll()
    {
        var run = new HotkeyPollingRun();
        using var waiting = new ManualResetEventSlim(false);
        bool waitResult = false;
        var thread = new Thread(() =>
        {
            waiting.Set();
            waitResult = run.Wait(TimeSpan.FromSeconds(30));
        })
        {
            IsBackground = true,
        };
        run.Thread = thread;

        thread.Start();
        Assert.True(waiting.Wait(TimeSpan.FromSeconds(5)), "worker did not enter Wait");
        Assert.False(thread.Join(100), "worker stopped before RequestStop");

        var stopwatch = Stopwatch.StartNew();
        run.RequestStop();
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)), "worker did not wake after RequestStop");
        stopwatch.Stop();

        Assert.True(waitResult);
        Assert.True(run.IsStopRequested);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5));
        run.Dispose();
    }

    [Fact]
    public void Double_dispose_is_idempotent_and_late_signals_do_not_throw()
    {
        var run = new HotkeyPollingRun();

        run.Dispose();
        Assert.True(run.Wait(TimeSpan.FromSeconds(30)));

        run.Dispose();
        run.RequestStop();
        Assert.True(run.IsStopRequested);
        Assert.True(run.Wait(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void Stop_requested_before_wait_returns_immediately()
    {
        var run = new HotkeyPollingRun();
        try
        {
            run.RequestStop();
            var stopwatch = Stopwatch.StartNew();
            Assert.True(run.Wait(TimeSpan.FromSeconds(30)));
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1));
        }
        finally
        {
            run.Dispose();
        }
    }

    [Fact]
    public void Restart_uses_a_fresh_run_with_an_unsignaled_stop_signal()
    {
        var previous = new HotkeyPollingRun();
        previous.Thread = Thread.CurrentThread;
        previous.RequestStop();
        previous.Dispose();

        var restarted = new HotkeyPollingRun();
        using var waiting = new ManualResetEventSlim(false);
        bool waitResult = true;
        var thread = new Thread(() =>
        {
            waiting.Set();
            waitResult = restarted.Wait(TimeSpan.FromSeconds(30));
        })
        {
            IsBackground = true,
        };
        restarted.Thread = thread;

        try
        {
            thread.Start();
            Assert.True(waiting.Wait(TimeSpan.FromSeconds(5)), "worker did not enter Wait");
            Assert.False(restarted.IsStopRequested);
            Assert.False(thread.Join(100), "restarted run inherited the previous stop signal");

            restarted.RequestStop();
            Assert.True(thread.Join(TimeSpan.FromSeconds(5)), "restarted run did not stop");
            Assert.True(waitResult);
        }
        finally
        {
            restarted.RequestStop();
            restarted.Dispose();
        }
    }
}
