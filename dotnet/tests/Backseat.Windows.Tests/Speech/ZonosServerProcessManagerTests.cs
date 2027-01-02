using System.Net;
using System.Net.Http;
using Backseat.Core.Contracts;
using Backseat.Speech.Zonos;
using Backseat.Windows.Tests.Audio;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class ZonosServerProcessManagerTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ShortStopGrace = TimeSpan.FromMilliseconds(20);

    [Fact]
    public async Task EnsureStarted_binds_strict_loopback_and_uses_cpu_only_default_arguments()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        ZonosTestFactory.WriteServerBinary(options);
        var handle = new ZonosFakeProcessHandle();
        var launcher = new ZonosFakeProcessLauncher(_ => handle);
        var healthHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var clock = new ZonosFakeClock();
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: clock,
            healthHandler: healthHandler,
            portAllocator: () => 19455,
            delayAsync: ZonosFakeDelay.AdvancingClock(clock),
            stopGracePeriod: ShortStopGrace);

        Uri baseAddress = await manager.EnsureStartedAsync();

        Assert.Equal(new Uri("http://127.0.0.1:19455/"), baseAddress);
        Assert.True(manager.IsRunning);
        Assert.Equal(baseAddress, manager.BaseAddress);
        Assert.Equal(19455, manager.ActivePort);
        Assert.Equal("cpu", manager.ActiveDevice);
        Assert.Equal("cpu", manager.ConfiguredDevice);
        Assert.False(manager.DidFallbackToCpu);
        Assert.Equal(1, launcher.StartCount);

        ZonosServerLaunchRequest request = launcher.Requests[0];
        Assert.Equal(options.ServerExecutablePath, request.ExecutablePath);
        Assert.Equal(options.ModelsDirectory, request.WorkingDirectory);
        Assert.Equal(19455, request.Port);
        Assert.Equal(ZonosComputeMode.CpuOnly, request.ComputeMode);
        string ggufDirectory = Path.Combine(options.ModelsDirectory, "gguf");
        string[] expectedArguments =
        [
            Path.Combine(ggufDirectory, "backbone-ptq.gguf"),
            "--zac",
            Path.Combine(ggufDirectory, "zac-keep2.gguf"),
            "--steer",
            Path.Combine(ggufDirectory, "steer.gguf"),
            "--tts-default-voices-dir",
            Path.Combine(options.ModelsDirectory, "voices"),
            "--host",
            "127.0.0.1",
            "--port",
            "19455",
            "--cpu",
        ];
        Assert.Equal(expectedArguments, request.Arguments.ToArray());
        Assert.DoesNotContain("--gpu", request.Arguments);
        Assert.DoesNotContain("0.0.0.0", request.Arguments);
        Assert.DoesNotContain("localhost", request.Arguments);
        Assert.DoesNotContain("::", request.Arguments);

        ZonosCapturedRequest healthRequest = Assert.Single(healthHandler.Requests);
        Assert.Equal(HttpMethod.Get, healthRequest.Method);
        Assert.Equal(new Uri("http://127.0.0.1:19455/health"), healthRequest.RequestUri);
        Assert.Equal(Uri.UriSchemeHttp, healthRequest.RequestUri.Scheme);
        Assert.Equal("127.0.0.1", healthRequest.RequestUri.Host);

        manager.Dispose();
        Assert.True(handle.IsDisposed);
        Assert.True(handle.HasExited);
        Assert.False(manager.IsRunning);
        Assert.Null(manager.BaseAddress);
        Assert.Null(manager.ActivePort);
    }

    [Fact]
    public void BuildLaunchArguments_rejects_invalid_ports_and_modes()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => ZonosServerProcessManager.BuildLaunchArguments(options, 0, ZonosComputeMode.CpuOnly));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ZonosServerProcessManager.BuildLaunchArguments(options, 65536, ZonosComputeMode.CpuOnly));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ZonosServerProcessManager.BuildLaunchArguments(options, 1919, (ZonosComputeMode)99));

        IReadOnlyList<string> cudaArgs = ZonosServerProcessManager.BuildLaunchArguments(
            options,
            1919,
            ZonosComputeMode.CudaWithCpuFallback);
        Assert.Contains("--gpu", cudaArgs);
        Assert.DoesNotContain("--cpu", cudaArgs);
        Assert.Equal("127.0.0.1", cudaArgs[cudaArgs.ToList().IndexOf("--host") + 1]);
        Assert.Equal("1919", cudaArgs[cudaArgs.ToList().IndexOf("--port") + 1]);

        int ephemeral = ZonosServerProcessManager.AllocateEphemeralLoopbackPort();
        Assert.InRange(ephemeral, 1, 65535);
    }

    [Fact]
    public async Task EnsureStarted_coalesces_concurrent_callers_to_single_launch()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        ZonosTestFactory.WriteServerBinary(options);
        var handle = new ZonosFakeProcessHandle();
        var launcher = new ZonosFakeProcessLauncher(_ => handle);
        var healthEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthHandler = new ZonosAsyncHttpMessageHandler(async (_, token) =>
        {
            healthEntered.TrySetResult(true);
            await healthGate.Task.WaitAsync(token).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var clock = new ZonosFakeClock();
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: clock,
            healthHandler: healthHandler,
            portAllocator: () => 19500,
            delayAsync: ZonosFakeDelay.AdvancingClock(clock),
            stopGracePeriod: ShortStopGrace);

        Task<Uri> first = manager.EnsureStartedAsync();
        await healthEntered.Task.WaitAsync(SlowCiTimeout);
        Task<Uri> second = manager.EnsureStartedAsync();
        Assert.False(second.IsCompleted);

        healthGate.TrySetResult(true);
        Uri[] addresses = await Task.WhenAll(first, second).WaitAsync(SlowCiTimeout);

        Assert.Equal([new Uri("http://127.0.0.1:19500/"), new Uri("http://127.0.0.1:19500/")], addresses);
        Assert.Equal(1, launcher.StartCount);
        Assert.Single(healthHandler.Requests);
        Assert.True(manager.IsRunning);
        Assert.False(handle.IsDisposed);
    }

    [Fact]
    public async Task EnsureStarted_cuda_mode_launches_gpu_and_keeps_cuda_active()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp, computeMode: ZonosComputeMode.CudaWithCpuFallback);
        ZonosTestFactory.WriteServerBinary(options);
        var handle = new ZonosFakeProcessHandle();
        var launcher = new ZonosFakeProcessLauncher(_ => handle);
        var healthHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var clock = new ZonosFakeClock();
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: clock,
            healthHandler: healthHandler,
            portAllocator: () => 19501,
            delayAsync: ZonosFakeDelay.AdvancingClock(clock),
            stopGracePeriod: ShortStopGrace);

        Uri baseAddress = await manager.EnsureStartedAsync();

        Assert.Equal(new Uri("http://127.0.0.1:19501/"), baseAddress);
        Assert.Equal("cuda", manager.ActiveDevice);
        Assert.Equal("cuda", manager.ConfiguredDevice);
        Assert.False(manager.DidFallbackToCpu);
        Assert.Equal(1, launcher.StartCount);
        Assert.Equal(ZonosComputeMode.CudaWithCpuFallback, launcher.Requests[0].ComputeMode);
        Assert.Contains("--gpu", launcher.Requests[0].Arguments);
        Assert.DoesNotContain("--cpu", launcher.Requests[0].Arguments);
    }

    [Fact]
    public async Task EnsureStarted_cuda_mode_falls_back_to_cpu_when_gpu_process_exits()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp, computeMode: ZonosComputeMode.CudaWithCpuFallback);
        ZonosTestFactory.WriteServerBinary(options);
        var gpuHandles = new List<ZonosFakeProcessHandle>();
        for (int index = 0; index < ZonosServerProcessManager.MaxPortBindAttempts; index++)
        {
            var gpuHandle = new ZonosFakeProcessHandle
            {
                StandardErrorTail = "error: failed to bind 127.0.0.1:19600",
            };
            gpuHandle.TriggerExit();
            gpuHandles.Add(gpuHandle);
        }

        var cpuHandle = new ZonosFakeProcessHandle();
        var handles = new Queue<IZonosProcessHandle>(gpuHandles.Cast<IZonosProcessHandle>().Append(cpuHandle));
        var launcher = new ZonosFakeProcessLauncher(_ => handles.Dequeue());
        var healthHandler = new ZonosAsyncHttpMessageHandler((request, _) =>
        {
            Assert.Equal("127.0.0.1", request.RequestUri!.Host);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        var ports = new Queue<int>([19600, 19601, 19602, 19603]);
        var clock = new ZonosFakeClock();
        var logger = new TestListLogger();
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            logger,
            clock,
            healthHandler,
            () => ports.Dequeue(),
            ZonosFakeDelay.AdvancingClock(clock),
            ShortStopGrace);

        Uri baseAddress = await manager.EnsureStartedAsync();

        Assert.Equal(new Uri("http://127.0.0.1:19603/"), baseAddress);
        Assert.Equal("cpu", manager.ActiveDevice);
        Assert.True(manager.DidFallbackToCpu);
        Assert.Equal(ZonosServerProcessManager.MaxPortBindAttempts + 1, launcher.StartCount);
        Assert.Equal(ZonosComputeMode.CudaWithCpuFallback, launcher.Requests[0].ComputeMode);
        Assert.Equal(19600, launcher.Requests[0].Port);
        Assert.Contains("--gpu", launcher.Requests[0].Arguments);
        for (int index = 0; index < ZonosServerProcessManager.MaxPortBindAttempts; index++)
        {
            Assert.Equal(ZonosComputeMode.CudaWithCpuFallback, launcher.Requests[index].ComputeMode);
            Assert.Equal(19600 + index, launcher.Requests[index].Port);
            Assert.Contains("--gpu", launcher.Requests[index].Arguments);
            Assert.True(gpuHandles[index].IsDisposed);
        }

        ZonosServerLaunchRequest cpuRequest = launcher.Requests[ZonosServerProcessManager.MaxPortBindAttempts];
        Assert.Equal(ZonosComputeMode.CpuOnly, cpuRequest.ComputeMode);
        Assert.Equal(19603, cpuRequest.Port);
        Assert.Contains("--cpu", cpuRequest.Arguments);
        Assert.DoesNotContain("--gpu", cpuRequest.Arguments);
        Assert.False(cpuHandle.IsDisposed);
        Assert.True(logger.HasEntry(LogLevel.Warning, "retrying with a new ephemeral port"));
        Assert.True(logger.HasEntry(LogLevel.Warning, "falling back to CPU"));
        Assert.Single(healthHandler.Requests);
        Assert.Equal(19603, healthHandler.Requests[0].RequestUri.Port);
    }

    [Fact]
    public async Task EnsureStarted_retries_port_bind_race_before_cuda_fallback()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp, computeMode: ZonosComputeMode.CudaWithCpuFallback);
        ZonosTestFactory.WriteServerBinary(options);
        var firstExit = new ZonosFakeProcessHandle { StandardErrorTail = "failed to bind 127.0.0.1:19610" };
        var secondExit = new ZonosFakeProcessHandle { StandardErrorTail = "failed to bind 127.0.0.1:19611" };
        firstExit.TriggerExit();
        secondExit.TriggerExit();
        var finalHandle = new ZonosFakeProcessHandle();
        var handles = new Queue<IZonosProcessHandle>([firstExit, secondExit, finalHandle]);
        var launcher = new ZonosFakeProcessLauncher(_ => handles.Dequeue());
        var ports = new Queue<int>([19610, 19611, 19612]);
        var healthHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var clock = new ZonosFakeClock();
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: clock,
            healthHandler: healthHandler,
            portAllocator: () => ports.Dequeue(),
            delayAsync: ZonosFakeDelay.AdvancingClock(clock),
            stopGracePeriod: ShortStopGrace);

        Uri baseAddress = await manager.EnsureStartedAsync();

        Assert.Equal(new Uri("http://127.0.0.1:19612/"), baseAddress);
        Assert.Equal("cuda", manager.ActiveDevice);
        Assert.False(manager.DidFallbackToCpu);
        Assert.Equal(3, launcher.StartCount);
        Assert.All(launcher.Requests, static request =>
        {
            Assert.Equal(ZonosComputeMode.CudaWithCpuFallback, request.ComputeMode);
            Assert.Contains("--gpu", request.Arguments);
        });
        Assert.Equal([19610, 19611, 19612], launcher.Requests.Select(static request => request.Port).ToArray());
        Assert.True(firstExit.IsDisposed);
        Assert.True(secondExit.IsDisposed);
        Assert.False(finalHandle.IsDisposed);
        Assert.Single(healthHandler.Requests);
        Assert.Equal(19612, healthHandler.Requests[0].RequestUri.Port);
    }

    [Fact]
    public async Task EnsureStarted_cuda_mode_falls_back_when_gpu_launch_throws()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp, computeMode: ZonosComputeMode.CudaWithCpuFallback);
        ZonosTestFactory.WriteServerBinary(options);
        var cpuHandle = new ZonosFakeProcessHandle();
        int starts = 0;
        var launcher = new ZonosFakeProcessLauncher(_ =>
        {
            starts++;
            if (starts == 1)
            {
                throw new InvalidOperationException("CUDA runtime DLL missing");
            }

            return cpuHandle;
        });
        var healthHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var clock = new ZonosFakeClock();
        var logger = new TestListLogger();
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            logger,
            clock,
            healthHandler,
            () => 19610,
            ZonosFakeDelay.AdvancingClock(clock),
            ShortStopGrace);

        Uri baseAddress = await manager.EnsureStartedAsync();

        Assert.Equal(new Uri("http://127.0.0.1:19610/"), baseAddress);
        Assert.Equal(2, launcher.StartCount);
        Assert.Equal("cpu", manager.ActiveDevice);
        Assert.True(manager.DidFallbackToCpu);
        Assert.True(logger.HasEntry(LogLevel.Warning, "CUDA runtime DLL missing"));
    }

    [Fact]
    public async Task EnsureStarted_cuda_mode_falls_back_when_health_check_times_out()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(
            temp,
            computeMode: ZonosComputeMode.CudaWithCpuFallback,
            startupTimeout: TimeSpan.FromMilliseconds(300));
        ZonosTestFactory.WriteServerBinary(options);
        var gpuHandle = new ZonosFakeProcessHandle();
        var cpuHandle = new ZonosFakeProcessHandle();
        var handles = new Queue<IZonosProcessHandle>([gpuHandle, cpuHandle]);
        var launcher = new ZonosFakeProcessLauncher(_ => handles.Dequeue());
        var healthHandler = new ZonosAsyncHttpMessageHandler((request, _) =>
        {
            HttpStatusCode status = request.RequestUri!.Port == 19700
                ? HttpStatusCode.ServiceUnavailable
                : HttpStatusCode.OK;
            return Task.FromResult(new HttpResponseMessage(status));
        });
        var ports = new Queue<int>([19700, 19701]);
        var clock = new ZonosFakeClock();
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: clock,
            healthHandler: healthHandler,
            portAllocator: () => ports.Dequeue(),
            delayAsync: ZonosFakeDelay.AdvancingClock(clock),
            stopGracePeriod: ShortStopGrace);

        Uri baseAddress = await manager.EnsureStartedAsync();

        Assert.Equal(new Uri("http://127.0.0.1:19701/"), baseAddress);
        Assert.Equal("cpu", manager.ActiveDevice);
        Assert.True(manager.DidFallbackToCpu);
        Assert.Equal(2, launcher.StartCount);
        Assert.True(gpuHandle.KillCalls >= 1);
        Assert.True(gpuHandle.IsDisposed);
        Assert.False(cpuHandle.IsDisposed);
        Assert.True(healthHandler.Requests.Count(static request => request.RequestUri.Port == 19700) >= 2);
        ZonosCapturedRequest cpuHealthRequest = Assert.Single(
            healthHandler.Requests,
            static request => request.RequestUri.Port == 19701);
        Assert.Equal(19701, cpuHealthRequest.RequestUri.Port);
    }

    [Fact]
    public async Task EnsureStarted_cpu_only_failure_does_not_fallback_and_reports_stderr()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        ZonosTestFactory.WriteServerBinary(options);
        var handles = new List<ZonosFakeProcessHandle>();
        var launcher = new ZonosFakeProcessLauncher(_ =>
        {
            var exited = new ZonosFakeProcessHandle
            {
                StandardErrorTail = "failed to load model gguf/backbone-ptq.gguf",
            };
            exited.TriggerExit();
            handles.Add(exited);
            return exited;
        });
        var healthHandler = new ZonosAsyncHttpMessageHandler(
            static (request, _) => Task.FromException<HttpResponseMessage>(
                new InvalidOperationException($"Unexpected health request to {request.RequestUri}.")));
        var clock = new ZonosFakeClock();
        int port = 19750;
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: clock,
            healthHandler: healthHandler,
            portAllocator: () => port++,
            delayAsync: ZonosFakeDelay.AdvancingClock(clock),
            stopGracePeriod: ShortStopGrace);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.EnsureStartedAsync());

        Assert.Contains("exited immediately", error.Message, StringComparison.Ordinal);
        Assert.Contains("failed to load model", error.Message, StringComparison.Ordinal);
        Assert.Equal(ZonosServerProcessManager.MaxPortBindAttempts, launcher.StartCount);
        Assert.All(launcher.Requests, static request => Assert.Equal(ZonosComputeMode.CpuOnly, request.ComputeMode));
        Assert.Empty(healthHandler.Requests);
        Assert.All(handles, static handle => Assert.True(handle.IsDisposed));
        Assert.False(manager.IsRunning);
    }

    [Fact]
    public async Task EnsureStarted_cuda_and_cpu_double_failure_terminates_cleanly()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp, computeMode: ZonosComputeMode.CudaWithCpuFallback);
        ZonosTestFactory.WriteServerBinary(options);
        var handles = new List<ZonosFakeProcessHandle>();
        var launcher = new ZonosFakeProcessLauncher(request =>
        {
            var exited = new ZonosFakeProcessHandle
            {
                StandardErrorTail = $"exit during {request.ComputeMode} startup",
            };
            exited.TriggerExit();
            handles.Add(exited);
            return exited;
        });
        var healthHandler = new ZonosAsyncHttpMessageHandler(
            static (request, _) => Task.FromException<HttpResponseMessage>(
                new InvalidOperationException($"Unexpected health request to {request.RequestUri}.")));
        var clock = new ZonosFakeClock();
        int port = 19760;
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: clock,
            healthHandler: healthHandler,
            portAllocator: () => port++,
            delayAsync: ZonosFakeDelay.AdvancingClock(clock),
            stopGracePeriod: ShortStopGrace);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.EnsureStartedAsync().WaitAsync(SlowCiTimeout));

        Assert.Contains("failed to start with CUDA", error.Message, StringComparison.Ordinal);
        Assert.Contains("also failed on CPU", error.Message, StringComparison.Ordinal);
        Assert.Equal(ZonosServerProcessManager.MaxPortBindAttempts * 2, launcher.StartCount);
        Assert.Equal(
            ZonosServerProcessManager.MaxPortBindAttempts,
            launcher.Requests.Count(static request => request.ComputeMode == ZonosComputeMode.CudaWithCpuFallback));
        Assert.Equal(
            ZonosServerProcessManager.MaxPortBindAttempts,
            launcher.Requests.Count(static request => request.ComputeMode == ZonosComputeMode.CpuOnly));
        Assert.All(handles, static handle => Assert.True(handle.IsDisposed));
        Assert.Empty(healthHandler.Requests);
        Assert.False(manager.IsRunning);
    }

    [Fact]
    public async Task EnsureStarted_missing_server_binary_throws_clear_error_without_launch()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(temp);
        var launcher = new ZonosFakeProcessLauncher(_ => new ZonosFakeProcessHandle());
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: new ZonosFakeClock(),
            healthHandler: new ZonosAsyncHttpMessageHandler(
                static (request, _) => Task.FromException<HttpResponseMessage>(
                    new InvalidOperationException($"Unexpected health request to {request.RequestUri}."))),
            portAllocator: () => 19760,
            stopGracePeriod: ShortStopGrace);

        FileNotFoundException error = await Assert.ThrowsAsync<FileNotFoundException>(
            () => manager.EnsureStartedAsync());

        Assert.Contains(options.ServerExecutablePath, error.Message, StringComparison.Ordinal);
        Assert.Contains("build-zonos3-server.ps1", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, launcher.StartCount);
        Assert.False(manager.IsRunning);
    }

    [Fact]
    public async Task Idle_auto_unload_stops_sidecar_and_next_start_relaunches()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(
            temp,
            idleUnloadTimeout: TimeSpan.FromMinutes(5));
        ZonosTestFactory.WriteServerBinary(options);
        var firstHandle = new ZonosFakeProcessHandle();
        var secondHandle = new ZonosFakeProcessHandle();
        var handles = new Queue<IZonosProcessHandle>([firstHandle, secondHandle]);
        var launcher = new ZonosFakeProcessLauncher(_ => handles.Dequeue());
        var healthHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var ports = new Queue<int>([19800, 19801]);
        var clock = new ZonosFakeClock();
        var logger = new TestListLogger();
        int delayCalls = 0;
        var firstDelayEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstDelay = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<TimeSpan, CancellationToken, Task> delay = async (duration, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (duration <= TimeSpan.Zero || duration == Timeout.InfiniteTimeSpan)
            {
                return;
            }

            if (Interlocked.Increment(ref delayCalls) == 1)
            {
                firstDelayEntered.TrySetResult(true);
                await releaseFirstDelay.Task.WaitAsync(token).ConfigureAwait(false);
                clock.Advance(duration.TotalSeconds);
                return;
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
        };
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            logger,
            clock,
            healthHandler,
            () => ports.Dequeue(),
            delay,
            ShortStopGrace);

        Uri firstAddress = await manager.EnsureStartedAsync();
        Assert.Equal(new Uri("http://127.0.0.1:19800/"), firstAddress);
        Assert.True(manager.IsRunning);

        await firstDelayEntered.Task.WaitAsync(SlowCiTimeout);
        releaseFirstDelay.TrySetResult(true);
        await firstHandle.DisposedTask.WaitAsync(SlowCiTimeout);
        Assert.False(manager.IsRunning);
        Assert.True(firstHandle.HasExited);
        Assert.True(firstHandle.GracefulStopCalls >= 1);
        Assert.True(firstHandle.IsDisposed);
        Assert.Null(manager.BaseAddress);
        Assert.True(logger.HasEntry(LogLevel.Information, "Unloaded idle ZONOS3-Mini sidecar"));

        Uri secondAddress = await manager.EnsureStartedAsync();
        Assert.Equal(new Uri("http://127.0.0.1:19801/"), secondAddress);
        Assert.Equal(2, launcher.StartCount);
        Assert.True(manager.IsRunning);
        Assert.False(secondHandle.IsDisposed);

        manager.Dispose();
        Assert.True(secondHandle.IsDisposed);
        Assert.True(secondHandle.HasExited);
    }

    [Fact]
    public async Task Idle_auto_unload_is_suppressed_during_active_request_lease()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(
            temp,
            idleUnloadTimeout: TimeSpan.FromMinutes(5));
        ZonosTestFactory.WriteServerBinary(options);
        var handle = new ZonosFakeProcessHandle();
        var launcher = new ZonosFakeProcessLauncher(_ => handle);
        var healthHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var clock = new ZonosFakeClock();
        int delayCalls = 0;
        var firstDelayEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstDelayCanceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondDelayEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<TimeSpan, CancellationToken, Task> delay = async (duration, token) =>
        {
            int call = Interlocked.Increment(ref delayCalls);
            if (call == 1)
            {
                firstDelayEntered.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    firstDelayCanceled.TrySetResult(true);
                    throw;
                }
            }
            else
            {
                clock.Advance(duration.TotalSeconds);
                secondDelayEntered.TrySetResult(true);
            }
        };
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: clock,
            healthHandler: healthHandler,
            portAllocator: () => 19810,
            delayAsync: delay,
            stopGracePeriod: ShortStopGrace);

        await manager.EnsureStartedAsync();
        await firstDelayEntered.Task.WaitAsync(SlowCiTimeout);

        using (manager.BeginRequest())
        {
            await firstDelayCanceled.Task.WaitAsync(SlowCiTimeout);
            Assert.True(
                SpinWait.SpinUntil(() => manager.IdleMonitorWaitCount >= 1, SlowCiTimeout),
                "Idle monitor did not park on the active request lease.");
            clock.Advance(TimeSpan.FromMinutes(30).TotalSeconds);
            Assert.Equal(1, Volatile.Read(ref delayCalls));
            Assert.True(manager.IsRunning);
            Assert.False(handle.IsDisposed);
        }

        await secondDelayEntered.Task.WaitAsync(SlowCiTimeout);
        await handle.DisposedTask.WaitAsync(SlowCiTimeout);
        Assert.False(manager.IsRunning);
        Assert.True(handle.IsDisposed);
        Assert.Equal(2, Volatile.Read(ref delayCalls));
    }

    [Fact]
    public async Task Idle_auto_unload_detaches_before_disposal_and_completes_disposal_gate()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(
            temp,
            idleUnloadTimeout: TimeSpan.FromMinutes(5));
        ZonosTestFactory.WriteServerBinary(options);
        var handle = new ZonosFakeProcessHandle
        {
            ExitOnGracefulStop = false,
        };
        var launcher = new ZonosFakeProcessLauncher(_ => handle);
        var healthHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var clock = new ZonosFakeClock();
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: clock,
            healthHandler: healthHandler,
            portAllocator: () => 19812,
            delayAsync: ZonosFakeDelay.AdvancingClock(clock),
            stopGracePeriod: SlowCiTimeout);

        try
        {
            await manager.EnsureStartedAsync();
            await handle.GracefulStopEntered.WaitAsync(SlowCiTimeout);

            // The monitor detaches _process before the gated graceful stop finishes.
            Assert.False(manager.IsRunning);
            Assert.Null(manager.BaseAddress);
            Assert.False(handle.HasExited);
            Assert.False(handle.IsDisposed);
            Assert.False(handle.DisposedTask.IsCompleted);
        }
        finally
        {
            handle.TriggerExit();
        }

        await handle.DisposedTask.WaitAsync(SlowCiTimeout);
        Assert.True(handle.HasExited);
        Assert.True(handle.IsDisposed);
        Assert.False(manager.IsRunning);
        Assert.Null(manager.BaseAddress);
    }

    [Fact]
    public async Task Idle_zero_timeout_is_clamped_to_safe_minimum()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(
            temp,
            idleUnloadTimeout: TimeSpan.Zero);
        ZonosTestFactory.WriteServerBinary(options);
        var handle = new ZonosFakeProcessHandle();
        var launcher = new ZonosFakeProcessLauncher(_ => handle);
        var healthHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var clock = new ZonosFakeClock();
        var delayEntered = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: clock,
            healthHandler: healthHandler,
            portAllocator: () => 19811,
            delayAsync: async (duration, token) =>
            {
                delayEntered.TrySetResult(duration);
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            },
            stopGracePeriod: ShortStopGrace);

        await manager.EnsureStartedAsync();
        TimeSpan requested = await delayEntered.Task.WaitAsync(SlowCiTimeout);

        Assert.True(
            requested >= TimeSpan.FromSeconds(1),
            $"Expected zero idle timeout to clamp to at least 1 second, got {requested}.");
        Assert.True(manager.IsRunning);
        manager.Dispose();
        Assert.True(handle.IsDisposed);
        Assert.False(manager.IsRunning);
    }

    [Fact]
    public async Task Crash_and_mark_unhealthy_recover_by_relaunching_cleanly()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(
            temp,
            idleUnloadTimeout: Timeout.InfiniteTimeSpan);
        ZonosTestFactory.WriteServerBinary(options);
        var firstHandle = new ZonosFakeProcessHandle();
        var secondHandle = new ZonosFakeProcessHandle();
        var thirdHandle = new ZonosFakeProcessHandle();
        var handles = new Queue<IZonosProcessHandle>([firstHandle, secondHandle, thirdHandle]);
        var launcher = new ZonosFakeProcessLauncher(_ => handles.Dequeue());
        var healthHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var ports = new Queue<int>([19900, 19901, 19902]);
        var clock = new ZonosFakeClock();
        using var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: clock,
            healthHandler: healthHandler,
            portAllocator: () => ports.Dequeue(),
            delayAsync: ZonosFakeDelay.AdvancingClock(clock),
            stopGracePeriod: ShortStopGrace);

        Assert.Equal(new Uri("http://127.0.0.1:19900/"), await manager.EnsureStartedAsync());
        Assert.Equal(1, launcher.StartCount);

        firstHandle.TriggerExit();
        Assert.False(manager.IsRunning);
        Assert.Null(manager.BaseAddress);
        Assert.Equal(new Uri("http://127.0.0.1:19901/"), await manager.EnsureStartedAsync());
        Assert.Equal(2, launcher.StartCount);
        Assert.True(firstHandle.IsDisposed);
        Assert.False(secondHandle.IsDisposed);

        manager.MarkUnhealthy();
        Assert.False(manager.IsRunning);
        Assert.Null(manager.BaseAddress);
        Assert.Equal(new Uri("http://127.0.0.1:19902/"), await manager.EnsureStartedAsync());
        Assert.Equal(3, launcher.StartCount);
        Assert.True(secondHandle.IsDisposed);
        Assert.True(secondHandle.KillCalls >= 1);
        Assert.False(thirdHandle.IsDisposed);
    }

    [Fact]
    public async Task Dispose_is_idempotent_rejects_new_starts_and_cancels_in_progress_start()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(
            temp,
            idleUnloadTimeout: Timeout.InfiniteTimeSpan);
        ZonosTestFactory.WriteServerBinary(options);
        var handle = new ZonosFakeProcessHandle();
        var launcher = new ZonosFakeProcessLauncher(_ => handle);
        var healthHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var clock = new ZonosFakeClock();
        var manager = new ZonosServerProcessManager(
            options,
            launcher,
            clock: clock,
            healthHandler: healthHandler,
            portAllocator: () => 19950,
            delayAsync: ZonosFakeDelay.AdvancingClock(clock),
            stopGracePeriod: ShortStopGrace);

        await manager.EnsureStartedAsync();
        manager.Dispose();
        manager.Dispose();
        Assert.True(handle.IsDisposed);
        Assert.True(handle.HasExited);
        Assert.False(manager.IsRunning);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => manager.EnsureStartedAsync());

        var startHandle = new ZonosFakeProcessHandle();
        var startLauncher = new ZonosFakeProcessLauncher(_ => startHandle);
        var healthEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockedHealth = new ZonosAsyncHttpMessageHandler(async (_, token) =>
        {
            healthEntered.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var startingManager = new ZonosServerProcessManager(
            options,
            startLauncher,
            clock: new ZonosFakeClock(),
            healthHandler: blockedHealth,
            portAllocator: () => 19951,
            stopGracePeriod: ShortStopGrace);

        Task<Uri> startTask = startingManager.EnsureStartedAsync();
        await healthEntered.Task.WaitAsync(SlowCiTimeout);
        startingManager.Dispose();

        await Assert.ThrowsAnyAsync<Exception>(() => startTask.WaitAsync(SlowCiTimeout));
        Assert.True(startHandle.IsDisposed);
        Assert.True(startHandle.KillCalls >= 1);
        Assert.False(startingManager.IsRunning);
    }

    [Fact]
    public async Task Dispose_during_active_EnsureStarted_is_race_free_across_iterations()
    {
        using var temp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(
            temp,
            idleUnloadTimeout: Timeout.InfiniteTimeSpan);
        ZonosTestFactory.WriteServerBinary(options);

        for (int iteration = 0; iteration < 8; iteration++)
        {
            var handle = new ZonosFakeProcessHandle();
            var launcher = new ZonosFakeProcessLauncher(_ => handle);
            var healthEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var healthHandler = new ZonosAsyncHttpMessageHandler(async (_, token) =>
            {
                healthEntered.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            var manager = new ZonosServerProcessManager(
                options,
                launcher,
                clock: new ZonosFakeClock(),
                healthHandler: healthHandler,
                portAllocator: () => 19820 + iteration,
                stopGracePeriod: ShortStopGrace);

            Task<Uri> startTask = manager.EnsureStartedAsync();
            await healthEntered.Task.WaitAsync(SlowCiTimeout);
            manager.Dispose();

            Exception error = await Assert.ThrowsAnyAsync<Exception>(
                () => startTask.WaitAsync(SlowCiTimeout));
            Assert.True(
                error is ObjectDisposedException or OperationCanceledException,
                $"Unexpected exception type during dispose race: {error.GetType().Name}");
            Assert.True(handle.IsDisposed);
            Assert.False(manager.IsRunning);
        }
    }
}
