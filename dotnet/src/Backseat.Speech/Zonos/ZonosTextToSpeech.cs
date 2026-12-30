using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Backseat.Speech.PocketTts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Speech.Zonos;

/// <summary>
/// Local ZONOS3-Mini streaming TTS engine backed by the <c>zonos3-server.exe</c>
/// sidecar. It posts the sidecar's verified speech request strictly to the
/// loopback endpoint (<c>model</c>, <c>input</c>, <c>response_format</c>, and
/// <c>speaker_reference_codes</c> parsed from the installed preset voice
/// safetensors), decodes streamed 44.1 kHz 32-bit float mono PCM into
/// <see cref="SpeechPcm"/> chunks with 4-byte boundary handling, enforces
/// bounded response sizes, cancels promptly for barge-in without stopping a
/// healthy sidecar, and marks the sidecar unhealthy on transport failures so
/// the next speaking turn relaunches it cleanly.
/// </summary>
public sealed class ZonosTextToSpeech : IStreamingTextToSpeech, IDisposable
{
    public const string EngineKey = ZonosPaths.EngineKey;
    public const string DefaultVoiceId = ZonosVoiceCatalog.DefaultVoiceId;
    public const string ModelId = "zonos3";
    public const int SampleRate = 44100;
    public const int BytesPerSample = sizeof(float);
    public const string ResponseFormat = "pcm";

    public const double MinSpeed = 0.5;
    public const double MaxSpeed = 2.0;
    public const double DefaultSpeed = 1.0;

    private const int ErrorBodyReadLimit = 4096;
    private const int MaxPcmReadBufferBytes = 16 * 1024;

    private readonly ZonosServerOptions _options;
    private readonly ZonosModelStore _modelStore;
    private readonly bool _ownsModelStore;
    private readonly bool _ownsProcessManager;
    private readonly IZonosServerEndpointProvider _processManager;
    private readonly ILogger _logger;
    private readonly HttpClient _httpClient;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _voiceLock = new();
    private readonly string _defaultVoice;
    private readonly double _defaultSpeed;
    private string _activeVoiceId = string.Empty;
    private int _disposeRequested;
    private int _activeOperations;
    private int _cleanupDone;

    public ZonosTextToSpeech(
        ZonosServerOptions? options = null,
        ZonosModelStore? modelStore = null,
        ZonosServerProcessManager? processManager = null,
        ILogger? logger = null,
        HttpMessageHandler? httpHandler = null,
        string? defaultVoice = null,
        double defaultSpeed = DefaultSpeed,
        bool ownsProcessManager = true)
        : this(
            options ?? new ZonosServerOptions(),
            modelStore,
            (IZonosServerEndpointProvider?)processManager,
            logger,
            httpHandler,
            defaultVoice,
            defaultSpeed,
            ownsModelStore: modelStore is null,
            ownsProcessManager: ownsProcessManager || processManager is null)
    {
    }

