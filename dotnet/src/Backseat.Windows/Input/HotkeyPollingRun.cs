using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Backseat.Windows.Tests")]

namespace Backseat.Windows.Input;

/// <summary>
/// Stop signal and thread handle for one background hotkey polling loop.
/// </summary>
internal sealed class HotkeyPollingRun : IDisposable
{
    private readonly ManualResetEventSlim _stop = new(false);
    private int _stopped;
    private int _disposed;

    public Thread Thread { get; set; } = null!;

    public bool IsStopRequested => Volatile.Read(ref _stopped) != 0;

    public void RequestStop()
    {
        Volatile.Write(ref _stopped, 1);
        try
        {
            _stop.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public bool Wait(TimeSpan interval)
    {
        if (IsStopRequested)
        {
            return true;
        }

        try
        {
            return _stop.Wait(interval);
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _stop.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
