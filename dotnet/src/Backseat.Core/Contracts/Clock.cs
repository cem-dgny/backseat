using System.Diagnostics;

namespace Backseat.Core.Contracts;

public sealed class SystemClock : IClock
{
    public double MonotonicSeconds => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;

    public double UnixSeconds => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
