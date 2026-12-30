using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;

namespace Backseat.Speech.Zonos;

/// <summary>
/// Explicit, argument-list launch request for one <c>zonos3-server.exe</c>
/// attempt. Arguments are never concatenated into a shell command line.
/// </summary>
public sealed record ZonosServerLaunchRequest(
    string ExecutablePath,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    int Port,
    ZonosComputeMode ComputeMode);

/// <summary>
/// Minimal seam over one spawned sidecar process so the process manager can be
/// tested deterministically without starting real child processes.
/// </summary>
public interface IZonosProcessHandle : IDisposable
{
    int Id { get; }

    bool HasExited { get; }

    string StandardErrorTail { get; }

    /// <summary>Attempts a graceful stop; returns false when no graceful signal is available.</summary>
    bool TryGracefulStop();

    void Kill();

    Task WaitForExitAsync(CancellationToken cancellationToken = default);
}

public interface IZonosProcessLauncher
{
    IZonosProcessHandle Start(ZonosServerLaunchRequest request);
}

/// <summary>
/// Production launcher for <c>zonos3-server.exe</c>. Starts the child with
/// <c>UseShellExecute = false</c>, <c>CreateNoWindow = true</c>, and an explicit
/// <see cref="ProcessStartInfo.ArgumentList"/>. On Windows the child is placed
/// in a Win32 Job Object with <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c> so it
/// can never outlive a crashed or exited Backseat process.
/// </summary>
public sealed class ZonosProcessLauncher : IZonosProcessLauncher
{
    private const int MaxErrorTailChars = 8192;

    private readonly ILogger _logger;

    public ZonosProcessLauncher(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
    }

