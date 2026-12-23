using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Memory;

/// <summary>
/// Non-blocking single-byte process lock on a lock file.
/// Mirrors Python memory/store.py::OwnerLock.
/// </summary>
public sealed class OwnerLock : IDisposable
{
    private static readonly object InProcessGate = new();
    private static readonly HashSet<string> InProcessHeld = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private readonly ILogger _logger;
    private FileStream? _stream;
    private string? _fullPath;

    public OwnerLock(string path, ILogger? logger = null)
    {
        Path = path;
        _logger = logger ?? NullLogger.Instance;
    }

    public string Path { get; }

    public bool Held { get; private set; }

    public bool Acquire()
    {
        if (Held)
        {
            return true;
        }

        string fullPath = System.IO.Path.GetFullPath(Path);
        lock (InProcessGate)
        {
            if (!InProcessHeld.Add(fullPath))
            {
                return false;
            }
        }

        FileStream? stream = null;
        try
        {
            string? parent = System.IO.Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            stream = new FileStream(
                fullPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.ReadWrite,
                bufferSize: 1,
                FileOptions.None);
            if (stream.Length == 0)
            {
                stream.WriteByte(0);
                stream.Flush();
            }

            if (OperatingSystem.IsMacOS())
            {
                stream.Dispose();
                lock (InProcessGate)
                {
                    InProcessHeld.Remove(fullPath);
                }

                _logger.LogWarning(
                    "Could not acquire owner lock {Path}: file locks are unsupported on this platform",
                    Path);
                return false;
            }

            stream.Seek(0, SeekOrigin.Begin);
            try
            {
                stream.Lock(0, 1);
            }
            catch (IOException)
            {
                stream.Dispose();
                lock (InProcessGate)
                {
                    InProcessHeld.Remove(fullPath);
                }

                return false;
            }

            _stream = stream;
            _fullPath = fullPath;
            Held = true;
            return true;
        }
        catch (Exception ex) when (IsLockAccessException(ex))
        {
            stream?.Dispose();
            lock (InProcessGate)
            {
                InProcessHeld.Remove(fullPath);
            }

            _logger.LogWarning("Could not acquire owner lock {Path}: {Reason}", Path, ex.Message);
            return false;
        }
    }

    public void Release()
    {
        FileStream? stream = _stream;
        string? fullPath = _fullPath;
        _stream = null;
        _fullPath = null;
        Held = false;
        if (stream is null)
        {
            return;
        }

        try
        {
            if (!OperatingSystem.IsMacOS())
            {
                try
                {
                    stream.Unlock(0, 1);
                }
                catch (IOException)
                {
                    // Best-effort unlock; disposing still closes the handle.
                }
            }

            stream.Dispose();
        }
        catch (IOException)
        {
            // Best-effort release.
        }
        finally
        {
            if (fullPath is not null)
            {
                lock (InProcessGate)
                {
                    InProcessHeld.Remove(fullPath);
                }
            }
        }
    }

    public void Dispose() => Release();

    private static bool IsLockAccessException(Exception ex)
    {
        return ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;
    }
}
