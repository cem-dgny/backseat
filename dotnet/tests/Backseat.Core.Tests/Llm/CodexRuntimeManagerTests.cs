using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.State;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class CodexRuntimeManagerTests
{
    private sealed record ArchiveEntrySpec(
        string Name,
        byte[] Content,
        TarEntryType Type = TarEntryType.RegularFile,
        string? LinkName = null);

    private sealed record ProcessCall(string ExecutablePath, IReadOnlyList<string> Arguments);

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        private readonly object _gate = new();

        public List<T> Values { get; } = [];

        public void Report(T value)
        {
            lock (_gate)
            {
                Values.Add(value);
            }
        }
    }

    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;
        private int _requestCount;

        public FakeHttpMessageHandler(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        public int RequestCount
        {
            get
            {
                lock (_gate)
                {
                    return _requestCount;
                }
            }
        }

        public Uri? LastRequestUri { get; private set; }

        public string LastUserAgent { get; private set; } = string.Empty;

        public string LastAccept { get; private set; } = string.Empty;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _requestCount++;
                LastRequestUri = request.RequestUri;
                LastUserAgent = request.Headers.UserAgent.ToString();
                LastAccept = string.Join(
                    ",",
                    request.Headers.Accept.Select(item => item.MediaType ?? string.Empty));
            }

            return _handler(request, cancellationToken);
        }
    }

    private sealed class FakeProcessRunner : ICodexProcessRunner
    {
        private readonly object _gate = new();

        public List<ProcessCall> Calls { get; } = [];

        public Func<
            string,
            IReadOnlyList<string>,
            TimeSpan,
            Action<string>?,
            Action<string>?,
            CancellationToken,
            Task<CodexProcessResult>> Handler { get; set; }
            = (_, _, _, _, _, _) => Task.FromResult(Ok());

        public Task<CodexProcessResult> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            Action<string>? onOutputLine = null,
            Action<string>? onErrorLine = null,
            CancellationToken ct = default)
        {
            lock (_gate)
            {
                Calls.Add(new ProcessCall(executablePath, [.. arguments]));
            }

            return Handler(executablePath, arguments, timeout, onOutputLine, onErrorLine, ct);
        }
    }

    private sealed class GatedDownloadStream : Stream
    {
        private readonly byte[] _prefix;
        private readonly TaskCompletionSource _started;
        private int _position;

        public GatedDownloadStream(byte[] prefix, TaskCompletionSource started)
        {
            _prefix = prefix;
            _started = started;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
            => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (_position < _prefix.Length)
            {
                int take = Math.Min(buffer.Length, _prefix.Length - _position);
                _prefix.AsMemory(_position, take).CopyTo(buffer);
                _position += take;
                _started.TrySetResult();
                return take;
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin)
            => throw new NotSupportedException();

        public override void SetLength(long value)
            => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
            => throw new NotSupportedException();
    }

    private static CodexProcessResult Ok(string stdout = "", string stderr = "")
        => new(0, stdout, stderr, TimedOut: false, Canceled: false);

    private static CodexProcessResult Exit(int exitCode, string stdout = "", string stderr = "")
        => new(exitCode, stdout, stderr, TimedOut: false, Canceled: false);

    private static string Sha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static byte[] BuildArchive(params ArchiveEntrySpec[] entries)
    {
        using var memory = new MemoryStream();
        using (var gzip = new GZipStream(memory, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (ArchiveEntrySpec spec in entries)
            {
                TarEntry entry;
                if (spec.Type == TarEntryType.Directory)
                {
                    entry = new PaxTarEntry(TarEntryType.Directory, spec.Name);
                }
                else if (spec.Type == TarEntryType.SymbolicLink)
                {
                    entry = new PaxTarEntry(TarEntryType.SymbolicLink, spec.Name)
                    {
                        LinkName = spec.LinkName ?? "target",
                    };
                }
                else
                {
                    entry = new PaxTarEntry(TarEntryType.RegularFile, spec.Name)
                    {
                        DataStream = new MemoryStream(spec.Content, writable: false),
                    };
                }

                writer.WriteEntry(entry);
            }
        }

        return memory.ToArray();
    }

    private static byte[] BuildArchive(string entryName, byte[] executableBytes)
        => BuildArchive(new ArchiveEntrySpec(entryName, executableBytes));

    private static CodexReleaseArtifact Release(
        byte[] archive,
        byte[] executable,
        string tag = CodexRuntimeManifest.Tag)
        => new(
            tag,
            CodexRuntimeManifest.AssetName,
            new Uri(CodexRuntimeManifest.DownloadUrl, UriKind.Absolute),
            archive.Length,
            Sha256Hex(archive),
            Sha256Hex(executable),
            executable.Length);

    private static HttpResponseMessage BytesResponse(byte[] data)
    {
        var content = new ByteArrayContent(data);
        content.Headers.ContentLength = data.Length;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage JsonResponse(string json)
    {
        var content = new StringContent(json, Encoding.UTF8, "application/json");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static CodexBinaryLocator IsolatedLocator(string runtimeDirectory)
        => new(
            managedDirectory: runtimeDirectory,
            environment: new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
            isWindows: true,
            systemResolver: (_, _) => null,
            metadataVersionReader: _ => null);

    private static (CodexRuntimeManager Manager, string RuntimeDirectory) CreateInstallManager(
        TempDirectory temp,
        HttpClient httpClient,
        FakeProcessRunner runner,
        CodexReleaseArtifact release,
        Func<string, long>? freeSpaceProbe = null,
        string runtimeSubdir = "runtime")
    {
        string runtimeDirectory = temp.Combine(runtimeSubdir);
        Directory.CreateDirectory(runtimeDirectory);
        var manager = new CodexRuntimeManager(
            runtimeDirectory: runtimeDirectory,
            httpClient: httpClient,
            processRunner: runner,
            pinnedRelease: release,
            binaryLocator: IsolatedLocator(runtimeDirectory),
            freeSpaceProbe: freeSpaceProbe ?? (_ => long.MaxValue));
        return (manager, runtimeDirectory);
    }

    private static (CodexRuntimeManager Manager, string RuntimeDirectory) CreateAuthManager(
        TempDirectory temp,
        FakeProcessRunner runner,
        HttpClient? httpClient = null)
    {
        string runtimeDirectory = temp.Combine("runtime");
        Directory.CreateDirectory(runtimeDirectory);
        File.WriteAllText(Path.Combine(runtimeDirectory, "codex.exe"), "stub");
        var manager = new CodexRuntimeManager(
            runtimeDirectory: runtimeDirectory,
            httpClient: httpClient,
            processRunner: runner,
            binaryLocator: IsolatedLocator(runtimeDirectory),
            freeSpaceProbe: _ => long.MaxValue);
        return (manager, runtimeDirectory);
    }

    [Fact]
    public void Manifest_pins_official_release_metadata()
    {
        CodexReleaseArtifact pinned = CodexRuntimeManifest.PinnedRelease;

        Assert.Equal("rust-v0.180.0", CodexRuntimeManifest.Tag);
        Assert.Equal("codex-x86_64-pc-windows-msvc.exe.tar.gz", CodexRuntimeManifest.AssetName);
        Assert.Equal(139_403_122L, CodexRuntimeManifest.AssetSizeBytes);
        Assert.Equal(
            "8ca51234e167abcb26fcb94dddfef4d5a6f643d5c532aef8e395b72031f6a91e",
            CodexRuntimeManifest.AssetSha256);
        Assert.Equal(
            "1ced3037c27ab68bd7e53e7ef5801293fea743ec7474b6318d2788c8d0bbf9a2",
            CodexRuntimeManifest.BinarySha256);
        Assert.Equal(
            "https://api.github.com/repos/openai/codex/releases/latest",
            CodexRuntimeManifest.LatestReleaseApiUrl);
        Assert.Equal("rust-v0.180.0", pinned.Tag);
        Assert.Equal(CodexRuntimeManifest.AssetName, pinned.AssetName);
        Assert.Equal(CodexRuntimeManifest.AssetSizeBytes, pinned.SizeBytes);
        Assert.Equal(CodexRuntimeManifest.AssetSha256, pinned.Sha256);
        Assert.Equal(CodexRuntimeManifest.BinarySha256, pinned.BinarySha256);
        Assert.Equal(CodexRuntimeManifest.BinarySizeBytes, pinned.BinarySizeBytes);
        Assert.Equal("Apache-2.0", pinned.License);
        Assert.True(CodexRuntimeManifest.IsAllowedDownloadHost(pinned.DownloadUrl));
        Assert.True(CodexRuntimeManifest.IsAllowedDownloadHost(
            new Uri("https://objects.githubusercontent.com/some/path")));
        Assert.False(CodexRuntimeManifest.IsAllowedDownloadHost(
            new Uri("http://github.com/openai/codex/releases/download/x")));
        Assert.False(CodexRuntimeManifest.IsAllowedDownloadHost(
            new Uri("https://evil.example/codex.tar.gz")));
    }

    [Fact]
    public async Task Install_downloads_verifies_extracts_swaps_and_writes_metadata()
    {
        using var temp = new TempDirectory();
        byte[] executableBytes = Encoding.UTF8.GetBytes("fake codex executable bytes");
        byte[] archive = BuildArchive("codex-x86_64-pc-windows-msvc.exe", executableBytes);
        CodexReleaseArtifact release = Release(archive, executableBytes);
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(BytesResponse(archive)));
        using var httpClient = new HttpClient(handler);
        var runner = new FakeProcessRunner();
        (CodexRuntimeManager manager, string runtimeDir) = CreateInstallManager(
            temp,
            httpClient,
            runner,
            release);
        var progress = new RecordingProgress<CodexDownloadProgress>();

        CodexRuntimeStatus status = await manager.InstallOrUpdateAsync(progress);

        Assert.Equal(CodexRuntimeInstallState.Installed, status.InstallState);
        Assert.True(status.IsInstalled);
        Assert.Equal("managed", status.Source);
        Assert.True(status.IsManaged);
        Assert.Equal(Path.Combine(runtimeDir, "codex.exe"), status.BinaryPath);
        CodexInstalledVersionMetadata installed = Assert.IsType<CodexInstalledVersionMetadata>(
            status.InstalledVersion);
        Assert.Equal(release.Tag, installed.Tag);
        Assert.Equal(release.AssetName, installed.AssetName);
        Assert.Equal(release.Sha256, installed.AssetSha256);
        Assert.Equal(release.BinarySha256, installed.BinarySha256);
        Assert.Equal(executableBytes.Length, installed.BinaryBytes);
        Assert.Equal("openai/codex", installed.Source);
        Assert.Equal(release.Tag, status.InstalledTag);

        string exePath = Path.Combine(runtimeDir, "codex.exe");
        Assert.Equal(executableBytes, File.ReadAllBytes(exePath));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "download.part")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe.new")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe.old")));

        string metadataPath = Path.Combine(runtimeDir, "version.json");
        Assert.True(File.Exists(metadataPath));
        string metadataJson = File.ReadAllText(metadataPath);
        Assert.Contains("\"asset_sha256\"", metadataJson, StringComparison.Ordinal);
        Assert.Contains("\"installed_at_utc\"", metadataJson, StringComparison.Ordinal);
        Assert.Contains("\"source\": \"openai/codex\"", metadataJson, StringComparison.Ordinal);

        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(release.DownloadUrl, handler.LastRequestUri);
        ProcessCall smokeCall = Assert.Single(runner.Calls);
        Assert.Equal(exePath, smokeCall.ExecutablePath);
        Assert.Equal(["--version"], smokeCall.Arguments.ToArray());

        Assert.Contains(progress.Values, item => item.Phase == CodexDownloadPhase.Preparing);
        Assert.Contains(progress.Values, item => item.Phase == CodexDownloadPhase.Downloading);
        Assert.Contains(progress.Values, item => item.Phase == CodexDownloadPhase.Verifying);
        Assert.Contains(progress.Values, item => item.Phase == CodexDownloadPhase.Extracting);
        Assert.Contains(progress.Values, item => item.Phase == CodexDownloadPhase.Installing);
        CodexDownloadProgress finalProgress = progress.Values[^1];
        Assert.Equal(CodexDownloadPhase.Completed, finalProgress.Phase);
        Assert.Equal(1.0, finalProgress.Fraction);
        Assert.Equal(release.SizeBytes, finalProgress.BytesReceived);

        CodexRuntimeStatus second = await manager.InstallOrUpdateAsync();
        Assert.Equal(CodexRuntimeInstallState.Installed, second.InstallState);
        Assert.Equal(1, handler.RequestCount);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task Install_rejects_sha256_mismatch_without_extracting()
    {
        using var temp = new TempDirectory();
        byte[] executableBytes = Encoding.UTF8.GetBytes("fake codex executable bytes");
        byte[] archive = BuildArchive("codex.exe", executableBytes);
        CodexReleaseArtifact release = Release(archive, executableBytes) with
        {
            Sha256 = new string('0', 64),
        };
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(BytesResponse(archive)));
        using var httpClient = new HttpClient(handler);
        var runner = new FakeProcessRunner();
        (CodexRuntimeManager manager, string runtimeDir) = CreateInstallManager(
            temp,
            httpClient,
            runner,
            release);
        var progress = new RecordingProgress<CodexDownloadProgress>();

        CodexRuntimeStatus status = await manager.InstallOrUpdateAsync(progress);

        Assert.Equal(CodexRuntimeInstallState.Failed, status.InstallState);
        Assert.Equal(CodexRuntimeErrorCodes.Sha256Mismatch, status.ErrorCode);
        Assert.Contains("checksum", status.FriendlyHint, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "version.json")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "download.part")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe.new")));
        Assert.Empty(runner.Calls);
        Assert.DoesNotContain(progress.Values, item => item.Phase == CodexDownloadPhase.Extracting);
    }

    [Fact]
    public async Task Install_rejects_tar_slip_path_traversal_and_keeps_existing_install()
    {
        using var temp = new TempDirectory();
        byte[] oldBytes = Encoding.UTF8.GetBytes("old working codex");
        byte[] newBytes = Encoding.UTF8.GetBytes("new codex");
        byte[] archive = BuildArchive(
            new ArchiveEntrySpec("codex.exe", newBytes),
            new ArchiveEntrySpec("../escape.exe", Encoding.UTF8.GetBytes("evil")));
        CodexReleaseArtifact release = Release(archive, newBytes);
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(BytesResponse(archive)));
        using var httpClient = new HttpClient(handler);
        var runner = new FakeProcessRunner();
        (CodexRuntimeManager manager, string runtimeDir) = CreateInstallManager(
            temp,
            httpClient,
            runner,
            release);
        string exePath = Path.Combine(runtimeDir, "codex.exe");
        File.WriteAllBytes(exePath, oldBytes);

        CodexRuntimeStatus status = await manager.InstallOrUpdateAsync();

        Assert.Equal(CodexRuntimeInstallState.Failed, status.InstallState);
        Assert.Equal(CodexRuntimeErrorCodes.ExtractFailed, status.ErrorCode);
        Assert.Contains("safety", status.FriendlyHint, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(oldBytes, File.ReadAllBytes(exePath));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "escape.exe")));
        Assert.False(File.Exists(Path.Combine(temp.Root, "escape.exe")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "download.part")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe.new")));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Install_rejects_archive_symlink_entries()
    {
        using var temp = new TempDirectory();
        byte[] newBytes = Encoding.UTF8.GetBytes("new codex");
        byte[] archive = BuildArchive(
            new ArchiveEntrySpec("codex.exe", [], TarEntryType.SymbolicLink, "C:\\Windows\\System32\\calc.exe"),
            new ArchiveEntrySpec("codex-real.exe", newBytes));
        CodexReleaseArtifact release = Release(archive, newBytes);
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(BytesResponse(archive)));
        using var httpClient = new HttpClient(handler);
        var runner = new FakeProcessRunner();
        (CodexRuntimeManager manager, string runtimeDir) = CreateInstallManager(
            temp,
            httpClient,
            runner,
            release);

        CodexRuntimeStatus status = await manager.InstallOrUpdateAsync();

        Assert.Equal(CodexRuntimeInstallState.Failed, status.InstallState);
        Assert.Equal(CodexRuntimeErrorCodes.ExtractFailed, status.ErrorCode);
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe.new")));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Install_rolls_back_existing_executable_when_smoke_check_reports_missing_vcruntime()
    {
        using var temp = new TempDirectory();
        byte[] oldBytes = Encoding.UTF8.GetBytes("old working codex");
        byte[] newBytes = Encoding.UTF8.GetBytes("new codex");
        byte[] archive = BuildArchive("codex.exe", newBytes);
        CodexReleaseArtifact release = Release(archive, newBytes);
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(BytesResponse(archive)));
        using var httpClient = new HttpClient(handler);
        var runner = new FakeProcessRunner
        {
            Handler = (_, arguments, _, _, _, _) =>
            {
                if (arguments.Count == 1 && arguments[0] == "--version")
                {
                    return Task.FromResult(Exit(
                        unchecked((int)0xC0000135),
                        stderr: "VCRUNTIME140.dll not found"));
                }

                return Task.FromResult(Ok());
            },
        };
        (CodexRuntimeManager manager, string runtimeDir) = CreateInstallManager(
            temp,
            httpClient,
            runner,
            release);
        string exePath = Path.Combine(runtimeDir, "codex.exe");
        string metadataPath = Path.Combine(runtimeDir, "version.json");
        File.WriteAllBytes(exePath, oldBytes);
        string oldMetadata = JsonSerializer.Serialize(new CodexInstalledVersionMetadata
        {
            Tag = "rust-v0.179.0",
            AssetName = CodexRuntimeManifest.AssetName,
            AssetSha256 = "old-asset-sha",
            BinarySha256 = Sha256Hex(oldBytes),
            BinaryBytes = oldBytes.Length,
            InstalledAtUtc = DateTimeOffset.UtcNow,
            Source = "openai/codex",
        });
        File.WriteAllText(metadataPath, oldMetadata);

        CodexRuntimeStatus status = await manager.InstallOrUpdateAsync();

        Assert.Equal(CodexRuntimeInstallState.Failed, status.InstallState);
        Assert.Equal(CodexRuntimeErrorCodes.MissingRuntimeDll, status.ErrorCode);
        Assert.Contains("system component", status.FriendlyHint, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(oldBytes, File.ReadAllBytes(exePath));
        Assert.Equal(oldMetadata, File.ReadAllText(metadataPath));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe.old")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe.new")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "download.part")));
    }

    [Fact]
    public async Task Install_cancel_cleans_partial_files_and_preserves_existing_executable()
    {
        using var temp = new TempDirectory();
        byte[] oldBytes = Encoding.UTF8.GetBytes("old working codex");
        byte[] archive = new byte[64 * 1024];
        Array.Fill(archive, (byte)0x5A);
        CodexReleaseArtifact release = Release(archive, Encoding.UTF8.GetBytes("new codex"));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var stream = new GatedDownloadStream([1, 2, 3, 4], started);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(stream),
            });
        });
        using var httpClient = new HttpClient(handler);
        var runner = new FakeProcessRunner();
        (CodexRuntimeManager manager, string runtimeDir) = CreateInstallManager(
            temp,
            httpClient,
            runner,
            release);
        string exePath = Path.Combine(runtimeDir, "codex.exe");
        File.WriteAllBytes(exePath, oldBytes);

        Task<CodexRuntimeStatus> install = manager.InstallOrUpdateAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        manager.CancelActiveDownload();
        CodexRuntimeStatus status = await install.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(CodexRuntimeInstallState.Cancelled, status.InstallState);
        Assert.Equal(CodexRuntimeErrorCodes.Cancelled, status.ErrorCode);
        Assert.Equal("Setup cancelled. Nothing was changed.", status.FriendlyHint);
        Assert.Equal(oldBytes, File.ReadAllBytes(exePath));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "download.part")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe.new")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe.old")));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Install_enforces_single_flight_download()
    {
        using var temp = new TempDirectory();
        byte[] executableBytes = Encoding.UTF8.GetBytes("fake codex executable bytes");
        byte[] archive = BuildArchive("codex.exe", executableBytes);
        CodexReleaseArtifact release = Release(archive, executableBytes);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            started.TrySetResult();
            await gate.Task.WaitAsync(ct).ConfigureAwait(false);
            return BytesResponse(archive);
        });
        using var httpClient = new HttpClient(handler);
        var runner = new FakeProcessRunner();
        (CodexRuntimeManager manager, string _) = CreateInstallManager(
            temp,
            httpClient,
            runner,
            release);

        Task<CodexRuntimeStatus> first = manager.InstallOrUpdateAsync();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task<CodexRuntimeStatus> second = manager.InstallOrUpdateAsync();
            // The second install queues on the held single-flight gate before
            // this synchronous assertion, so no download or runner call can start.
            Assert.Equal(1, handler.RequestCount);
            Assert.False(second.IsCompleted);

            gate.TrySetResult();
            CodexRuntimeStatus[] results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.All(results, item => Assert.Equal(CodexRuntimeInstallState.Installed, item.InstallState));
            Assert.Equal(1, handler.RequestCount);
            Assert.Single(runner.Calls);
        }
        finally
        {
            gate.TrySetResult();
        }
    }

    [Fact]
    public async Task Install_low_disk_space_maps_friendly_error_without_download()
    {
        using var temp = new TempDirectory();
        byte[] executableBytes = Encoding.UTF8.GetBytes("fake codex executable bytes");
        byte[] archive = BuildArchive("codex.exe", executableBytes);
        CodexReleaseArtifact release = Release(archive, executableBytes);
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(BytesResponse(archive)));
        using var httpClient = new HttpClient(handler);
        var runner = new FakeProcessRunner();
        (CodexRuntimeManager manager, string runtimeDir) = CreateInstallManager(
            temp,
            httpClient,
            runner,
            release,
            freeSpaceProbe: _ => 1024);

        CodexRuntimeStatus status = await manager.InstallOrUpdateAsync();

        Assert.Equal(CodexRuntimeInstallState.Failed, status.InstallState);
        Assert.Equal(CodexRuntimeErrorCodes.LowDiskSpace, status.ErrorCode);
        Assert.Contains("700 MB", status.FriendlyHint, StringComparison.Ordinal);
        Assert.Equal(0, handler.RequestCount);
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe")));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Install_network_failure_maps_to_friendly_offline_error()
    {
        using var temp = new TempDirectory();
        byte[] executableBytes = Encoding.UTF8.GetBytes("fake codex executable bytes");
        byte[] archive = BuildArchive("codex.exe", executableBytes);
        CodexReleaseArtifact release = Release(archive, executableBytes);
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("No such host is known")));
        using var httpClient = new HttpClient(handler);
        var runner = new FakeProcessRunner();
        (CodexRuntimeManager manager, string runtimeDir) = CreateInstallManager(
            temp,
            httpClient,
            runner,
            release);

        CodexRuntimeStatus status = await manager.InstallOrUpdateAsync();

        Assert.Equal(CodexRuntimeInstallState.Failed, status.InstallState);
        Assert.Equal(CodexRuntimeErrorCodes.NetworkOffline, status.ErrorCode);
        Assert.Contains("internet connection", status.FriendlyHint, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(runtimeDir, "codex.exe")));
        Assert.False(File.Exists(Path.Combine(runtimeDir, "download.part")));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Get_status_reports_managed_install_metadata_and_login_state()
    {
        using var temp = new TempDirectory();
        string runtimeDir = temp.Combine("runtime");
        Directory.CreateDirectory(runtimeDir);
        byte[] executableBytes = Encoding.UTF8.GetBytes("fake codex executable bytes");
        File.WriteAllBytes(Path.Combine(runtimeDir, "codex.exe"), executableBytes);
        var metadata = new CodexInstalledVersionMetadata
        {
            Tag = CodexRuntimeManifest.Tag,
            AssetName = CodexRuntimeManifest.AssetName,
            AssetSha256 = CodexRuntimeManifest.AssetSha256,
            BinarySha256 = Sha256Hex(executableBytes),
            BinaryBytes = executableBytes.Length,
            InstalledAtUtc = DateTimeOffset.UtcNow,
            Source = "openai/codex",
        };
        File.WriteAllText(
            Path.Combine(runtimeDir, "version.json"),
            JsonSerializer.Serialize(metadata));
        var runner = new FakeProcessRunner
        {
            Handler = (_, arguments, _, _, _, _) =>
                Task.FromResult(
                    arguments.Count == 2 && arguments[0] == "login" && arguments[1] == "status"
                        ? Ok("Logged in with ChatGPT")
                        : Exit(1)),
        };
        var manager = new CodexRuntimeManager(
            runtimeDirectory: runtimeDir,
            processRunner: runner,
            binaryLocator: IsolatedLocator(runtimeDir),
            freeSpaceProbe: _ => long.MaxValue);

        CodexRuntimeStatus status = await manager.GetStatusAsync();

        Assert.Equal(CodexRuntimeInstallState.Installed, status.InstallState);
        Assert.True(status.IsInstalled);
        Assert.Equal("managed", status.Source);
        Assert.Equal(Path.Combine(runtimeDir, "codex.exe"), status.BinaryPath);
        Assert.Equal(CodexRuntimeManifest.Tag, status.InstalledVersion?.Tag);
        Assert.Equal(CodexAuthState.SignedIn, status.AuthState);
        Assert.Equal("Signed in with ChatGPT.", status.AuthSummary);
        Assert.Null(status.ErrorCode);
        Assert.False(status.UpdateAvailable);
    }

    [Fact]
    public async Task Get_status_returns_not_installed_when_no_binary_exists()
    {
        using var temp = new TempDirectory();
        string runtimeDir = temp.Combine("missing-runtime");
        var runner = new FakeProcessRunner();
        var manager = new CodexRuntimeManager(
            runtimeDirectory: runtimeDir,
            processRunner: runner,
            binaryLocator: IsolatedLocator(runtimeDir),
            freeSpaceProbe: _ => long.MaxValue);

        CodexRuntimeStatus status = await manager.GetStatusAsync();

        Assert.Equal(CodexRuntimeInstallState.NotInstalled, status.InstallState);
        Assert.False(status.IsInstalled);
        Assert.Equal("none", status.Source);
        Assert.Equal(CodexAuthState.NotInstalled, status.AuthState);
        Assert.Equal(CodexRuntimeErrorCodes.NotInstalled, status.ErrorCode);
        Assert.Empty(runner.Calls);
        Assert.Null(manager.ResolveExecutablePath());
    }

    [Fact]
    public async Task Browser_login_success_runs_official_login_command()
    {
        using var temp = new TempDirectory();
        var runner = new FakeProcessRunner
        {
            Handler = (_, arguments, _, _, _, _) =>
                Task.FromResult(
                    arguments.Count == 1 && arguments[0] == "login"
                        ? Ok("Successfully logged in")
                        : Exit(1)),
        };
        (CodexRuntimeManager manager, string runtimeDir) = CreateAuthManager(temp, runner);

        CodexLoginResult result = await manager.StartBrowserLoginAsync();

        Assert.True(result.Success);
        Assert.Equal(CodexAuthState.SignedIn, result.AuthState);
        Assert.Equal("Signed in with ChatGPT.", result.Summary);
        Assert.False(result.Cancelled);
        ProcessCall call = Assert.Single(runner.Calls);
        Assert.Equal(Path.Combine(runtimeDir, "codex.exe"), call.ExecutablePath);
        Assert.Equal(["login"], call.Arguments.ToArray());
    }

    [Theory]
    [InlineData(
        "Error: You need to upgrade to ChatGPT Plus to use Codex.",
        CodexRuntimeErrorCodes.PlanIneligible,
        "Plus, Pro, Team, or Enterprise")]
    [InlineData(
        "Error: Please contact your admin to enable Codex for your workspace.",
        CodexRuntimeErrorCodes.WorkspaceAdminDisabled,
        "workspace admin")]
    [InlineData(
        "error: failed to bind 127.0.0.1:1455 (os error 10013)",
        CodexRuntimeErrorCodes.CallbackBlocked,
        "browser sign-in redirect")]
    [InlineData(
        "Operation did not complete successfully because the file contains a virus.",
        CodexRuntimeErrorCodes.AntivirusBlocked,
        "antivirus")]
    [InlineData(
        "error: VCRUNTIME140.dll not found",
        CodexRuntimeErrorCodes.MissingRuntimeDll,
        "system component")]
    public async Task Browser_login_maps_known_failures_to_friendly_errors(
        string stderr,
        string expectedErrorCode,
        string expectedSummaryFragment)
    {
        using var temp = new TempDirectory();
        var runner = new FakeProcessRunner
        {
            Handler = (_, _, _, _, _, _) => Task.FromResult(Exit(1, stderr: stderr)),
        };
        (CodexRuntimeManager manager, string _) = CreateAuthManager(temp, runner);

        CodexLoginResult result = await manager.StartBrowserLoginAsync();

        Assert.False(result.Success);
        Assert.Equal(expectedErrorCode, result.ErrorCode);
        Assert.Contains(expectedSummaryFragment, result.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(result.FriendlyHint);
    }

    [Fact]
    public async Task Browser_login_maps_vcruntime_exit_code_across_process_launch()
    {
        using var temp = new TempDirectory();
        var runner = new FakeProcessRunner
        {
            Handler = (_, _, _, _, _, _) => Task.FromResult(Exit(unchecked((int)0xC0000135))),
        };
        (CodexRuntimeManager manager, string _) = CreateAuthManager(temp, runner);

        CodexLoginResult result = await manager.StartBrowserLoginAsync();

        Assert.False(result.Success);
        Assert.Equal(CodexRuntimeErrorCodes.MissingRuntimeDll, result.ErrorCode);
        Assert.Contains("Visual C++", result.FriendlyHint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Browser_login_timeout_maps_to_callback_blocked_and_device_auth_hint()
    {
        using var temp = new TempDirectory();
        var runner = new FakeProcessRunner
        {
            Handler = (_, _, _, _, _, _) => Task.FromResult(
                new CodexProcessResult(-1, string.Empty, string.Empty, TimedOut: true, Canceled: false)),
        };
        (CodexRuntimeManager manager, string _) = CreateAuthManager(temp, runner);

        CodexLoginResult result = await manager.StartBrowserLoginAsync();

        Assert.False(result.Success);
        Assert.Equal(CodexRuntimeErrorCodes.CallbackBlocked, result.ErrorCode);
        Assert.Contains("browser sign-in redirect", result.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("one-time code", result.FriendlyHint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Browser_login_cancellation_returns_quiet_cancelled_result()
    {
        using var temp = new TempDirectory();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeProcessRunner
        {
            Handler = async (_, _, _, _, _, ct) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                return Ok();
            },
        };
        (CodexRuntimeManager manager, string _) = CreateAuthManager(temp, runner);
        using var cts = new CancellationTokenSource();

        Task<CodexLoginResult> login = manager.StartBrowserLoginAsync(cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        CodexLoginResult result = await login.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(result.Success);
        Assert.True(result.Cancelled);
        Assert.Equal(CodexRuntimeErrorCodes.Cancelled, result.ErrorCode);
        Assert.Equal("Setup cancelled. Nothing was changed.", result.Summary);
    }

    [Fact]
    public async Task Login_commands_return_not_installed_without_executable()
    {
        using var temp = new TempDirectory();
        string runtimeDir = temp.Combine("runtime");
        var runner = new FakeProcessRunner();
        var manager = new CodexRuntimeManager(
            runtimeDirectory: runtimeDir,
            processRunner: runner,
            binaryLocator: IsolatedLocator(runtimeDir),
            freeSpaceProbe: _ => long.MaxValue);

        CodexLoginResult browser = await manager.StartBrowserLoginAsync();
        CodexLoginResult device = await manager.StartDeviceAuthLoginAsync();
        CodexLoginResult status = await manager.CheckLoginStatusAsync();
        CodexLoginResult logout = await manager.LogoutAsync();

        Assert.All(
            new[] { browser, device, status, logout },
            result =>
            {
                Assert.False(result.Success);
                Assert.Equal(CodexAuthState.NotInstalled, result.AuthState);
                Assert.Equal(CodexRuntimeErrorCodes.NotInstalled, result.ErrorCode);
            });
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Device_auth_streams_lines_and_parses_verification_url_and_code()
    {
        using var temp = new TempDirectory();
        var runner = new FakeProcessRunner
        {
            Handler = (_, arguments, _, onOutputLine, _, _) =>
            {
                Assert.Equal(["login", "--device-auth"], arguments.ToArray());
                onOutputLine?.Invoke("Follow these steps to sign in with ChatGPT:");
                onOutputLine?.Invoke("https://auth.openai.com/codex/device");
                onOutputLine?.Invoke("Enter this one-time code (expires in 15 minutes):");
                onOutputLine?.Invoke("F1E2-3A4B");
                return Task.FromResult(Ok());
            },
        };
        (CodexRuntimeManager manager, string _) = CreateAuthManager(temp, runner);
        var lines = new List<string>();

        CodexLoginResult result = await manager.StartDeviceAuthLoginAsync(lines.Add);

        Assert.True(result.Success);
        Assert.Equal(CodexAuthState.SignedIn, result.AuthState);
        Assert.Equal("https://auth.openai.com/codex/device", result.VerificationUrl);
        Assert.Equal("F1E2-3A4B", result.DeviceCode);
        Assert.Contains("https://auth.openai.com/codex/device", lines);
        Assert.Contains("F1E2-3A4B", lines);
        Assert.Contains("Follow these steps to sign in with ChatGPT:", lines);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task Device_auth_timeout_reports_expired_one_time_code()
    {
        using var temp = new TempDirectory();
        var runner = new FakeProcessRunner
        {
            Handler = (_, _, _, _, _, _) => Task.FromResult(
                new CodexProcessResult(-1, string.Empty, string.Empty, TimedOut: true, Canceled: false)),
        };
        (CodexRuntimeManager manager, string _) = CreateAuthManager(temp, runner);

        CodexLoginResult result = await manager.StartDeviceAuthLoginAsync();

        Assert.False(result.Success);
        Assert.Equal(CodexRuntimeErrorCodes.Timeout, result.ErrorCode);
        Assert.Contains("expired", result.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("one-time code", result.FriendlyHint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Login_status_maps_signed_in_modes_signed_out_and_expired_sessions()
    {
        using var temp = new TempDirectory();
        var runner = new FakeProcessRunner();
        (CodexRuntimeManager manager, string _) = CreateAuthManager(temp, runner);

        runner.Handler = (_, _, _, _, _, _) => Task.FromResult(Ok("Logged in with ChatGPT"));
        CodexLoginResult chatGpt = await manager.CheckLoginStatusAsync();
        Assert.True(chatGpt.Success);
        Assert.Equal(CodexAuthState.SignedIn, chatGpt.AuthState);
        Assert.Equal("Signed in with ChatGPT.", chatGpt.Summary);

        runner.Handler = (_, _, _, _, _, _) => Task.FromResult(Ok("Logged in using an API key"));
        CodexLoginResult apiKey = await manager.CheckLoginStatusAsync();
        Assert.True(apiKey.Success);
        Assert.Equal(CodexAuthState.SignedIn, apiKey.AuthState);
        Assert.Equal("Signed in with an OpenAI API key.", apiKey.Summary);

        runner.Handler = (_, _, _, _, _, _) => Task.FromResult(Exit(1, "Not logged in"));
        CodexLoginResult signedOut = await manager.CheckLoginStatusAsync();
        Assert.False(signedOut.Success);
        Assert.Equal(CodexAuthState.SignedOut, signedOut.AuthState);
        Assert.Equal("Not signed in yet.", signedOut.Summary);

        runner.Handler = (_, _, _, _, _, _) => Task.FromResult(Exit(1, stderr: "error: token_expired"));
        CodexLoginResult expired = await manager.CheckLoginStatusAsync();
        Assert.False(expired.Success);
        Assert.Equal(CodexAuthState.SignedOut, expired.AuthState);
        Assert.Equal(CodexRuntimeErrorCodes.SessionExpired, expired.ErrorCode);
        Assert.Contains("expired", expired.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Sign in again.", expired.FriendlyHint);

        runner.Handler = (_, _, _, _, _, _) => Task.FromResult(
            new CodexProcessResult(-1, string.Empty, string.Empty, TimedOut: true, Canceled: false));
        CodexLoginResult timedOut = await manager.CheckLoginStatusAsync();
        Assert.False(timedOut.Success);
        Assert.Equal(CodexAuthState.Error, timedOut.AuthState);
        Assert.Equal(CodexRuntimeErrorCodes.Timeout, timedOut.ErrorCode);

        Assert.Equal(5, runner.Calls.Count);
        Assert.All(
            runner.Calls,
            call => Assert.Equal(["login", "status"], call.Arguments.ToArray()));
    }

    [Fact]
    public async Task Logout_maps_success_already_signed_out_and_failure()
    {
        using var temp = new TempDirectory();
        var runner = new FakeProcessRunner();
        (CodexRuntimeManager manager, string _) = CreateAuthManager(temp, runner);

        runner.Handler = (_, _, _, _, _, _) => Task.FromResult(Ok());
        CodexLoginResult success = await manager.LogoutAsync();
        Assert.True(success.Success);
        Assert.Equal(CodexAuthState.SignedOut, success.AuthState);
        Assert.Equal("Signed out of ChatGPT.", success.Summary);

        runner.Handler = (_, _, _, _, _, _) => Task.FromResult(Exit(1, "Not logged in"));
        CodexLoginResult already = await manager.LogoutAsync();
        Assert.True(already.Success);
        Assert.Equal(CodexAuthState.SignedOut, already.AuthState);
        Assert.Equal("Already signed out.", already.Summary);

        runner.Handler = (_, _, _, _, _, _) => Task.FromResult(Exit(1, stderr: "unexpected failure"));
        CodexLoginResult failed = await manager.LogoutAsync();
        Assert.False(failed.Success);
        Assert.Equal(CodexAuthState.Error, failed.AuthState);
        Assert.Equal(CodexRuntimeErrorCodes.LogoutFailed, failed.ErrorCode);

        Assert.Equal(3, runner.Calls.Count);
        Assert.All(runner.Calls, call => Assert.Equal(["logout"], call.Arguments.ToArray()));
    }

    [Fact]
    public async Task Update_check_compares_installed_and_latest_tags()
    {
        using var temp = new TempDirectory();
        string runtimeDir = temp.Combine("runtime");
        Directory.CreateDirectory(runtimeDir);
        File.WriteAllText(
            Path.Combine(runtimeDir, "version.json"),
            JsonSerializer.Serialize(new CodexInstalledVersionMetadata
            {
                Tag = "rust-v0.180.0",
                AssetName = CodexRuntimeManifest.AssetName,
                AssetSha256 = CodexRuntimeManifest.AssetSha256,
                BinarySha256 = CodexRuntimeManifest.BinarySha256,
                BinaryBytes = CodexRuntimeManifest.BinarySizeBytes,
                InstalledAtUtc = DateTimeOffset.UtcNow,
                Source = "openai/codex",
            }));
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(JsonResponse(
            "{\"tag_name\":\"rust-v0.181.0\",\"html_url\":\"https://github.com/openai/codex/releases/tag/rust-v0.181.0\"}")));
        using var httpClient = new HttpClient(handler);
        var manager = new CodexRuntimeManager(
            runtimeDirectory: runtimeDir,
            httpClient: httpClient,
            processRunner: new FakeProcessRunner(),
            binaryLocator: IsolatedLocator(runtimeDir),
            freeSpaceProbe: _ => long.MaxValue);

        CodexUpdateCheckResult result = await manager.CheckForUpdateAsync();

        Assert.True(result.Checked);
        Assert.True(result.UpdateAvailable);
        Assert.Equal("rust-v0.180.0", result.InstalledTag);
        Assert.Equal("rust-v0.181.0", result.LatestTag);
        Assert.Equal("0.180.0", result.InstalledVersion);
        Assert.Equal("0.181.0", result.LatestVersion);
        Assert.Equal("https://github.com/openai/codex/releases/tag/rust-v0.181.0", result.ReleaseUrl);
        Assert.Equal(CodexRuntimeManifest.LatestReleaseApiUrl, handler.LastRequestUri?.ToString());
        Assert.Contains("Backseat/1.0", handler.LastUserAgent, StringComparison.Ordinal);
        Assert.Contains("application/vnd.github+json", handler.LastAccept, StringComparison.Ordinal);

        handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(JsonResponse(
            "{\"tag_name\":\"rust-v0.180.0\",\"html_url\":\"https://github.com/openai/codex/releases/tag/rust-v0.180.0\"}")));
        using var sameClient = new HttpClient(handler);
        var sameManager = new CodexRuntimeManager(
            runtimeDirectory: runtimeDir,
            httpClient: sameClient,
            processRunner: new FakeProcessRunner(),
            binaryLocator: IsolatedLocator(runtimeDir),
            freeSpaceProbe: _ => long.MaxValue);

        CodexUpdateCheckResult upToDate = await sameManager.CheckForUpdateAsync();

        Assert.True(upToDate.Checked);
        Assert.False(upToDate.UpdateAvailable);
        Assert.Equal("rust-v0.180.0", upToDate.LatestTag);
    }

    [Fact]
    public async Task Update_check_never_throws_when_offline_or_rate_limited()
    {
        using var temp = new TempDirectory();
        string runtimeDir = temp.Combine("runtime");
        var offlineHandler = new FakeHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("offline")));
        using var offlineClient = new HttpClient(offlineHandler);
        var offlineManager = new CodexRuntimeManager(
            runtimeDirectory: runtimeDir,
            httpClient: offlineClient,
            processRunner: new FakeProcessRunner(),
            binaryLocator: IsolatedLocator(runtimeDir),
            freeSpaceProbe: _ => long.MaxValue);

        CodexUpdateCheckResult offline = await offlineManager.CheckForUpdateAsync();

        Assert.False(offline.Checked);
        Assert.False(offline.UpdateAvailable);
        Assert.Equal(CodexRuntimeErrorCodes.UpdateCheckFailed, offline.ErrorCode);
        Assert.Contains("internet connection", offline.FriendlyHint, StringComparison.OrdinalIgnoreCase);

        var rateLimitedHandler = new FakeHttpMessageHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("{\"message\":\"rate limit\"}"),
            }));
        using var rateLimitedClient = new HttpClient(rateLimitedHandler);
        var rateLimitedManager = new CodexRuntimeManager(
            runtimeDirectory: runtimeDir,
            httpClient: rateLimitedClient,
            processRunner: new FakeProcessRunner(),
            binaryLocator: IsolatedLocator(runtimeDir),
            freeSpaceProbe: _ => long.MaxValue);

        CodexUpdateCheckResult rateLimited = await rateLimitedManager.CheckForUpdateAsync();

        Assert.False(rateLimited.Checked);
        Assert.Equal(CodexRuntimeErrorCodes.UpdateCheckFailed, rateLimited.ErrorCode);
        Assert.False(rateLimited.UpdateAvailable);
    }

    [Fact]
    public async Task Update_check_timeout_is_quiet_and_never_throws()
    {
        using var temp = new TempDirectory();
        string runtimeDir = temp.Combine("runtime");
        var handler = new FakeHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            return JsonResponse("{}");
        });
        using var httpClient = new HttpClient(handler);
        var manager = new CodexRuntimeManager(
            runtimeDirectory: runtimeDir,
            httpClient: httpClient,
            processRunner: new FakeProcessRunner(),
            binaryLocator: IsolatedLocator(runtimeDir),
            freeSpaceProbe: _ => long.MaxValue,
            updateCheckTimeout: TimeSpan.FromMilliseconds(40));

        CodexUpdateCheckResult result = await manager.CheckForUpdateAsync();

        Assert.False(result.Checked);
        Assert.False(result.UpdateAvailable);
        Assert.Equal(CodexRuntimeErrorCodes.Timeout, result.ErrorCode);
    }

    [Fact]
    public void Binary_locator_prefers_managed_runtime_over_path_and_reports_source()
    {
        using var temp = new TempDirectory();
        string local = temp.CreateDirectory("local");
        string pathDir = temp.CreateDirectory("bin");
        string pathStub = Path.Combine(pathDir, "codex.exe");
        File.WriteAllText(pathStub, "path");
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["LOCALAPPDATA"] = local,
            ["APPDATA"] = temp.CreateDirectory("appdata"),
            ["USERPROFILE"] = temp.CreateDirectory("home"),
            ["PATH"] = pathDir,
            ["PATHEXT"] = ".EXE;.CMD",
        };
        string managedDir = Path.Combine(local, "game-copilot", "runtimes", "codex");
        Directory.CreateDirectory(managedDir);
        string managedExe = Path.Combine(managedDir, "codex.exe");
        File.WriteAllText(managedExe, "managed");
        File.WriteAllText(
            Path.Combine(managedDir, "version.json"),
            "{\"tag\":\"rust-v0.180.0\"}");
        var locator = new CodexBinaryLocator(environment: environment, isWindows: true);

        CodexInstallInfo managed = locator.Resolve();

        Assert.True(managed.Installed);
        Assert.Equal("managed", managed.Source);
        Assert.Equal(managedExe, managed.Path);
        Assert.Equal("rust-v0.180.0", managed.Version);
        Assert.Equal(managedExe, locator.ResolvePreferredPath());

        string customExe = temp.WriteFile("custom/codex.exe", "custom");
        CodexInstallInfo explicitInfo = locator.Resolve(customExe);
        Assert.True(explicitInfo.Installed);
        Assert.Equal(Path.GetFullPath(customExe), explicitInfo.Path);
        Assert.Equal("system", explicitInfo.Source);

        File.Delete(managedExe);
        CodexInstallInfo system = locator.Resolve();
        Assert.True(system.Installed);
        Assert.Equal("system", system.Source);
        Assert.Equal(Path.GetFullPath(pathStub), system.Path, ignoreCase: true);
        Assert.Null(system.Version);

        File.Delete(pathStub);
        CodexInstallInfo none = locator.Resolve();
        Assert.False(none.Installed);
        Assert.Equal("none", none.Source);
        Assert.Equal(string.Empty, none.Path);
        Assert.Null(locator.ResolvePreferredPath());
    }

    [Fact]
    public void Cli_binary_resolver_finds_app_managed_codex_candidate_without_path()
    {
        using var temp = new TempDirectory();
        string local = temp.CreateDirectory("local");
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["LOCALAPPDATA"] = local,
            ["APPDATA"] = temp.CreateDirectory("appdata"),
            ["USERPROFILE"] = temp.CreateDirectory("home"),
            ["PATH"] = string.Empty,
            ["PATHEXT"] = ".EXE;.CMD",
        };
        string managedExe = Path.Combine(local, "game-copilot", "runtimes", "codex", "codex.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(managedExe)!);
        File.WriteAllText(managedExe, "managed");

        string resolved = CliBinaryResolver.Resolve("codex", null, environment, isWindows: true);

        Assert.Equal(Path.GetFullPath(managedExe), Path.GetFullPath(resolved), ignoreCase: true);
    }

    [Fact]
    public async Task Codex_cli_backend_uses_dynamic_resolver_when_binary_path_is_missing()
    {
        using var temp = new TempDirectory();
        string stub = temp.WriteFile("stub-codex.exe", "stub");
        var profile = new GameProfile("test", "Test Game")
        {
            SystemPrompt = "SYSTEM PROMPT",
        };
        await using (var backend = new CodexCliBackend(
                         new LlmConfig { Model = "gpt-5.4", TurnTimeoutSeconds = 5 },
                         workdir: temp.Combine("work"),
                         binaryPath: temp.Combine("missing-codex.exe"),
                         resolveBinary: () => stub))
        {
            await backend.StartAsync(profile);
            Assert.True(backend.IsRunning);
        }

        await using (var fallback = new CodexCliBackend(
                         new LlmConfig { Model = "gpt-5.4", TurnTimeoutSeconds = 5 },
                         workdir: temp.Combine("work2"),
                         binaryPath: temp.Combine("missing-codex.exe"),
                         resolveBinary: () => null))
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => fallback.StartAsync(profile));
            Assert.Contains("executable not found", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Ui_window_state_round_trips_onboarding_fields_and_keeps_legacy_defaults()
    {
        using var temp = new TempDirectory();
        var store = new UiWindowStateStore(temp.Root);
        var state = new UiWindowState
        {
            Version = 1,
            Left = 12,
            Top = 34,
            Width = 1280,
            Height = 800,
            WindowState = "normal",
            OnboardingCompleted = true,
            OnboardingDismissed = true,
            LastSelectedOnboardingPath = "chatgpt",
        };

        Assert.True(store.Save(state));
        string json = File.ReadAllText(store.StatePath);
        Assert.Contains("\"onboarding_completed\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"onboarding_dismissed\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"last_selected_onboarding_path\": \"chatgpt\"", json, StringComparison.Ordinal);

        UiWindowStateLoadResult loaded = store.Load();
        Assert.False(loaded.Recovered);
        Assert.Equal(state, loaded.State);
        Assert.True(loaded.State.OnboardingCompleted);
        Assert.True(loaded.State.OnboardingDismissed);
        Assert.Equal("chatgpt", loaded.State.LastSelectedOnboardingPath);

        temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"version\":1,\"left\":10,\"top\":20,\"width\":1000,\"height\":700}");
        UiWindowStateLoadResult legacy = store.Load();

        Assert.False(legacy.Recovered);
        Assert.False(legacy.State.OnboardingCompleted);
        Assert.False(legacy.State.OnboardingDismissed);
        Assert.Null(legacy.State.LastSelectedOnboardingPath);
        var defaults = new UiWindowState();
        Assert.False(defaults.OnboardingCompleted);
        Assert.False(defaults.OnboardingDismissed);
        Assert.Null(defaults.LastSelectedOnboardingPath);
    }
}
