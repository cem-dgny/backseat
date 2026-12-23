using Backseat.Core.Contracts;
using Backseat.Windows.Input;

namespace Backseat.Windows.Tests.Input;

internal sealed class FakeNativeKeyState : INativeKeyState
{
    private readonly object _gate = new();
    private readonly Dictionary<int, short> _values = new();

    public void Set(params int[] virtualKeys)
    {
        lock (_gate)
        {
            foreach (int vk in virtualKeys)
            {
                _values[vk] = unchecked((short)0x8000);
            }
        }
    }

    public void SetRaw(int virtualKey, short rawValue)
    {
        lock (_gate)
        {
            _values[virtualKey] = rawValue;
        }
    }

    public void Clear(params int[] virtualKeys)
    {
        lock (_gate)
        {
            foreach (int vk in virtualKeys)
            {
                _values.Remove(vk);
            }
        }
    }

    public short GetAsyncKeyState(int virtualKey)
    {
        lock (_gate)
        {
            return _values.TryGetValue(virtualKey, out short value) ? value : (short)0;
        }
    }
}

internal sealed class FakeClock : IClock
{
    public double MonotonicSeconds { get; set; }

    public double UnixSeconds { get; set; }

    public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
}
