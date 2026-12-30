using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

[assembly: InternalsVisibleTo("Backseat.Windows.Tests")]

namespace Backseat.Speech;

internal static class SpeechPaths
{
    public static string AppDataRoot
    {
        get
        {
            string? localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                return Path.Combine(localAppData, "game-copilot");
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".game-copilot");
        }
    }

    public static string WhisperModelsDirectory => Path.Combine(AppDataRoot, "models", "whisper");

    public static string KokoroModelsDirectory => Path.Combine(AppDataRoot, "models", "kokoro");

    public static string VadModelsDirectory => Path.Combine(AppDataRoot, "models", "vad");

    public static string PocketTtsModelsDirectory =>
        Path.Combine(AppDataRoot, "models", "pocket-tts", "english_2026-04");

    public static string SupertonicModelsDirectory =>
        Path.Combine(AppDataRoot, "models", "supertonic-3");

    public static string RuntimeDirectory => Path.Combine(AppDataRoot, "runtime");

    public static string Cuda13RuntimeDirectory => Path.Combine(RuntimeDirectory, "cuda13");

    public static string Cudnn9RuntimeDirectory => Path.Combine(RuntimeDirectory, "cudnn9-cuda13");

    public static string NormalizeDevice(string? device) =>
        string.Equals(device?.Trim(), "cuda", StringComparison.OrdinalIgnoreCase) ? "cuda" : "cpu";
}