    private ZonosTextToSpeech(
        ZonosServerOptions options,
        ZonosModelStore? modelStore,
        IZonosServerEndpointProvider? processManager,
        ILogger? logger,
        HttpMessageHandler? httpHandler,
        string? defaultVoice,
        double defaultSpeed,
        bool ownsModelStore,
        bool ownsProcessManager = true)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _modelStore = modelStore ?? new ZonosModelStore(options);
        _ownsModelStore = ownsModelStore && modelStore is null;
        _processManager = processManager ?? new ZonosServerProcessManager(options, logger: logger);
        _ownsProcessManager = ownsProcessManager || processManager is null;
        _logger = logger ?? NullLogger.Instance;
        _defaultVoice = ZonosVoiceCatalog.NormalizeVoiceId(defaultVoice);
        _defaultSpeed = ClampSpeed(defaultSpeed);
        _httpClient = CreateSpeechHttpClient(httpHandler);
    }

    internal static ZonosTextToSpeech CreateForTesting(
        ZonosServerOptions options,
        ZonosModelStore modelStore,
        IZonosServerEndpointProvider processManager,
        ILogger? logger = null,
        HttpMessageHandler? httpHandler = null,
        string? defaultVoice = null,
        double defaultSpeed = DefaultSpeed) =>
        new(
            options,
            modelStore,
            processManager,
            logger,
            httpHandler,
            defaultVoice,
            defaultSpeed,
            ownsModelStore: false);

    public string Voice => _defaultVoice;

    public string ConfiguredDevice => _processManager.ConfiguredDevice;

    public string ActiveDevice => _processManager.ActiveDevice;

    /// <summary>
    /// Stops the sidecar process cleanly without disposing this TTS client.
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken = default) =>
        _processManager is ZonosServerProcessManager manager
            ? manager.StopAsync(cancellationToken)
            : Task.CompletedTask;

    /// <summary>
    /// Updates the sidecar compute mode and idle auto-unload timeout live.
    /// </summary>
    public Task ReconfigureAsync(
        ZonosComputeMode computeMode,
        TimeSpan idleUnloadTimeout,
        CancellationToken cancellationToken = default) =>
        _processManager is ZonosServerProcessManager manager
            ? manager.ReconfigureAsync(computeMode, idleUnloadTimeout, cancellationToken)
            : Task.CompletedTask;

    public bool IsReady => Volatile.Read(ref _disposeRequested) == 0 && _modelStore.IsReady;

    public string ActiveVoiceId
    {
        get
        {
            lock (_voiceLock)
            {
                return _activeVoiceId;
            }
        }
    }

    public IReadOnlyList<VoiceOption> ListVoices() => ZonosVoiceCatalog.Options;

    public static float ClampSpeed(double speed)
    {
        float value = (float)speed;
        if (float.IsNaN(value))
        {
            value = 1.0f;
        }

        return Math.Clamp(value, (float)MinSpeed, (float)MaxSpeed);
    }

    public static bool IsAllowedLoopbackUri(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        if (uri.HostNameType != UriHostNameType.IPv4
            || !string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal))
        {
            return false;
        }

        return uri.Port is > 0 and <= 65535;
    }

    public void Warmup() => Warmup(null);

    public void Warmup(IProgress<double>? progress)
    {
        using OperationLease operationLease = EnterOperation();
        EnsureModelFilesAvailable();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        _processManager.EnsureStartedAsync(linked.Token).GetAwaiter().GetResult();
        progress?.Report(1.0);
    }

    public SpeechPcm Synthesize(string text) =>
        SynthesizeWith(text, Voice, _defaultSpeed);

    public SpeechPcm SynthesizeWith(string text, string voice, double speed)
    {
        ThrowIfDisposed();
        var samples = new List<float>();
        SynthesizeStream(
            text,
            voice,
            speed,
            chunk =>
            {
                if (chunk.Samples.Length > 0)
                {
                    samples.AddRange(chunk.Samples);
                }
            },
            CancellationToken.None);
        return new SpeechPcm(samples.ToArray(), SampleRate);
    }

    public void SynthesizeStream(
        string text,
        string voice,
        double speed,
        Action<SpeechPcm> onChunk,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onChunk);
        using OperationLease lease = EnterOperation();
        cancellationToken.ThrowIfCancellationRequested();

        string cleaned = SpeechTextCleaner.CleanForSpeech(text);
        if (!SpeechTextCleaner.IsSpeakable(cleaned))
        {
            return;
        }

        string voiceId = ResolveVoiceForRequest(voice);
        float clampedSpeed = ClampSpeed(speed);
        EnsureModelFilesAvailable();
        int[][] referenceCodes = LoadReferenceCodes(voiceId);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _disposeCts.Token);
        CancellationToken token = linked.Token;
        token.ThrowIfCancellationRequested();

        Uri baseAddress = _processManager.EnsureStartedAsync(token).GetAwaiter().GetResult();
        if (!IsAllowedLoopbackUri(baseAddress))
        {
            throw new InvalidOperationException(
                $"Refusing non-loopback ZONOS3-Mini server address '{baseAddress}'.");
        }

        Uri endpoint = new Uri(baseAddress, "v1/audio/speech");
        if (!IsAllowedLoopbackUri(endpoint))
        {
            throw new InvalidOperationException(
                $"Refusing non-loopback ZONOS3-Mini speech endpoint '{endpoint}'.");
        }

        using IDisposable requestLease = _processManager.BeginRequest();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(_options.RequestTimeout);
        CancellationToken requestToken = timeoutCts.Token;

        string requestJson = SerializeSpeechRequest(cleaned, referenceCodes);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(requestJson, Encoding.UTF8, "application/json"),
        };

        HttpResponseMessage? response = null;
        try
        {
            try
            {
                response = _httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken)
                    .GetAwaiter()
                    .GetResult();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                _processManager.MarkUnhealthy();
                throw new InvalidOperationException(
                    $"ZONOS3-Mini sidecar request failed: {ex.Message}",
                    ex);
            }

            Uri? responseUri = response.RequestMessage?.RequestUri;
            if (responseUri is not null
                && (!IsAllowedLoopbackUri(responseUri) || !Uri.Equals(responseUri, endpoint)))
            {
                throw new InvalidOperationException(
                    "ZONOS3-Mini server response came from an unexpected or redirected URL.");
            }

            if (IsRedirectStatus(response.StatusCode))
            {
                throw new InvalidOperationException(
                    $"ZONOS3-Mini server returned an unexpected redirect status {(int)response.StatusCode}.");
            }

            if (!response.IsSuccessStatusCode)
            {
                string detail = ReadErrorBody(response, requestToken);
                string message = $"ZONOS3-Mini server returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";
                if (!string.IsNullOrEmpty(detail))
                {
                    message = message + " " + detail;
                }

                throw new HttpRequestException(message, null, response.StatusCode);
            }

            ValidateAudioResponseHeaders(response);

            long? declaredLength = response.Content.Headers.ContentLength;
            if (declaredLength is long declared && declared > _options.MaxTotalResponseBytes)
            {
                throw CreateResponseTooLargeException();
            }

            try
            {
                using Stream stream = response.Content
                    .ReadAsStreamAsync(requestToken)
                    .GetAwaiter()
                    .GetResult();
                ReadPcmStream(stream, onChunk, requestToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (HttpRequestException)
            {
                _processManager.MarkUnhealthy();
                throw;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                _processManager.MarkUnhealthy();
                throw new InvalidOperationException(
                    $"ZONOS3-Mini sidecar stream failed: {ex.Message}",
                    ex);
            }

            lock (_voiceLock)
            {
                _activeVoiceId = voiceId;
            }

            _logger.LogDebug(
                "ZONOS3-Mini streamed speech completed (voice {Voice}, speed {Speed}).",
                voiceId,
                clampedSpeed);
        }
        catch (OperationCanceledException ex)
            when (!cancellationToken.IsCancellationRequested
                && Volatile.Read(ref _disposeRequested) == 0)
        {
            throw new TimeoutException(
                $"ZONOS3-Mini speech request timed out after {_options.RequestTimeout.TotalSeconds:0.#} seconds.",
                ex);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _processManager.MarkUnhealthy();
            throw new InvalidOperationException(
                $"ZONOS3-Mini sidecar request failed: {ex.Message}",
                ex);
        }
        finally
        {
            response?.Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeRequested, 1) != 0)
        {
            return;
        }

        try
        {
            _disposeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        TryFinalizeDispose();
    }

    private OperationLease EnterOperation()
    {
        Interlocked.Increment(ref _activeOperations);
        if (Volatile.Read(ref _disposeRequested) != 0)
        {
            ExitOperation();
            throw new ObjectDisposedException(nameof(ZonosTextToSpeech));
        }

        return new OperationLease(this);
    }

    private void ExitOperation()
    {
        if (Interlocked.Decrement(ref _activeOperations) == 0)
        {
            TryFinalizeDispose();
        }
    }

    private void TryFinalizeDispose()
    {
        if (Volatile.Read(ref _disposeRequested) == 0
            || Volatile.Read(ref _activeOperations) != 0
            || Interlocked.Exchange(ref _cleanupDone, 1) != 0)
        {
            return;
        }

        if (_ownsProcessManager)
        {
            try
            {
                (_processManager as IDisposable)?.Dispose();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                _logger.LogDebug(ex, "ZONOS3-Mini process manager disposal did not complete cleanly.");
            }
        }

        _httpClient.Dispose();
        if (_ownsModelStore)
        {
            try
            {
                _modelStore.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        try
        {
            _disposeCts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ReadPcmStream(
        Stream stream,
        Action<SpeechPcm> onChunk,
        CancellationToken requestToken)
    {
        int maxChunkBytes = _options.MaxAudioChunkBytes - (_options.MaxAudioChunkBytes % BytesPerSample);
        maxChunkBytes = Math.Max(BytesPerSample, maxChunkBytes);
        int readSize = Math.Min(MaxPcmReadBufferBytes, maxChunkBytes);
        readSize -= readSize % BytesPerSample;
        byte[] buffer = new byte[readSize];
        byte[] carry = new byte[BytesPerSample - 1];
        int carryCount = 0;
        long totalBytes = 0;

        while (true)
        {
            requestToken.ThrowIfCancellationRequested();
            int read = stream
                .ReadAsync(buffer.AsMemory(0, readSize), requestToken)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            if (read == 0)
            {
                break;
            }

            totalBytes += read;
            if (totalBytes > _options.MaxTotalResponseBytes)
            {
                throw CreateResponseTooLargeException();
            }

            float[]? samples = DecodeFloat32Chunk(
                buffer.AsSpan(0, read),
                carry,
                ref carryCount);
            if (samples is { Length: > 0 })
            {
                onChunk(new SpeechPcm(samples, SampleRate));
            }
        }

        if (carryCount != 0)
        {
            throw new InvalidDataException(
                "ZONOS3-Mini PCM stream ended with an incomplete 32-bit float sample.");
        }
    }

    private static float[]? DecodeFloat32Chunk(
        ReadOnlySpan<byte> bytes,
        byte[] carry,
        ref int carryCount)
    {
        int available = bytes.Length + carryCount;
        int sampleCount = available / BytesPerSample;
        if (sampleCount == 0)
        {
            bytes.CopyTo(carry.AsSpan(carryCount));
            carryCount = available;
            return null;
        }

        float[] samples = new float[sampleCount];
        int sampleIndex = 0;
        int consumed = 0;
        if (carryCount > 0)
        {
            int needed = BytesPerSample - carryCount;
            Span<byte> first = stackalloc byte[BytesPerSample];
            carry.AsSpan(0, carryCount).CopyTo(first);
            bytes[..needed].CopyTo(first[carryCount..]);
            samples[sampleIndex++] = BinaryPrimitives.ReadSingleLittleEndian(first);
            consumed = needed;
            carryCount = 0;
        }

        while (consumed + BytesPerSample <= bytes.Length)
        {
            samples[sampleIndex++] = BinaryPrimitives.ReadSingleLittleEndian(
                bytes.Slice(consumed, BytesPerSample));
            consumed += BytesPerSample;
        }

        int remaining = bytes.Length - consumed;
        if (remaining > 0)
        {
            bytes.Slice(consumed, remaining).CopyTo(carry);
            carryCount = remaining;
        }

        return samples;
    }

    private void EnsureModelFilesAvailable()
    {
        if (!_modelStore.IsServerBinaryInstalled)
        {
            throw new InvalidOperationException(
                $"ZONOS3-Mini server binary was not found at '{_modelStore.ServerExecutablePath}'. Build it with scripts/build-zonos3-server.ps1.");
        }

        if (!_modelStore.AreWeightsInstalled)
        {
            throw new InvalidOperationException(
                $"ZONOS3-Mini model weights are not installed in '{_modelStore.ModelDirectory}'. Download the ZONOS3-Mini bundle before speaking.");
        }
    }

    private static string ResolveVoiceForRequest(string? voice)
    {
        if (string.IsNullOrWhiteSpace(voice))
        {
            return DefaultVoiceId;
        }

        if (!ZonosVoiceCatalog.IsSafeVoiceId(voice))
        {
            throw new ArgumentException($"Invalid ZONOS3 voice ID '{voice}'.", nameof(voice));
        }

        return ZonosVoiceCatalog.NormalizeVoiceId(voice);
    }

    private int[][] LoadReferenceCodes(string voiceId)
    {
        string path = _modelStore.GetVoicePath(voiceId);
        if (!ZonosPathSafety.IsUsableFile(path, out _))
        {
            throw new InvalidOperationException(
                $"ZONOS3-Mini voice file was not found at '{path}'. Download the ZONOS3-Mini preset voices before speaking.");
        }

        SafetensorsReader reader;
        try
        {
            reader = new SafetensorsReader(path);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException(
                $"ZONOS3-Mini voice file '{path}' is not a valid safetensors preset: {ex.Message}",
                ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Could not read ZONOS3-Mini voice file '{path}': {ex.Message}",
                ex);
        }

        if (!reader.TryGetTensor("codes", out SafetensorsTensorInfo? info) || info is null)
        {
            throw new InvalidDataException(
                $"ZONOS3-Mini voice file '{path}' is missing the 'codes' reference-code tensor.");
        }

        if (info.DType != SafetensorsDType.I32)
        {
            throw new InvalidDataException(
                $"ZONOS3-Mini voice file '{path}' has dtype {info.DType} for 'codes'; expected I32.");
        }

        if (info.Shape.Length != 2
            || info.Shape[0] <= 0
            || info.Shape[1] <= 0
            || info.Shape[0] > int.MaxValue
            || info.Shape[1] > int.MaxValue)
        {
            throw new InvalidDataException(
                $"ZONOS3-Mini voice file '{path}' has an invalid 'codes' shape; expected [frames, codebooks].");
        }

        int rows = (int)info.Shape[0];
        int columns = (int)info.Shape[1];
        int[] flat = reader.ReadInt32("codes");
        if ((long)rows * columns != flat.Length)
        {
            throw new InvalidDataException(
                $"ZONOS3-Mini voice file '{path}' has {flat.Length} reference codes; expected {(long)rows * columns}.");
        }

        int[][] codes = new int[rows][];
        for (int row = 0; row < rows; row++)
        {
            int[] rowCodes = new int[columns];
            for (int column = 0; column < columns; column++)
            {
                int value = flat[(row * columns) + column];
                if (value < 0)
                {
                    throw new InvalidDataException(
                        $"ZONOS3-Mini voice file '{path}' contains a negative reference code.");
                }

                rowCodes[column] = value;
            }

            codes[row] = rowCodes;
        }

        return codes;
    }

    private static void ValidateAudioResponseHeaders(HttpResponseMessage response)
    {
        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        if (!string.IsNullOrEmpty(mediaType)
            && !string.Equals(mediaType, "audio/pcm", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"ZONOS3-Mini server returned unexpected content type '{mediaType}'; expected audio/pcm with float32 samples.");
        }

        if (response.Headers.TryGetValues("X-Audio-Format", out IEnumerable<string>? formats))
        {
            string? format = formats.FirstOrDefault();
            if (!string.Equals(format, "float32", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"ZONOS3-Mini server returned unsupported audio format '{format ?? string.Empty}'; expected float32 PCM.");
            }
        }

        if (response.Headers.TryGetValues("X-Audio-Sample-Rate", out IEnumerable<string>? rates))
        {
            string? rawRate = rates.FirstOrDefault();
            if (!int.TryParse(rawRate, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rate)
                || rate != SampleRate)
            {
                throw new InvalidDataException(
                    $"ZONOS3-Mini server returned unsupported sample rate '{rawRate ?? string.Empty}'; expected {SampleRate} Hz.");
            }
        }
    }

    private static string SerializeSpeechRequest(string text, int[][] referenceCodes) =>
        JsonSerializer.Serialize(new
        {
            model = ModelId,
            input = text,
            response_format = ResponseFormat,
            speaker_reference_codes = referenceCodes,
        });

    private InvalidDataException CreateResponseTooLargeException() =>
        new($"ZONOS3-Mini audio response exceeded the maximum allowed size of {_options.MaxTotalResponseBytes} bytes.");

    private static string ReadErrorBody(HttpResponseMessage response, CancellationToken token)
    {
        try
        {
            using Stream stream = response.Content.ReadAsStreamAsync(token).GetAwaiter().GetResult();
            byte[] buffer = new byte[ErrorBodyReadLimit];
            int read = stream
                .ReadAsync(buffer.AsMemory(0, buffer.Length), token)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            return read > 0 ? Encoding.UTF8.GetString(buffer, 0, read).Trim() : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException or ObjectDisposedException)
        {
            return string.Empty;
        }
    }

    private static bool IsRedirectStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static HttpClient CreateSpeechHttpClient(HttpMessageHandler? handler)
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
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        };
        return new HttpClient(socketsHandler, disposeHandler: true)
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeRequested) != 0, this);

    private sealed class OperationLease(ZonosTextToSpeech owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.ExitOperation();
            }
        }
    }
}
