using System.IO.Compression;
using System.Net;
using Backseat.Speech;
using Backseat.Windows.Tests.Audio;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class CudaRuntimeBootstrapTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void Discover_finds_cuda13_in_app_base_directory()
    {
        using var temp = new TempDirectory();
        string appDir = temp.Combine("app");
        CreateDlls(appDir, CudaRuntimeBootstrap.RequiredCuda13Dlls);
        var env = new CudaDiscoveryEnvironment(appDir, null, null, null, null);

        CudaRuntimeDiscovery discovery = CudaRuntimeBootstrap.Discover(env);

        Assert.True(discovery.CudaAvailable);
        Assert.Equal(Path.GetFullPath(appDir), discovery.CudaDirectory);
        Assert.Empty(discovery.MissingCudaDlls);
    }

    [Fact]
    public void Discover_finds_cuda13_in_local_app_data_runtime_directory()
    {
        using var temp = new TempDirectory();
        string appDir = temp.Combine("app");
        Directory.CreateDirectory(appDir);
        string runtimeDir = temp.Combine("game-copilot", "runtime", "cuda13");
        CreateDlls(runtimeDir, CudaRuntimeBootstrap.RequiredCuda13Dlls);
        var env = new CudaDiscoveryEnvironment(appDir, temp.Path, null, null, null);

        CudaRuntimeDiscovery discovery = CudaRuntimeBootstrap.Discover(env);

        Assert.Equal(Path.GetFullPath(runtimeDir), discovery.CudaDirectory);
        Assert.True(discovery.CudaAvailable);
    }

    [Fact]
    public void Discover_prefers_app_directory_then_local_runtime_over_cuda_path()
    {
        using var temp = new TempDirectory();
        string appDir = temp.Combine("app");
        string runtimeDir = temp.Combine("game-copilot", "runtime", "cuda13");
        string cudaBinX64 = temp.Combine("cuda", "bin", "x64");
        CreateDlls(appDir, CudaRuntimeBootstrap.RequiredCuda13Dlls);
        CreateDlls(runtimeDir, CudaRuntimeBootstrap.RequiredCuda13Dlls);
        CreateDlls(cudaBinX64, CudaRuntimeBootstrap.RequiredCuda13Dlls);
        var env = new CudaDiscoveryEnvironment(appDir, temp.Path, temp.Combine("cuda"), null, null);

        CudaRuntimeDiscovery discovery = CudaRuntimeBootstrap.Discover(env);

        Assert.Equal(Path.GetFullPath(appDir), discovery.CudaDirectory);
    }

    [Fact]
    public void Discover_finds_cuda13_in_cuda_path_bin_x64_and_bin()
    {
        using var temp = new TempDirectory();
        string appDir = temp.Combine("app");
        Directory.CreateDirectory(appDir);
        string cudaRoot = temp.Combine("cuda");
        string binX64 = Path.Combine(cudaRoot, "bin", "x64");
        CreateDlls(binX64, CudaRuntimeBootstrap.RequiredCuda13Dlls);

        CudaRuntimeDiscovery x64Discovery = CudaRuntimeBootstrap.Discover(
            new CudaDiscoveryEnvironment(appDir, null, cudaRoot, null, null));
        Assert.Equal(Path.GetFullPath(binX64), x64Discovery.CudaDirectory);

        Directory.Delete(binX64, recursive: true);
        string bin = Path.Combine(cudaRoot, "bin");
        CreateDlls(bin, CudaRuntimeBootstrap.RequiredCuda13Dlls);

        CudaRuntimeDiscovery binDiscovery = CudaRuntimeBootstrap.Discover(
            new CudaDiscoveryEnvironment(appDir, null, cudaRoot, null, null));
        Assert.Equal(Path.GetFullPath(bin), binDiscovery.CudaDirectory);
    }

    [Fact]
    public void Discover_skips_partial_cuda_directory_and_uses_next_complete_candidate()
    {
        using var temp = new TempDirectory();
        string appDir = temp.Combine("app");
        CreateDlls(appDir, [CudaRuntimeBootstrap.CudartDll]);
        string cudaBin = temp.Combine("cuda", "bin");
        CreateDlls(cudaBin, CudaRuntimeBootstrap.RequiredCuda13Dlls);

        CudaRuntimeDiscovery discovery = CudaRuntimeBootstrap.Discover(
            new CudaDiscoveryEnvironment(appDir, null, temp.Combine("cuda"), null, null));

        Assert.Equal(Path.GetFullPath(cudaBin), discovery.CudaDirectory);
    }

    [Fact]
    public void Discover_finds_cudnn9_in_local_runtime_directory()
    {
        using var temp = new TempDirectory();
        string appDir = temp.Combine("app");
        Directory.CreateDirectory(appDir);
        string runtimeDir = temp.Combine("game-copilot", "runtime", "cudnn9-cuda13");
        CreateDlls(runtimeDir, CudaRuntimeBootstrap.RequiredCudnn9Dlls);

        CudaRuntimeDiscovery discovery = CudaRuntimeBootstrap.Discover(
            new CudaDiscoveryEnvironment(appDir, temp.Path, null, null, null));

        Assert.True(discovery.CudnnAvailable);
        Assert.Equal(Path.GetFullPath(runtimeDir), discovery.CudnnDirectory);
        Assert.Empty(discovery.MissingCudnnDlls);
    }

    [Fact]
    public void Discover_finds_cudnn9_on_path_when_app_and_runtime_dirs_are_empty()
    {
        using var temp = new TempDirectory();
        string appDir = temp.Combine("app");
        string pathDir = temp.Combine("cudnn-path");
        Directory.CreateDirectory(appDir);
        CreateDlls(pathDir, CudaRuntimeBootstrap.RequiredCudnn9Dlls);

        CudaRuntimeDiscovery discovery = CudaRuntimeBootstrap.Discover(
            new CudaDiscoveryEnvironment(appDir, temp.Path, null, pathDir, null));

        Assert.Equal(Path.GetFullPath(pathDir), discovery.CudnnDirectory);
    }

    [Fact]
    public void Discover_finds_cudnn9_under_program_files_nvidia_tree()
    {
        using var temp = new TempDirectory();
        string appDir = temp.Combine("app");
        Directory.CreateDirectory(appDir);
        string programFiles = temp.Combine("Program Files");
        string cudnnBin = Path.Combine(programFiles, "NVIDIA", "CUDNN", "v9.29", "bin", "x64");
        CreateDlls(cudnnBin, CudaRuntimeBootstrap.RequiredCudnn9Dlls);

        CudaRuntimeDiscovery discovery = CudaRuntimeBootstrap.Discover(
            new CudaDiscoveryEnvironment(appDir, null, null, null, programFiles));

        Assert.Equal(Path.GetFullPath(cudnnBin), discovery.CudnnDirectory);
    }

    [Fact]
    public void Discover_reports_missing_dlls_when_nothing_is_installed()
    {
        using var temp = new TempDirectory();
        string appDir = temp.Combine("app");
        Directory.CreateDirectory(appDir);

        CudaRuntimeDiscovery discovery = CudaRuntimeBootstrap.Discover(
            new CudaDiscoveryEnvironment(appDir, temp.Path, null, null, null));

        Assert.False(discovery.CudaAvailable);
        Assert.False(discovery.CudnnAvailable);
        Assert.False(discovery.Complete);
        Assert.Null(discovery.CudaDirectory);
        Assert.Null(discovery.CudnnDirectory);
        Assert.Equal(CudaRuntimeBootstrap.RequiredCuda13Dlls, discovery.MissingCudaDlls);
        Assert.Equal(CudaRuntimeBootstrap.RequiredCudnn9Dlls, discovery.MissingCudnnDlls);
        Assert.Contains(Path.GetFullPath(appDir), discovery.CudaSearchDirectories);
    }

    [Theory]
    [InlineData("cpu", "cpu", false)]
    [InlineData("cuda", "cpu", true)]
    [InlineData("cpu", "cuda", true)]
    [InlineData("cuda", "cuda", true)]
    [InlineData(" CUDA ", "cpu", true)]
    public void DeviceGating_reports_whether_cuda_runtime_bootstrap_is_required(
        string sttDevice,
        string ttsDevice,
        bool expected)
    {
        Assert.Equal(expected, CudaRuntimeBootstrap.RequiresCudaRuntime(sttDevice, ttsDevice));
    }

    [Theory]
    [InlineData("cpu", false)]
    [InlineData("cuda", true)]
    [InlineData(" Cuda ", true)]
    [InlineData("mps", false)]
    public void DeviceGating_requires_cudnn9_only_for_cuda_tts(string ttsDevice, bool expected)
    {
        Assert.Equal(expected, CudaRuntimeBootstrap.RequiresCudnn9(ttsDevice));
    }

    [Fact]
    public void DeviceGating_tts_cpu_never_requests_cudnn9_even_when_stt_uses_cuda()
    {
        Assert.True(CudaRuntimeBootstrap.RequiresCudaRuntime("cuda", "cpu"));
        Assert.False(CudaRuntimeBootstrap.RequiresCudnn9("cpu"));
        Assert.False(CudaRuntimeBootstrap.RequiresCudaRuntime("cpu", "cpu"));
        Assert.False(CudaRuntimeBootstrap.RequiresCudnn9("cpu"));
    }

    [Fact]
    public void HasCuda13Dlls_and_HasCudnn9Dlls_require_every_expected_dll()
    {
        using var temp = new TempDirectory();
        string dir = temp.Combine("native");
        CreateDlls(dir, CudaRuntimeBootstrap.RequiredCuda13Dlls);
        CreateDlls(dir, CudaRuntimeBootstrap.RequiredCudnn9Dlls);

        Assert.True(CudaRuntimeBootstrap.HasCuda13Dlls(dir));
        Assert.True(CudaRuntimeBootstrap.HasCudnn9Dlls(dir));

        File.Delete(Path.Combine(dir, CudaRuntimeBootstrap.CublasLtDll));
        File.Delete(Path.Combine(dir, CudaRuntimeBootstrap.CudnnDll));
        Assert.False(CudaRuntimeBootstrap.HasCuda13Dlls(dir));
        Assert.False(CudaRuntimeBootstrap.HasCudnn9Dlls(dir));
        Assert.False(CudaRuntimeBootstrap.HasCuda13Dlls(temp.Combine("missing")));
        Assert.False(CudaRuntimeBootstrap.HasCudnn9Dlls(temp.Combine("missing")));
    }

    [Fact]
    public async Task InstallCudnn9ArchiveAsync_concurrent_runs_share_target_without_collision()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine("runtime");
        string target = Path.Combine(root, "cudnn9-cuda13");
        byte[] archive = BuildCudnnArchive(CudaRuntimeBootstrap.RequiredCudnn9Dlls);
        var handler = new BarrierResponseHandler(2, _ => archive);
        using var client = new HttpClient(handler);
        var logger = new TestListLogger();

        await Task.WhenAll(
            CudaRuntimeBootstrap.InstallCudnn9ArchiveAsync(target, null, client, logger, CancellationToken.None),
            CudaRuntimeBootstrap.InstallCudnn9ArchiveAsync(target, null, client, logger, CancellationToken.None));

        Assert.True(CudaRuntimeBootstrap.HasCudnn9Dlls(target));
        Assert.Equal(2, handler.Requests);
        Assert.Empty(Directory.GetFiles(root, "*.part"));
        Assert.Empty(Directory.GetDirectories(root, "cudnn9-cuda13.tmp-*"));
    }

    [Fact]
    public async Task InstallCudnn9ArchiveAsync_cancellation_aborts_hung_download_and_cleans_temp_files()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine("runtime");
        string target = Path.Combine(root, "cudnn9-cuda13");
        var handler = new CancellationProbeHandler();
        using var client = new HttpClient(handler);
        var logger = new TestListLogger();
        using var cts = new CancellationTokenSource();

        Task install = CudaRuntimeBootstrap.InstallCudnn9ArchiveAsync(target, null, client, logger, cts.Token);
        await handler.Started.WaitAsync(SlowCiTimeout);
        Assert.NotEmpty(Directory.GetFiles(root, "*.part"));
        cts.Cancel();

        OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => install.WaitAsync(SlowCiTimeout));
        Assert.Equal(cts.Token, handler.ObservedToken);
        Assert.True(handler.ObservedCancellation);
        Assert.Equal(handler.ObservedToken, error.CancellationToken);
        Assert.True(error.CancellationToken.IsCancellationRequested);
        Assert.Empty(Directory.GetFiles(root, "*.part"));
        Assert.Empty(Directory.GetDirectories(root, "cudnn9-cuda13.tmp-*"));
    }

    private sealed class CancellationProbeHandler : HttpMessageHandler
    {
        private readonly CancellationProbeStream _stream = new();

        public Task Started => _stream.Started;

        public CancellationToken ObservedToken => _stream.ObservedToken;

        public bool ObservedCancellation => _stream.ObservedCancellation;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(_stream),
            };
            return Task.FromResult(response);
        }
    }

    private static void CreateDlls(string directory, IEnumerable<string> names)
    {
        Directory.CreateDirectory(directory);
        foreach (string name in names)
        {
            File.WriteAllBytes(Path.Combine(directory, name), [0x4d, 0x5a]);
        }
    }
    private static byte[] BuildCudnnArchive(IEnumerable<string> dllNames)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string name in dllNames)
            {
                ZipArchiveEntry entry = archive.CreateEntry("cudnn/bin/" + name);
                using Stream entryStream = entry.Open();
                entryStream.Write([0x4d, 0x5a]);
            }
        }

        return stream.ToArray();
    }

}
