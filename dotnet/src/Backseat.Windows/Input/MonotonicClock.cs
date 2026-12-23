using System.Diagnostics;
using Backseat.Core.Contracts;

namespace Backseat.Windows.Input;

/// <summary>
/// High-resolution monotonic clock backed by Stopwatch plus wall-clock helpers
/// for hotkey timestamps and elapsed-time measurements.
/// </summary>
public sealed class MonotonicClock : IClock
{
    public static MonotonicClock Instance { get; } = new();

    public double MonotonicSeconds => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;

    public double UnixSeconds => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
