using System.Diagnostics;
using Backseat.Core.Contracts;
using Backseat.Windows.Input;
using Xunit;

namespace Backseat.Windows.Tests.Input;

public sealed class MonotonicClockTests
{
    [Fact]
    public void MonotonicSeconds_tracks_stopwatch_timestamp()
    {
        var clock = new MonotonicClock();
        double before = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        double value = clock.MonotonicSeconds;
        double after = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;

        Assert.InRange(value, before, after);
        Assert.True(value >= before);
    }

    [Fact]
    public void UtcNow_and_UnixSeconds_track_system_clock()
    {
        IClock clock = new MonotonicClock();
        DateTimeOffset before = DateTimeOffset.UtcNow;
        DateTimeOffset utc = clock.UtcNow;
        double unix = clock.UnixSeconds;
        DateTimeOffset after = DateTimeOffset.UtcNow;

        Assert.InRange(utc.UtcTicks, before.UtcTicks, after.UtcTicks);
        Assert.InRange(
            unix,
            before.ToUnixTimeMilliseconds() / 1000.0 - 0.01,
            after.ToUnixTimeMilliseconds() / 1000.0 + 0.01);
    }

    [Fact]
    public void Instance_is_shared_and_implements_IClock()
    {
        Assert.Same(MonotonicClock.Instance, MonotonicClock.Instance);
        Assert.IsAssignableFrom<IClock>(MonotonicClock.Instance);
    }

    [Fact]
    public void Win32KeyState_reads_without_throwing()
    {
        var state = new Win32KeyState();
        Assert.IsAssignableFrom<INativeKeyState>(state);

        _ = state.GetAsyncKeyState(0x00);
    }
}
