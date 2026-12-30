using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Speech.Zonos;

/// <summary>
/// Internal endpoint seam so the TTS client can be tested with deterministic
/// process state, including non-loopback refusal and transient crash recovery.
/// </summary>
internal interface IZonosServerEndpointProvider
{
    string ConfiguredDevice { get; }

    string ActiveDevice { get; }

    Task<Uri> EnsureStartedAsync(CancellationToken cancellationToken = default);

    IDisposable BeginRequest();

    void MarkUnhealthy();
}

/// <summary>
/// Manages the local <c>zonos3-server.exe</c> sidecar lifecycle. It binds
/// strictly to <c>127.0.0.1</c> on an ephemeral loopback port, launches with
/// explicit arguments (CPU only by default, opt-in CUDA with automatic CPU
/// fallback), polls <c>/health</c> until HTTP 200, tracks activity with
/// <see cref="IClock"/> for idle auto-unload, and serializes concurrent starts
/// through a <see cref="SemaphoreSlim"/>.
/// </summary>
public sealed class ZonosServerProcessManager : IZonosServerEndpointProvider, IDisposable, IAsyncDisposable
{
    internal const string LoopbackHost = "127.0.0.1";
    internal const string HealthPath = "/health";
    internal const string VersionedHealthPath = "/v2/health";
    internal const int MaxPortBindAttempts = 3;
    private const double MinimumIdleUnloadSeconds = 1.0;
    private const double HealthPollIntervalSeconds = 0.1;
    private static readonly TimeSpan HealthProbeTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan KillWaitTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DisposeGateTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MonitorShutdownTimeout = TimeSpan.FromSeconds(2);

    private readonly ZonosServerOptions _options;
    private readonly IZonosProcessLauncher _launcher;
    private readonly ILogger _logger;
    private readonly IClock _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly Func<int> _portAllocator;
    private readonly TimeSpan _stopGracePeriod;
    private readonly HttpClient _healthClient;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _idleWake = new(0, int.MaxValue);
    private readonly CancellationTokenSource _monitorCts = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _stateLock = new();
    private IZonosProcessHandle? _process;
    private Uri? _baseAddress;
    private int _port;
    private ZonosComputeMode _computeMode;
    private TimeSpan _idleUnloadTimeout;
    private string _activeDevice;
    private bool _unhealthy;
    private bool _didFallbackToCpu;
    private double _lastActivitySeconds;
    private int _activeRequests;
    private Task? _idleMonitorTask;
    private CancellationTokenSource? _idleWaitCts;
    private int _disposed;
    private int _activeOperations;
    private int _resourcesDisposed;
    private int _idleWaitCount;

    public ZonosServerProcessManager(
        ZonosServerOptions? options = null,
        IZonosProcessLauncher? launcher = null,
        ILogger? logger = null,
        IClock? clock = null,
        HttpMessageHandler? healthHandler = null,
        Func<int>? portAllocator = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        TimeSpan? stopGracePeriod = null)
    {
        _options = options ?? new ZonosServerOptions();
        _launcher = launcher ?? new ZonosProcessLauncher(logger);
        _logger = logger ?? NullLogger.Instance;
        _clock = clock ?? new SystemClock();
        _portAllocator = portAllocator ?? AllocateEphemeralLoopbackPort;
        _delayAsync = delayAsync ?? (static (delay, token) => Task.Delay(delay, token));
        _stopGracePeriod = stopGracePeriod ?? TimeSpan.FromSeconds(2);
        if (_stopGracePeriod < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(stopGracePeriod), _stopGracePeriod, "Stop grace period must be non-negative.");
        }