    public IZonosProcessHandle Start(ZonosServerLaunchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ExecutablePath))
        {
            throw new ArgumentException("Server executable path is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.WorkingDirectory))
        {
            throw new ArgumentException("Server working directory is required.", nameof(request));
        }

        ZonosPathSafety.EnsureNoReparsePointChain(request.WorkingDirectory, "ZONOS3 models directory");
        ZonosPathSafety.EnsureNoReparsePointChain(request.ExecutablePath, "ZONOS3 server binary");

        if (!File.Exists(request.ExecutablePath))
        {
            throw new FileNotFoundException(
                $"ZONOS3-Mini server binary was not found at '{request.ExecutablePath}'. Build it with scripts/build-zonos3-server.ps1.",
                request.ExecutablePath);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = request.ExecutablePath,
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        WindowsJobObject? job = WindowsJobObject.TryCreate(_logger);
        Process? process = null;
        try
        {
            process = new Process
            {
                StartInfo = startInfo,
            };
            if (!process.Start())
            {
                throw new InvalidOperationException(
                    $"Failed to start ZONOS3-Mini server process at '{request.ExecutablePath}'.");
            }

            job?.Assign(process, _logger);
            var handle = new ZonosProcessHandle(process, job, _logger);
            process = null;
            job = null;
            handle.BeginReading();
            _logger.LogInformation(
                "Started ZONOS3-Mini sidecar pid {ProcessId} on loopback port {Port} (mode {Mode}).",
                handle.Id,
                request.Port,
                request.ComputeMode);
            return handle;
        }
        catch
        {
            process?.Dispose();
            job?.Dispose();
            throw;
        }
    }

    private sealed class ZonosProcessHandle : IZonosProcessHandle
    {
        private readonly Process _process;
        private readonly ILogger _logger;
        private readonly object _errorLock = new();
        private readonly StringBuilder _standardError = new();
        private WindowsJobObject? _job;
        private int _disposed;

        public ZonosProcessHandle(Process process, WindowsJobObject? job, ILogger logger)
        {
            _process = process;
            _job = job;
            _logger = logger;
        }

        public int Id
        {
            get
            {
                try
                {
                    return _process.Id;
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                {
                    return 0;
                }
            }
        }

        public bool HasExited
        {
            get
            {
                try
                {
                    return _process.HasExited;
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Win32Exception)
                {
                    return true;
                }
            }
        }

        public string StandardErrorTail
        {
            get
            {
                lock (_errorLock)
                {
                    return _standardError.ToString();
                }
            }
        }

        public void BeginReading()
        {
            try
            {
                _process.OutputDataReceived += static (_, _) => { };
                _process.ErrorDataReceived += OnErrorDataReceived;
                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Win32Exception)
            {
                _logger.LogDebug(ex, "Could not attach ZONOS3-Mini sidecar output readers.");
            }
        }

        public bool TryGracefulStop()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            try
            {
                return _process.CloseMainWindow();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Win32Exception)
            {
                return false;
            }
        }

        public void Kill()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Win32Exception or NotSupportedException)
            {
                _logger.LogDebug(ex, "ZONOS3-Mini sidecar kill request did not complete cleanly.");
            }
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken = default)
        {
            if (HasExited)
            {
                return Task.CompletedTask;
            }

            return _process.WaitForExitAsync(cancellationToken);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                if (!HasExited)
                {
                    try
                    {
                        _process.Kill(entireProcessTree: true);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Win32Exception or NotSupportedException)
                    {
                    }

                    try
                    {
                        _process.WaitForExit(2000);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Win32Exception)
                    {
                    }
                }
            }
            finally
            {
                WindowsJobObject? job = Interlocked.Exchange(ref _job, null);
                job?.Dispose();
                try
                {
                    _process.CancelErrorRead();
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or NotSupportedException)
                {
                }

                try
                {
                    _process.CancelOutputRead();
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or NotSupportedException)
                {
                }

                _process.Dispose();
            }
        }

        private void OnErrorDataReceived(object sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Data))
            {
                return;
            }

            lock (_errorLock)
            {
                if (_standardError.Length > 0)
                {
                    _standardError.Append('\n');
                }

                _standardError.Append(e.Data);
                if (_standardError.Length > MaxErrorTailChars)
                {
                    _standardError.Remove(0, _standardError.Length - MaxErrorTailChars);
                }
            }
        }
    }

    private sealed class WindowsJobObject : IDisposable
    {
        private const uint JobObjectExtendedLimitInformationClass = 9;
        private const uint JobObjectLimitKillOnJobClose = 0x00002000;

        private readonly SafeJobHandle _handle;
        private int _disposed;

        private WindowsJobObject(SafeJobHandle handle)
        {
            _handle = handle;
        }

        public static WindowsJobObject? TryCreate(ILogger logger)
        {
            if (!OperatingSystem.IsWindows())
            {
                return null;
            }

            IntPtr rawHandle = CreateJobObjectW(IntPtr.Zero, null);
            if (rawHandle == IntPtr.Zero)
            {
                logger.LogWarning(
                    "Could not create a Win32 Job Object for the ZONOS3-Mini sidecar (error {Error}).",
                    Marshal.GetLastWin32Error());
                return null;
            }

            var handle = new SafeJobHandle(rawHandle);
            var info = new JobObjectExtendedLimitInformation
            {
                BasicLimitInformation = new JobObjectBasicLimitInformation
                {
                    LimitFlags = JobObjectLimitKillOnJobClose,
                },
            };
            uint size = (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>();
            if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformationClass, ref info, size))
            {
                logger.LogWarning(
                    "Could not configure kill-on-close for the ZONOS3-Mini sidecar Job Object (error {Error}).",
                    Marshal.GetLastWin32Error());
                handle.Dispose();
                return null;
            }

            return new WindowsJobObject(handle);
        }

        public void Assign(Process process, ILogger logger)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            try
            {
                if (!AssignProcessToJobObject(_handle, process.Handle))
                {
                    logger.LogWarning(
                        "Could not attach ZONOS3-Mini sidecar pid {ProcessId} to its Job Object (error {Error}).",
                        process.Id,
                        Marshal.GetLastWin32Error());
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ObjectDisposedException)
            {
                logger.LogWarning(ex, "Could not attach ZONOS3-Mini sidecar to its Job Object.");
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _handle.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectBasicLimitInformation
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectExtendedLimitInformation
        {
            public JobObjectBasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        private sealed class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public SafeJobHandle(IntPtr handle)
                : base(ownsHandle: true)
            {
                SetHandle(handle);
            }

            protected override bool ReleaseHandle() => CloseHandle(handle);
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(
            SafeJobHandle hJob,
            uint jobObjectInfoClass,
            ref JobObjectExtendedLimitInformation lpJobObjectInfo,
            uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(SafeJobHandle hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