/// <summary>
/// Environment inputs used to locate CUDA 13 and cuDNN 9 DLL directories.
/// Kept explicit so discovery can be unit tested with temporary directories.
/// </summary>
public sealed record CudaDiscoveryEnvironment(
    string AppBaseDirectory,
    string? LocalAppData,
    string? CudaPath,
    string? PathVariable,
    string? ProgramFiles)
{
    public static CudaDiscoveryEnvironment FromProcess() => new(
        AppContext.BaseDirectory,
        Environment.GetEnvironmentVariable("LOCALAPPDATA"),
        Environment.GetEnvironmentVariable("CUDA_PATH"),
        Environment.GetEnvironmentVariable("PATH"),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
}

public sealed record CudaRuntimeDiscovery(
    string? CudaDirectory,
    string? CudnnDirectory,
    IReadOnlyList<string> CudaSearchDirectories,
    IReadOnlyList<string> CudnnSearchDirectories,
    IReadOnlyList<string> MissingCudaDlls,
    IReadOnlyList<string> MissingCudnnDlls)
{
    public bool CudaAvailable => CudaDirectory is not null;

    public bool CudnnAvailable => CudnnDirectory is not null;

    public bool Complete => CudaAvailable && CudnnAvailable;
}

/// <summary>
/// Locates and registers the CUDA 13 and cuDNN 9 native DLL directories for the
/// current process, and can install the public cuDNN 9.29 CUDA 13 redistributable
/// into <c>%LOCALAPPDATA%\game-copilot\runtime\cudnn9-cuda13</c> when missing.
/// </summary>
public static class CudaRuntimeBootstrap
{
    public const string CudartDll = "cudart64_13.dll";
    public const string CublasDll = "cublas64_13.dll";
    public const string CublasLtDll = "cublasLt64_13.dll";
    public const string CudnnDll = "cudnn64_9.dll";
    public const string CudnnVersion = "9.29.0.40";
    public const string CudnnArchiveUrl =
        "https://developer.download.nvidia.com/compute/cudnn/redist/cudnn/windows-x86_64/cudnn-windows-x86_64-9.29.0.40_cuda13-archive.zip";

    public static readonly IReadOnlyList<string> RequiredCuda13Dlls =
    [
        CudartDll,
        CublasDll,
        CublasLtDll,
    ];

    public static readonly IReadOnlyList<string> RequiredCudnn9Dlls =
    [
        "cudnn64_9.dll",
        "cudnn_adv64_9.dll",
        "cudnn_cnn64_9.dll",
        "cudnn_engines_precompiled64_9.dll",
        "cudnn_engines_runtime_compiled64_9.dll",
        "cudnn_engines_tensor_ir64_9.dll",
        "cudnn_ext64_9.dll",
        "cudnn_graph64_9.dll",
        "cudnn_heuristic64_9.dll",
        "cudnn_ops64_9.dll",
    ];

    private const int CopyBufferSize = 81920;

    private static readonly object RegistrationGate = new();
    private static readonly HashSet<string> RegisteredDirectories = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<IntPtr> DllDirectoryCookies = [];
    private static readonly HttpClient SharedDownloadClient = new() { Timeout = TimeSpan.FromMinutes(10) };

    public static CudaRuntimeDiscovery Discover(CudaDiscoveryEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        List<string> cudaCandidates = BuildCudaCandidates(environment);
        string? cudaDirectory = cudaCandidates.FirstOrDefault(HasCuda13Dlls);

        List<string> cudnnCandidates = BuildCudnnCandidates(environment);
        string? cudnnDirectory = cudnnCandidates.FirstOrDefault(HasCudnn9Dlls);

        return new CudaRuntimeDiscovery(
            cudaDirectory,
            cudnnDirectory,
            cudaCandidates,
            cudnnCandidates,
            MissingDlls(cudaDirectory, cudaCandidates, RequiredCuda13Dlls),
            MissingDlls(cudnnDirectory, cudnnCandidates, RequiredCudnn9Dlls));
    }

    /// <summary>
    /// Discovers CUDA/cuDNN directories and registers them with Win32
    /// <c>AddDllDirectory</c> and the process PATH. Safe to call repeatedly; only
    /// new directories are added. Pass <paramref name="includeCudnn"/> false for
    /// Whisper, which only needs the CUDA 13 runtime DLLs and never cuDNN 9.
    /// </summary>
    /// <remarks>
    /// Deliberately does not call Win32 <c>SetDefaultDllDirectories</c>: that call
    /// overrides .NET's native library probing and makes Whisper.net's CUDA
    /// availability check fail to load <c>cudart64_13.dll</c>, silently forcing
    /// the CPU runtime.
    /// </remarks>
    public static CudaRuntimeDiscovery Initialize(bool includeCudnn = true)
    {
        CudaRuntimeDiscovery discovery = Discover(CudaDiscoveryEnvironment.FromProcess());
        var directories = new List<string>();
        if (discovery.CudaDirectory is not null)
        {
            directories.Add(discovery.CudaDirectory);
        }

        if (includeCudnn && discovery.CudnnDirectory is not null)
        {
            directories.Add(discovery.CudnnDirectory);
        }

        RegisterDirectories(directories);
        return discovery;
    }

    /// <summary>True when a configured speech device requests CUDA.</summary>
    public static bool IsCudaDevice(string? device) =>
        SpeechPaths.NormalizeDevice(device) == "cuda";

    /// <summary>
    /// True when either speech engine needs the CUDA 13 runtime bootstrap.
    /// Returns false when both STT and TTS are configured for CPU.
    /// </summary>
    public static bool RequiresCudaRuntime(string? sttDevice, string? ttsDevice) =>
        RequiresCudaRuntime(sttDevice, ttsDevice, TtsEngineCatalog.Kokoro);

    /// <summary>
    /// cuDNN 9 is required only by the Kokoro ONNX CUDA execution provider,
    /// never by Whisper STT.
    /// </summary>
    public static bool RequiresCudnn9(string? ttsDevice) =>
        RequiresCudnn9(ttsDevice, TtsEngineCatalog.Kokoro);

    /// <summary>
    /// True when either speech engine needs the CUDA 13 runtime bootstrap.
    /// CPU-only TTS engines (Pocket TTS and Supertonic 3) and ZONOS3-Mini
    /// (which uses its own sidecar binary) do not need cuDNN 9.
    /// </summary>
    public static bool RequiresCudaRuntime(string? sttDevice, string? ttsDevice, string? ttsEngine) =>
        IsCudaDevice(sttDevice) || RequiresCudnn9(ttsDevice, ttsEngine);

    /// <summary>
    /// cuDNN 9 is required only by the Kokoro ONNX CUDA execution provider,
    /// never by Whisper STT, Pocket TTS, Supertonic 3, or ZONOS3-Mini.
    /// </summary>
    public static bool RequiresCudnn9(string? ttsDevice, string? ttsEngine) =>
        !TtsEngineCatalog.IsCpuOnly(ttsEngine)
        && !TtsEngineCatalog.IsZonos(ttsEngine)
        && IsCudaDevice(ttsDevice);

    public static bool HasCuda13Dlls(string directory) => HasAllFiles(directory, RequiredCuda13Dlls);

    public static bool HasCudnn9Dlls(string directory) => HasAllFiles(directory, RequiredCudnn9Dlls);

    /// <summary>
    /// Downloads and atomically installs NVIDIA's public cuDNN 9.29 CUDA 13 archive
    /// when CUDA 13 is available and cuDNN 9 is missing. Returns true when cuDNN 9
    /// is available after the call.
    /// </summary>
    public static async Task<bool> EnsureCudnn9Async(
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null,
        HttpClient? httpClient = null,
        ILogger? logger = null)
    {
        ILogger log = logger ?? NullLogger.Instance;
        CudaDiscoveryEnvironment environment = CudaDiscoveryEnvironment.FromProcess();
        CudaRuntimeDiscovery discovery = Discover(environment);
        if (discovery.CudnnAvailable)
        {
            Initialize(includeCudnn: true);
            return true;
        }

        if (!discovery.CudaAvailable)
        {
            log.LogWarning(
                "cuDNN 9 install skipped: CUDA 13 runtime DLLs ({Dlls}) were not found in the app directory, {RuntimeDir}, CUDA_PATH, or PATH.",
                string.Join(", ", RequiredCuda13Dlls),
                SpeechPaths.Cuda13RuntimeDirectory);
            return false;
        }

        string targetDirectory = SpeechPaths.Cudnn9RuntimeDirectory;
        if (HasCudnn9Dlls(targetDirectory))
        {
            Initialize(includeCudnn: true);
            return true;
        }

        log.LogInformation(
            "cuDNN 9 was not found; downloading NVIDIA cuDNN {Version} CUDA 13 archive into {TargetDirectory}.",
            CudnnVersion,
            targetDirectory);
        try
        {
            await InstallCudnn9ArchiveAsync(targetDirectory, progress, httpClient, log, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Failed to install cuDNN 9 into {TargetDirectory}. Kokoro TTS will fall back to CPU if CUDA cannot initialize.", targetDirectory);
            return false;
        }

        Initialize(includeCudnn: true);
        return true;
    }

    internal static async Task InstallCudnn9ArchiveAsync(
        string targetDirectory,
        IProgress<double>? progress,
        HttpClient? httpClient,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);
        ArgumentNullException.ThrowIfNull(logger);

        string root = Path.GetDirectoryName(Path.GetFullPath(targetDirectory)) ?? Path.GetTempPath();
        Directory.CreateDirectory(root);
        string archivePath = Path.Combine(
            root,
            $"cudnn-windows-x86_64-{CudnnVersion}_cuda13-archive.{Guid.NewGuid():N}.part");
        string staging = Path.Combine(root, "cudnn9-cuda13.tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            await DownloadFileAsync(CudnnArchiveUrl, archivePath, progress, httpClient, logger, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(staging);
            ExtractCudnnDlls(archivePath, staging, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!HasCudnn9Dlls(staging))
            {
                throw new InvalidDataException($"cuDNN archive did not contain the required cuDNN 9 DLLs ({string.Join(", ", RequiredCudnn9Dlls)}).");
            }

            if (HasCudnn9Dlls(targetDirectory))
            {
                logger.LogInformation("cuDNN 9 is already installed at {TargetDirectory}.", targetDirectory);
                return;
            }

            if (Directory.Exists(targetDirectory))
            {
                try
                {
                    Directory.Delete(targetDirectory, recursive: true);
                }
                catch (IOException) when (HasCudnn9Dlls(targetDirectory))
                {
                    logger.LogInformation("cuDNN 9 was installed concurrently at {TargetDirectory}.", targetDirectory);
                    return;
                }
            }

            try
            {
                Directory.Move(staging, targetDirectory);
                logger.LogInformation("Installed cuDNN 9 into {TargetDirectory}.", targetDirectory);
            }
            catch (IOException) when (HasCudnn9Dlls(targetDirectory))
            {
                // Another process installed the same redistributable concurrently.
                logger.LogInformation("cuDNN 9 was installed concurrently at {TargetDirectory}.", targetDirectory);
            }
        }
        finally
        {
            TryDeleteDirectory(staging);
            TryDeleteFile(archivePath);
        }
    }

    private static List<string> BuildCudaCandidates(CudaDiscoveryEnvironment environment)
    {
        var raw = new List<string?> { environment.AppBaseDirectory };
        if (!string.IsNullOrWhiteSpace(environment.LocalAppData))
        {
            raw.Add(Path.Combine(environment.LocalAppData, "game-copilot", "runtime", "cuda13"));
        }

        if (!string.IsNullOrWhiteSpace(environment.CudaPath))
        {
            raw.Add(Path.Combine(environment.CudaPath, "bin", "x64"));
            raw.Add(Path.Combine(environment.CudaPath, "bin"));
        }

        raw.AddRange(SplitPathVariable(environment.PathVariable));
        return NormalizeDirectories(raw);
    }

    private static List<string> BuildCudnnCandidates(CudaDiscoveryEnvironment environment)
    {
        var raw = new List<string?> { environment.AppBaseDirectory };
        if (!string.IsNullOrWhiteSpace(environment.LocalAppData))
        {
            string runtimeDir = Path.Combine(environment.LocalAppData, "game-copilot", "runtime", "cudnn9-cuda13");
            raw.Add(runtimeDir);
            raw.Add(Path.Combine(runtimeDir, "bin", "x64"));
        }

        raw.AddRange(SplitPathVariable(environment.PathVariable));
        raw.AddRange(FindProgramFilesCudnnDirectories(environment.ProgramFiles));
        return NormalizeDirectories(raw);
    }

    private static IEnumerable<string> SplitPathVariable(string? pathVariable)
    {
        if (string.IsNullOrWhiteSpace(pathVariable))
        {
            yield break;
        }

        foreach (string entry in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = entry.Trim().Trim('"');
            if (trimmed.Length > 0)
            {
                yield return trimmed;
            }
        }
    }

    private static IEnumerable<string> FindProgramFilesCudnnDirectories(string? programFiles)
    {
        if (string.IsNullOrWhiteSpace(programFiles))
        {
            return [];
        }

        string root = Path.Combine(programFiles, "NVIDIA", "CUDNN");
        if (!Directory.Exists(root))
        {
            return [];
        }

        try
        {
            return Directory
                .EnumerateFiles(root, CudnnDll, SearchOption.AllDirectories)
                .Select(Path.GetDirectoryName)
                .Where(directory => !string.IsNullOrEmpty(directory))
                .Select(directory => directory!)
                .OrderBy(directory => directory, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    private static List<string> NormalizeDirectories(IEnumerable<string?> raw)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? item in raw)
        {
            if (string.IsNullOrWhiteSpace(item))
            {
                continue;
            }

            string trimmed = item.Trim().Trim('"');
            if (trimmed.Length == 0)
            {
                continue;
            }

            string full;
            try
            {
                full = Path.GetFullPath(trimmed);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (seen.Add(full))
            {
                result.Add(full);
            }
        }

        return result;
    }

    private static bool HasAllFiles(string directory, IReadOnlyList<string> fileNames)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return false;
        }

        foreach (string fileName in fileNames)
        {
            if (!File.Exists(Path.Combine(directory, fileName)))
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<string> MissingDlls(
        string? foundDirectory,
        IReadOnlyList<string> candidateDirectories,
        IReadOnlyList<string> requiredDlls)
    {
        if (foundDirectory is not null)
        {
            return [];
        }

        return requiredDlls
            .Where(dll => !candidateDirectories.Any(directory => File.Exists(Path.Combine(directory, dll))))
            .ToArray();
    }

    private static void RegisterDirectories(IEnumerable<string> directories)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        lock (RegistrationGate)
        {
            var toRegister = new List<string>();
            foreach (string directory in directories)
            {
                if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                {
                    continue;
                }

                string full = Path.GetFullPath(directory);
                if (RegisteredDirectories.Add(full))
                {
                    toRegister.Add(full);
                }
            }

            if (toRegister.Count == 0)
            {
                return;
            }

            foreach (string directory in toRegister)
            {
                IntPtr cookie = AddDllDirectory(directory);
                if (cookie != IntPtr.Zero)
                {
                    DllDirectoryCookies.Add(cookie);
                }
            }

            PrependProcessPath(toRegister);
        }
    }

    private static void PrependProcessPath(IReadOnlyList<string> directories)
    {
        string? current = Environment.GetEnvironmentVariable("PATH");
        var parts = new List<string>(directories);
        if (!string.IsNullOrWhiteSpace(current))
        {
            foreach (string entry in current.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = entry.Trim().Trim('"');
                if (trimmed.Length == 0)
                {
                    continue;
                }

                bool alreadyPresent = parts.Any(part => string.Equals(part, trimmed, StringComparison.OrdinalIgnoreCase));
                if (!alreadyPresent)
                {
                    parts.Add(trimmed);
                }
            }
        }

        Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, parts));
    }

    private static async Task DownloadFileAsync(
        string url,
        string destination,
        IProgress<double>? progress,
        HttpClient? httpClient,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        HttpClient client = httpClient ?? SharedDownloadClient;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using HttpResponseMessage response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long? total = response.Content.Headers.ContentLength;
        cancellationToken.ThrowIfCancellationRequested();
        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var destinationStream = new FileStream(
            destination,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            CopyBufferSize,
            useAsync: true);

        byte[] buffer = new byte[CopyBufferSize];
        long copied = 0;
        double lastReported = -1;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await destinationStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            copied += read;
            if (progress is not null && total is > 0)
            {
                double fraction = Math.Clamp((double)copied / total.Value, 0, 1);
                if (fraction - lastReported >= 0.01 || copied >= total.Value)
                {
                    progress.Report(fraction);
                    lastReported = fraction;
                }
            }
        }

        logger.LogInformation("Downloaded cuDNN 9 archive ({Bytes} bytes) from {Url}.", copied, url);
    }

    private static void ExtractCudnnDlls(string archivePath, string targetDirectory, CancellationToken cancellationToken)
    {
        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        int extracted = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fileName = Path.GetFileName(entry.Name);
            if (fileName.Length == 0 || !fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string destination = Path.Combine(targetDirectory, fileName);
            entry.ExtractToFile(destination, overwrite: true);
            extracted++;
        }

        if (extracted == 0)
        {
            throw new InvalidDataException($"cuDNN archive '{archivePath}' did not contain any DLL files.");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort cleanup.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort cleanup.
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "AddDllDirectory")]
    private static extern IntPtr AddDllDirectory(string newDirectory);
}