        _computeMode = _options.ComputeMode;
        _idleUnloadTimeout = _options.IdleUnloadTimeout;
        _activeDevice = _computeMode == ZonosComputeMode.CpuOnly ? "cpu" : "cuda";
        _healthClient = CreateHealthClient(healthHandler);
    }

    public string ConfiguredDevice
    {
        get
        {
            lock (_stateLock)
            {
                return _computeMode == ZonosComputeMode.CudaWithCpuFallback ? "cuda" : "cpu";
            }
        }
    }

    public TimeSpan IdleUnloadTimeout
    {
        get
        {
            lock (_stateLock)
            {
                return _idleUnloadTimeout;
            }
        }
    }

    public string ActiveDevice
    {
        get
        {
            lock (_stateLock)
            {
                return _activeDevice;
            }
        }
    }

    public bool DidFallbackToCpu
    {
        get
        {
            lock (_stateLock)
            {
                return _didFallbackToCpu;
            }
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_stateLock)
            {
                return IsRunningLocked();
            }
        }
    }

    public Uri? BaseAddress
    {
        get
        {
            lock (_stateLock)
            {
                return IsRunningLocked() ? _baseAddress : null;
            }
        }
    }

    public int? ActivePort
    {
        get
        {
            lock (_stateLock)
            {
                return IsRunningLocked() ? _port : null;
            }
        }
    }

    public static IReadOnlyList<string> BuildLaunchArguments(
        ZonosServerOptions options,
        int port,
        ZonosComputeMode launchMode)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (port is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "Loopback port must be between 1 and 65535.");
        }

        if (!Enum.IsDefined(launchMode))
        {
            throw new ArgumentOutOfRangeException(nameof(launchMode), launchMode, "Unknown ZONOS3 compute mode.");
        }

        string ggufDirectory = Path.Combine(options.ModelsDirectory, "gguf");
        bool useCuda = launchMode == ZonosComputeMode.CudaWithCpuFallback;
        return
        [
            Path.Combine(ggufDirectory, ZonosModelManifest.BackboneFileName),
            "--zac",
            Path.Combine(ggufDirectory, ZonosModelManifest.DecoderFileName),
            "--steer",
            Path.Combine(ggufDirectory, ZonosModelManifest.SteerFileName),
            "--tts-default-voices-dir",
            Path.Combine(options.ModelsDirectory, "voices"),
            "--host",
            LoopbackHost,
            "--port",
            port.ToString(CultureInfo.InvariantCulture),
            useCuda ? "--gpu" : "--cpu",
        ];
    }

    public async Task<Uri> EnsureStartedAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _activeOperations);
        try
        {
            ThrowIfDisposed();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
            CancellationToken token = linked.Token;
            await _lifecycleGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                ThrowIfDisposed();
                token.ThrowIfCancellationRequested();

                IZonosProcessHandle? existing;
                bool unhealthy;
                lock (_stateLock)
                {
                    existing = _process;
                    unhealthy = _unhealthy;
                }

                if (existing is not null && !unhealthy && !SafeHasExited(existing))
                {
                    Touch();
                    Uri? current;
                    lock (_stateLock)
                    {
                        current = _baseAddress;
                    }

                    if (current is not null)
                    {
                        return current;
                    }
                }

                if (existing is not null)
                {
                    await StopProcessLockedAsync(graceful: !unhealthy && !SafeHasExited(existing))
                        .ConfigureAwait(false);
                }

                Uri started;
                try
                {
                    started = await StartProcessLockedAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (Volatile.Read(ref _disposed) != 0)
                {
                    throw new ObjectDisposedException(nameof(ZonosServerProcessManager));
                }

                if (Volatile.Read(ref _disposed) != 0)
                {
                    await StopProcessLockedAsync(graceful: true).ConfigureAwait(false);
                    throw new ObjectDisposedException(nameof(ZonosServerProcessManager));
                }

                return started;
            }
            finally
            {
                _lifecycleGate.Release();
            }
        }
        finally
        {
            ExitOperation();
        }
    }

    public IDisposable BeginRequest()
    {
        RecordActivity(1);
        return new RequestLease(this);
    }

    public void Touch() => RecordActivity(0);

    public void MarkUnhealthy()
    {
        lock (_stateLock)
        {
            _unhealthy = true;
        }

        _logger.LogWarning("Marked ZONOS3-Mini sidecar unhealthy; it will be restarted on the next request.");
    }

    /// <summary>
    /// Updates the compute mode and idle unload timeout live. If the compute
    /// mode changes while the sidecar is running, the sidecar is cleanly
    /// stopped so the next synthesis launches with the new backend flag.
    /// </summary>
    public async Task ReconfigureAsync(
        ZonosComputeMode computeMode,
        TimeSpan idleUnloadTimeout,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(computeMode))
        {
            throw new ArgumentOutOfRangeException(nameof(computeMode), computeMode, "Unknown ZONOS3 compute mode.");
        }

        if (idleUnloadTimeout != Timeout.InfiniteTimeSpan && idleUnloadTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(idleUnloadTimeout),
                idleUnloadTimeout,
                "Idle unload timeout must be non-negative or Timeout.InfiniteTimeSpan.");
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        bool needsRestart;
        CancellationTokenSource? idleWait;
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            lock (_stateLock)
            {
                needsRestart = _computeMode != computeMode;
                _computeMode = computeMode;
                _idleUnloadTimeout = idleUnloadTimeout;
                idleWait = _idleWaitCts;
                if (needsRestart)
                {
                    _activeDevice = computeMode == ZonosComputeMode.CpuOnly ? "cpu" : "cuda";
                    _didFallbackToCpu = false;
                }
            }

            if (needsRestart)
            {
                await StopProcessLockedAsync(graceful: true).ConfigureAwait(false);
                _logger.LogInformation(
                    "Reconfigured ZONOS3-Mini sidecar compute mode to {Mode} (idle unload {Timeout}).",
                    computeMode,
                    idleUnloadTimeout);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }

        CancelQuietly(idleWait);
        SignalIdleWake();
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopProcessLockedAsync(graceful: true).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public void Dispose()
    {
        DisposeAsyncCore().AsTask().GetAwaiter().GetResult();
    }

    public ValueTask DisposeAsync() => DisposeAsyncCore();

    internal static int AllocateEphemeralLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    internal int IdleMonitorWaitCount => Volatile.Read(ref _idleWaitCount);

    private async Task<Uri> StartProcessLockedAsync(CancellationToken token)
    {
        ZonosPathSafety.EnsureNoReparsePointChain(_options.ModelsDirectory, "ZONOS3 models directory");
        ZonosPathSafety.EnsureNoReparsePointChain(_options.ServerExecutablePath, "ZONOS3 server binary");
        if (!ZonosPathSafety.IsUsableFile(_options.ServerExecutablePath, out _))
        {
            throw new FileNotFoundException(
                $"ZONOS3-Mini server binary was not found at '{_options.ServerExecutablePath}'. Build it with scripts/build-zonos3-server.ps1.",
                _options.ServerExecutablePath);
        }

        ZonosComputeMode configuredMode;
        lock (_stateLock)
        {
            configuredMode = _computeMode;
        }

        bool tryCuda = configuredMode == ZonosComputeMode.CudaWithCpuFallback;
        Exception? cudaError = null;
        if (tryCuda)
        {
            try
            {
                Uri uri = await TryStartAttemptLockedAsync(ZonosComputeMode.CudaWithCpuFallback, token)
                    .ConfigureAwait(false);
                lock (_stateLock)
                {
                    _activeDevice = "cuda";
                    _didFallbackToCpu = false;
                }

                return uri;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                cudaError = ex;
                _logger.LogWarning(
                    ex,
                    "ZONOS3-Mini CUDA sidecar startup failed; falling back to CPU.");
            }
        }

        try
        {
            Uri uri = await TryStartAttemptLockedAsync(ZonosComputeMode.CpuOnly, token)
                .ConfigureAwait(false);
            lock (_stateLock)
            {
                _activeDevice = "cpu";
                _didFallbackToCpu = tryCuda;
            }

            return uri;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (cudaError is not null)
        {
            throw new InvalidOperationException(
                $"ZONOS3-Mini sidecar failed to start with CUDA ({cudaError.Message}) and also failed on CPU ({ex.Message}).",
                ex);
        }
    }

    private async Task<Uri> TryStartAttemptLockedAsync(
        ZonosComputeMode launchMode,
        CancellationToken token)
    {
        Exception? lastImmediateExit = null;
        for (int attempt = 1; attempt <= MaxPortBindAttempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return await TryStartAttemptOnceLockedAsync(launchMode, token).ConfigureAwait(false);
            }
            catch (ZonosImmediateExitException ex)
            {
                lastImmediateExit = ex;
                if (attempt >= MaxPortBindAttempts)
                {
                    throw new InvalidOperationException(ex.Message, ex);
                }

                _logger.LogWarning(
                    ex,
                    "ZONOS3-Mini sidecar exited immediately on loopback port {Port}; retrying with a new ephemeral port (attempt {NextAttempt} of {MaxAttempts}).",
                    ex.Port,
                    attempt + 1,
                    MaxPortBindAttempts);
            }
        }

        throw new InvalidOperationException(
            lastImmediateExit?.Message ?? "ZONOS3-Mini sidecar could not start.",
            lastImmediateExit);
    }

    private async Task<Uri> TryStartAttemptOnceLockedAsync(
        ZonosComputeMode launchMode,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int port = _portAllocator();
        if (port is <= 0 or > 65535)
        {
            throw new InvalidOperationException($"Invalid loopback port {port} allocated for the ZONOS3-Mini sidecar.");
        }

        IReadOnlyList<string> arguments = BuildLaunchArguments(_options, port, launchMode);
        var request = new ZonosServerLaunchRequest(
            _options.ServerExecutablePath,
            arguments,
            _options.ModelsDirectory,
            port,
            launchMode);
        Uri baseAddress = CreateLoopbackBaseAddress(port);
        IZonosProcessHandle? handle = null;
        try
        {
            handle = _launcher.Start(request);
            if (handle is null)
            {
                throw new InvalidOperationException("ZONOS3-Mini process launcher returned no process handle.");
            }

            bool healthy = await WaitForHealthAsync(handle, port, token).ConfigureAwait(false);
            if (!healthy)
            {
                string detail = SafeErrorTail(handle);
                if (SafeHasExited(handle))
                {
                    throw new ZonosImmediateExitException(
                        port,
                        string.IsNullOrEmpty(detail)
                            ? $"ZONOS3-Mini sidecar exited immediately on {baseAddress} before becoming healthy."
                            : $"ZONOS3-Mini sidecar exited immediately on {baseAddress} before becoming healthy. {detail}");
                }

                throw new InvalidOperationException(
                    string.IsNullOrEmpty(detail)
                        ? $"ZONOS3-Mini sidecar did not become healthy on {baseAddress} within {_options.StartupTimeout.TotalSeconds:0.#} seconds."
                        : $"ZONOS3-Mini sidecar did not become healthy on {baseAddress} within {_options.StartupTimeout.TotalSeconds:0.#} seconds. {detail}");
            }

            lock (_stateLock)
            {
                _process = handle;
                _port = port;
                _baseAddress = baseAddress;
                _unhealthy = false;
                _lastActivitySeconds = _clock.MonotonicSeconds;
                EnsureIdleMonitorStartedLocked();
            }

            handle = null;
            SignalIdleWake();
            _logger.LogInformation(
                "ZONOS3-Mini sidecar ready at {BaseAddress} (mode {Mode}).",
                baseAddress,
                launchMode);
            return baseAddress;
        }
        catch (OperationCanceledException)
        {
            if (handle is not null)
            {
                await StopHandleAsync(handle, graceful: false).ConfigureAwait(false);
            }

            throw;
        }
        catch
        {
            if (handle is not null)
            {
                await StopHandleAsync(handle, graceful: false).ConfigureAwait(false);
            }

            throw;
        }
    }

    private async Task<bool> WaitForHealthAsync(
        IZonosProcessHandle handle,
        int port,
        CancellationToken token)
    {
        double deadline = _clock.MonotonicSeconds + _options.StartupTimeout.TotalSeconds;
        Uri primaryHealth = new Uri($"http://{LoopbackHost}:{port.ToString(CultureInfo.InvariantCulture)}{HealthPath}");
        Uri versionedHealth = new Uri($"http://{LoopbackHost}:{port.ToString(CultureInfo.InvariantCulture)}{VersionedHealthPath}");
        bool useVersionedRoute = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (SafeHasExited(handle))
            {
                return false;
            }

            HealthProbeResult result = await ProbeHealthAsync(
                    useVersionedRoute ? versionedHealth : primaryHealth,
                    token)
                .ConfigureAwait(false);
            if (result == HealthProbeResult.Healthy)
            {
                return true;
            }

            if (result == HealthProbeResult.NotFound && !useVersionedRoute)
            {
                useVersionedRoute = true;
                continue;
            }

            if (SafeHasExited(handle))
            {
                return false;
            }

            double remaining = deadline - _clock.MonotonicSeconds;
            if (remaining <= 0.001)
            {
                return false;
            }

            double waitSeconds = Math.Min(HealthPollIntervalSeconds, remaining);
            TimeSpan delay = TimeSpan.FromSeconds(Math.Max(0.001, waitSeconds));
            if (delay <= TimeSpan.Zero)
            {
                return false;
            }

            await _delayAsync(delay, token).ConfigureAwait(false);
        }
    }

    private async Task<HealthProbeResult> ProbeHealthAsync(Uri uri, CancellationToken token)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(HealthProbeTimeout);
        try
        {
            using HttpResponseMessage response = await _healthClient
                .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return HealthProbeResult.Healthy;
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return HealthProbeResult.NotFound;
            }

            return HealthProbeResult.Unhealthy;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return HealthProbeResult.Unhealthy;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or ObjectDisposedException)
        {
            return HealthProbeResult.Unhealthy;
        }
    }

    private async Task StopIfIdleAsync(CancellationToken ct)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            bool shouldStop = false;
            lock (_stateLock)
            {
                TimeSpan idleTimeout = GetEffectiveIdleUnloadTimeout();
                if (!_unhealthy
                    && _process is not null
                    && _activeRequests == 0
                    && idleTimeout != Timeout.InfiniteTimeSpan)
                {
                    double elapsed = _clock.MonotonicSeconds - _lastActivitySeconds;
                    shouldStop = elapsed >= idleTimeout.TotalSeconds;
                }
            }

            if (!shouldStop)
            {
                return;
            }

            await StopProcessLockedAsync(graceful: true).ConfigureAwait(false);
            _logger.LogInformation(
                "Unloaded idle ZONOS3-Mini sidecar after {Timeout} of inactivity.",
                GetEffectiveIdleUnloadTimeout());
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StopProcessLockedAsync(bool graceful)
    {
        IZonosProcessHandle? handle;
        lock (_stateLock)
        {
            handle = _process;
            _process = null;
            _baseAddress = null;
            _port = 0;
            _unhealthy = false;
        }

        if (handle is not null)
        {
            await StopHandleAsync(handle, graceful).ConfigureAwait(false);
        }
    }

    private async Task StopHandleAsync(IZonosProcessHandle handle, bool graceful)
    {
        try
        {
            bool exited = SafeHasExited(handle);
            if (!exited && graceful)
            {
                bool signaled = false;
                try
                {
                    signaled = handle.TryGracefulStop();
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Win32Exception)
                {
                }

                if (signaled)
                {
                    try
                    {
                        await handle.WaitForExitAsync(CancellationToken.None)
                            .WaitAsync(_stopGracePeriod)
                            .ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                    {
                    }
                }
            }

            if (!SafeHasExited(handle))
            {
                try
                {
                    handle.Kill();
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Win32Exception or NotSupportedException)
                {
                    _logger.LogDebug(ex, "ZONOS3-Mini sidecar kill did not complete cleanly.");
                }

                try
                {
                    await handle.WaitForExitAsync(CancellationToken.None)
                        .WaitAsync(KillWaitTimeout)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or InvalidOperationException or ObjectDisposedException)
                {
                }
            }
        }
        finally
        {
            try
            {
                handle.Dispose();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
            }
        }
    }

    private async Task RunIdleMonitorAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!IsRunning)
                {
                    await WaitForIdleWakeAsync(ct).ConfigureAwait(false);
                    continue;
                }

                TimeSpan remaining = GetIdleRemaining();
                if (remaining == Timeout.InfiniteTimeSpan)
                {
                    await WaitForIdleWakeAsync(ct).ConfigureAwait(false);
                    continue;
                }

                if (remaining <= TimeSpan.Zero)
                {
                    await StopIfIdleAsync(ct).ConfigureAwait(false);
                    continue;
                }

                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                lock (_stateLock)
                {
                    _idleWaitCts = waitCts;
                }

                try
                {
                    await _delayAsync(remaining, waitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                }
                finally
                {
                    lock (_stateLock)
                    {
                        if (ReferenceEquals(_idleWaitCts, waitCts))
                        {
                            _idleWaitCts = null;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ZONOS3-Mini idle unload monitor stopped unexpectedly.");
        }
    }

    private TimeSpan GetIdleRemaining()
    {
        TimeSpan idleTimeout = GetEffectiveIdleUnloadTimeout();
        if (idleTimeout == Timeout.InfiniteTimeSpan)
        {
            return Timeout.InfiniteTimeSpan;
        }

        lock (_stateLock)
        {
            if (_activeRequests > 0)
            {
                return Timeout.InfiniteTimeSpan;
            }

            double elapsed = _clock.MonotonicSeconds - _lastActivitySeconds;
            double remaining = idleTimeout.TotalSeconds - elapsed;
            if (remaining <= 0.001)
            {
                return TimeSpan.Zero;
            }

            return TimeSpan.FromSeconds(remaining);
        }
    }

    private void RecordActivity(int activeDelta)
    {
        CancellationTokenSource? wait;
        lock (_stateLock)
        {
            if (activeDelta != 0)
            {
                _activeRequests = Math.Max(0, _activeRequests + activeDelta);
            }

            _lastActivitySeconds = _clock.MonotonicSeconds;
            wait = _idleWaitCts;
        }

        CancelQuietly(wait);
        SignalIdleWake();
    }

    private void EnsureIdleMonitorStartedLocked()
    {
        if (_idleMonitorTask is null && Volatile.Read(ref _disposed) == 0)
        {
            CancellationToken monitorToken = _monitorCts.Token;
            _idleMonitorTask = Task.Run(() => RunIdleMonitorAsync(monitorToken));
        }
    }

    private async Task WaitForIdleWakeAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _idleWaitCount);
        await _idleWake.WaitAsync(ct).ConfigureAwait(false);
    }

    private TimeSpan GetEffectiveIdleUnloadTimeout()
    {
        TimeSpan configured;
        lock (_stateLock)
        {
            configured = _idleUnloadTimeout;
        }

        if (configured == Timeout.InfiniteTimeSpan)
        {
            return Timeout.InfiniteTimeSpan;
        }

        return TimeSpan.FromSeconds(Math.Max(MinimumIdleUnloadSeconds, configured.TotalSeconds));
    }

    private void SignalIdleWake()
    {
        try
        {
            if (_idleWake.CurrentCount == 0)
            {
                _idleWake.Release();
            }
        }
        catch (SemaphoreFullException)
        {
        }
    }

    private static void CancelQuietly(CancellationTokenSource? source)
    {
        if (source is null)
        {
            return;
        }

        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async ValueTask DisposeAsyncCore()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _monitorCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            _disposeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        CancellationTokenSource? wait;
        lock (_stateLock)
        {
            wait = _idleWaitCts;
        }

        CancelQuietly(wait);
        SignalIdleWake();

        bool acquired = false;
        try
        {
            try
            {
                acquired = await _lifecycleGate.WaitAsync(DisposeGateTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                acquired = false;
            }

            if (acquired)
            {
                await StopProcessLockedAsync(graceful: true).ConfigureAwait(false);
            }
            else
            {
                IZonosProcessHandle? handle;
                lock (_stateLock)
                {
                    handle = _process;
                    _process = null;
                    _baseAddress = null;
                    _port = 0;
                    _unhealthy = false;
                }

                if (handle is not null)
                {
                    try
                    {
                        handle.Kill();
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Win32Exception or NotSupportedException)
                    {
                    }

                    try
                    {
                        handle.Dispose();
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                    {
                    }
                }
            }
        }
        finally
        {
            if (acquired)
            {
                _lifecycleGate.Release();
            }
        }

        Task? monitor;
        lock (_stateLock)
        {
            monitor = _idleMonitorTask;
            _idleMonitorTask = null;
        }

        if (monitor is not null)
        {
            try
            {
                await monitor.WaitAsync(MonitorShutdownTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
            catch (OperationCanceledException)
            {
            }
        }

        TryDisposeResources();

        // Semaphores are intentionally left undisposed so an operation that
        // was still unwinding when disposal began can release its gate.
    }

    private void ExitOperation()
    {
        if (Interlocked.Decrement(ref _activeOperations) == 0)
        {
            TryDisposeResources();
        }
    }

    private void TryDisposeResources()
    {
        if (Volatile.Read(ref _disposed) == 0 || Volatile.Read(ref _activeOperations) != 0)
        {
            return;
        }

        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0)
        {
            return;
        }

        _healthClient.Dispose();
        _monitorCts.Dispose();
        _disposeCts.Dispose();
    }

    private bool IsRunningLocked() =>
        _process is not null && !_unhealthy && !SafeHasExited(_process);

    private static bool SafeHasExited(IZonosProcessHandle? handle)
    {
        if (handle is null)
        {
            return true;
        }

        try
        {
            return handle.HasExited;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            return true;
        }
    }

    private static string SafeErrorTail(IZonosProcessHandle handle)
    {
        try
        {
            string tail = handle.StandardErrorTail?.Trim() ?? string.Empty;
            return tail.Length <= 2000 ? tail : tail[^2000..];
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            return string.Empty;
        }
    }

    private static Uri CreateLoopbackBaseAddress(int port) =>
        new UriBuilder
        {
            Scheme = Uri.UriSchemeHttp,
            Host = LoopbackHost,
            Port = port,
            Path = "/",
        }.Uri;

    private static HttpClient CreateHealthClient(HttpMessageHandler? handler)
    {
        if (handler is not null)
        {
            return new HttpClient(handler, disposeHandler: false)
            {
                Timeout = System.Threading.Timeout.InfiniteTimeSpan,
            };
        }

        var socketsHandler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        };
        return new HttpClient(socketsHandler, disposeHandler: true)
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private enum HealthProbeResult
    {
        Healthy,
        NotFound,
        Unhealthy,
    }

    private sealed class ZonosImmediateExitException(int port, string message) : InvalidOperationException(message)
    {
        public int Port { get; } = port;
    }

    private sealed class RequestLease(ZonosServerProcessManager owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.RecordActivity(-1);
            }
        }
    }
}
