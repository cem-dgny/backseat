using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Rpc;

/// <summary>
/// Minimal pure-BCL HTTP/1.1 server bound to 127.0.0.1 on an ephemeral port.
/// One request per connection, Connection: close responses.
/// </summary>
public sealed class LoopbackHttpServer : IAsyncDisposable, IDisposable
{
    public const int MaxRequestBodyBytes = 64 * 1024;
    public const int MaxRequestLineBytes = 8 * 1024;
    public const int MaxHeaderBytes = 32 * 1024;
    public const int MaxHeaderCount = 100;
    private const int MaxEarlyBodyDrainBytes = 1024 * 1024;

    private static readonly TimeSpan DefaultConnectionTimeout = TimeSpan.FromSeconds(10);
    private static readonly byte[] HeaderTerminator = "\r\n\r\n"u8.ToArray();

    private readonly Func<RpcRequest, CancellationToken, Task<RpcResponse>> _handler;
    private readonly ILogger _logger;
    private readonly TimeSpan _connectionTimeout;
    private readonly object _gate = new();
    private readonly object _inflightGate = new();
    private readonly HashSet<Task> _inflight = [];
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private int _port;
    private bool _started;

    public LoopbackHttpServer(
        Func<RpcRequest, CancellationToken, Task<RpcResponse>> handler,
        ILogger? logger = null,
        TimeSpan? connectionTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handler = handler;
        _logger = logger ?? NullLogger.Instance;
        _connectionTimeout = connectionTimeout ?? DefaultConnectionTimeout;
        if (_connectionTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(connectionTimeout),
                "Connection timeout must be positive.");
        }
    }

    public int Port
    {
        get
        {
            lock (_gate)
            {
                return _port;
            }
        }
    }

    public string BaseUrl => $"http://127.0.0.1:{Port.ToString(CultureInfo.InvariantCulture)}";

    public void Start()
    {
        lock (_gate)
        {
            if (_started)
            {
                throw new InvalidOperationException("LoopbackHttpServer is already started.");
            }

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            _listener = listener;
            _port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _cts = new CancellationTokenSource();
            _started = true;
            _acceptLoop = AcceptLoopAsync(listener, _cts.Token);
        }
    }

    public async Task StopAsync()
    {
        TcpListener? listener;
        CancellationTokenSource? cts;
        Task? acceptLoop;
        lock (_gate)
        {
            if (!_started)
            {
                return;
            }

            _started = false;
            listener = _listener;
            _listener = null;
            cts = _cts;
            _cts = null;
            acceptLoop = _acceptLoop;
            _acceptLoop = null;
        }

        cts?.Cancel();
        try
        {
            listener?.Stop();
        }
        catch (SocketException)
        {
        }

        if (acceptLoop is not null)
        {
            try
            {
                await acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }

        Task[] inflight;
        lock (_inflightGate)
        {
            inflight = [.. _inflight];
        }

        if (inflight.Length > 0)
        {
            try
            {
                await Task.WhenAll(inflight).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
            }
        }

        cts?.Dispose();
    }

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            Task task = HandleConnectionAsync(client, ct);
            lock (_inflightGate)
            {
                _inflight.Add(task);
            }

            _ = task.ContinueWith(
                completed =>
                {
                    lock (_inflightGate)
                    {
                        _inflight.Remove(completed);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                using NetworkStream stream = client.GetStream();
                using var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectionCts.CancelAfter(_connectionTimeout);
                CancellationToken connectionToken = connectionCts.Token;

                bool readingRequest = true;
                RpcResponse? response;
                try
                {
                    (RpcRequest? request, RpcResponse? earlyResponse) =
                        await ReadRequestAsync(stream, connectionToken).ConfigureAwait(false);
                    readingRequest = false;
                    if (earlyResponse is not null)
                    {
                        response = earlyResponse;
                    }
                    else if (request is null)
                    {
                        return;
                    }
                    else
                    {
                        response = await _handler(request, connectionToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (
                    !ct.IsCancellationRequested && connectionCts.IsCancellationRequested)
                {
                    if (readingRequest)
                    {
                        await TryWriteTimeoutResponseAsync(stream).ConfigureAwait(false);
                    }

                    return;
                }

                await WriteResponseAsync(stream, response, connectionToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private static async Task TryWriteTimeoutResponseAsync(NetworkStream stream)
    {
        try
        {
            using var writeCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            RpcResponse response = EarlyError(
                408,
                MemoryErrorCodes.Timeout,
                "Request timed out",
                "Send a complete HTTP request within the connection timeout.");
            await WriteResponseAsync(stream, response, writeCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (
            ex is OperationCanceledException
                or IOException
                or SocketException
                or ObjectDisposedException)
        {
        }
    }

    private static async Task<(RpcRequest? Request, RpcResponse? EarlyResponse)> ReadRequestAsync(
        NetworkStream stream,
        CancellationToken ct)
    {
        byte[] buffer = new byte[4096];
        using var collected = new MemoryStream();
        int headerEnd = -1;
        bool firstCrlfSeen = false;

        while (headerEnd < 0)
        {
            int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                if (collected.Length == 0)
                {
                    return (null, null);
                }

                return (null, EarlyError(400, "invalid_json", "Incomplete request headers", "Send a complete HTTP/1.1 request."));
            }

            collected.Write(buffer, 0, read);
            byte[] bytes = collected.GetBuffer();
            int length = (int)collected.Length;
            headerEnd = IndexOf(bytes, length, HeaderTerminator);
            if (!firstCrlfSeen)
            {
                int crlf = IndexOf(bytes, length, "\r\n"u8.ToArray());
                if (crlf >= 0)
                {
                    firstCrlfSeen = true;
                    if (crlf > MaxRequestLineBytes)
                    {
                        return (null, EarlyError(400, "invalid_json", "Request line is too long", "Send a shorter request line."));
                    }
                }
                else if (length > MaxRequestLineBytes)
                {
                    return (null, EarlyError(400, "invalid_json", "Request line is too long", "Send a shorter request line."));
                }
            }

            if (headerEnd < 0 && length > MaxHeaderBytes)
            {
                return (null, EarlyError(400, "invalid_json", "Request headers are too large", "Send smaller request headers."));
            }
        }

        if (headerEnd > MaxHeaderBytes)
        {
            return (null, EarlyError(400, "invalid_json", "Request headers are too large", "Send smaller request headers."));
        }

        byte[] all = collected.GetBuffer();
        int totalLength = (int)collected.Length;
        string headerText = Encoding.Latin1.GetString(all, 0, headerEnd);
        string[] lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0 || lines[0].Length == 0)
        {
            return (null, EarlyError(400, "invalid_json", "Malformed request line", "Send an HTTP/1.1 request line."));
        }

        string[] requestParts = lines[0].Split(' ');
        if (requestParts.Length != 3 || requestParts[0].Length == 0 || requestParts[1].Length == 0)
        {
            return (null, EarlyError(400, "invalid_json", "Malformed request line", "Send an HTTP/1.1 request line."));
        }

        string method = requestParts[0].ToUpperInvariant();
        string target = requestParts[1];
        string version = requestParts[2];
        if (!string.Equals(version, "HTTP/1.1", StringComparison.Ordinal))
        {
            return (null, EarlyError(400, "invalid_json", "Only HTTP/1.1 is supported", "Connect with HTTP/1.1."));
        }

        if (!target.StartsWith('/'))
        {
            return (null, EarlyError(400, "invalid_json", "Malformed request target", "Send a path starting with /."));
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int headerCount = 0;
        for (int index = 1; index < lines.Length; index++)
        {
            string line = lines[index];
            if (line.Length == 0)
            {
                continue;
            }

            headerCount++;
            if (headerCount > MaxHeaderCount)
            {
                return (null, EarlyError(400, "invalid_json", "Too many request headers", "Send at most 100 headers."));
            }

            int colon = line.IndexOf(':');
            if (colon <= 0)
            {
                return (null, EarlyError(400, "invalid_json", "Malformed request header", "Use Name: value header lines."));
            }

            string name = line[..colon].Trim();
            string value = line[(colon + 1)..].Trim();
            if (!headers.ContainsKey(name))
            {
                headers[name] = value;
            }
        }

        if (headers.TryGetValue("Transfer-Encoding", out string? transferEncoding)
            && transferEncoding.Length > 0)
        {
            return (null, EarlyError(
                400,
                "invalid_json",
                "Chunked transfer encoding is not supported",
                "Send the request body with Content-Length."));
        }

        int headerBytesConsumed = headerEnd + HeaderTerminator.Length;
        int leftover = totalLength - headerBytesConsumed;
        int contentLength = 0;
        if (headers.TryGetValue("Content-Length", out string? contentLengthText))
        {
            if (!int.TryParse(
                    contentLengthText,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out contentLength)
                || contentLength < 0)
            {
                return (null, EarlyError(400, "invalid_json", "Invalid Content-Length header", "Send a valid Content-Length header."));
            }

            if (contentLength > MaxRequestBodyBytes)
            {
                await DrainEarlyBodyAsync(stream, leftover, contentLength, ct).ConfigureAwait(false);
                return (null, new RpcResponse
                {
                    Status = 413,
                    Body = new JsonObject
                    {
                        ["ok"] = false,
                        ["code"] = "payload_too_large",
                        ["message"] = "Request body exceeds the 64 KB limit",
                        ["hint"] = "Send a smaller ops payload.",
                    },
                });
            }
        }

        byte[] body = contentLength == 0 ? [] : new byte[contentLength];
        int copied = 0;
        if (leftover > 0 && body.Length > 0)
        {
            copied = Math.Min(leftover, body.Length);
            Buffer.BlockCopy(all, headerBytesConsumed, body, 0, copied);
        }

        while (copied < body.Length)
        {
            int read = await stream.ReadAsync(body.AsMemory(copied, body.Length - copied), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return (null, EarlyError(400, "invalid_json", "Incomplete request body", "Send the declared Content-Length bytes."));
            }

            copied += read;
        }

        int question = target.IndexOf('?');
        string rawPath = question >= 0 ? target[..question] : target;
        string rawQuery = question >= 0 ? target[(question + 1)..] : "";
        string path = DecodeComponent(rawPath);
        var request = new RpcRequest
        {
            Method = method,
            Path = path,
            Query = ParseQuery(rawQuery),
            Headers = headers,
            Body = body,
        };
        return (request, null);
    }

    private static async Task DrainEarlyBodyAsync(
        NetworkStream stream,
        int alreadyBuffered,
        int contentLength,
        CancellationToken ct)
    {
        int remainingContent = Math.Max(0, contentLength - Math.Max(0, alreadyBuffered));
        int toDrain = Math.Min(remainingContent, MaxEarlyBodyDrainBytes);
        if (toDrain <= 0)
        {
            return;
        }

        using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        drainCts.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            byte[] scratch = new byte[Math.Min(8192, toDrain)];
            int remaining = toDrain;
            while (remaining > 0)
            {
                int read = await stream
                    .ReadAsync(scratch.AsMemory(0, Math.Min(scratch.Length, remaining)), drainCts.Token)
                    .ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                remaining -= read;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
    }

    private static RpcResponse EarlyError(int status, string code, string message, string hint)
    {
        var error = new MemoryOpError(code, message, hint);
        return RpcResponse.Json(status, MemoryJson.ErrorPayload(error, includeDetailsWhenNull: true));
    }

    private static int IndexOf(byte[] haystack, int length, byte[] needle)
    {
        if (needle.Length == 0 || length < needle.Length)
        {
            return -1;
        }

        int limit = length - needle.Length;
        for (int i = 0; i <= limit; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return i;
            }
        }

        return -1;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(query))
        {
            return result;
        }

        foreach (string part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = part.IndexOf('=');
            string rawKey = equals >= 0 ? part[..equals] : part;
            string rawValue = equals >= 0 ? part[(equals + 1)..] : "";
            string key = DecodeComponent(rawKey);
            string value = DecodeComponent(rawValue);
            if (!result.ContainsKey(key))
            {
                result[key] = value;
            }
        }

        return result;
    }

    private static string DecodeComponent(string raw)
    {
        string replaced = raw.Replace('+', ' ');
        try
        {
            return Uri.UnescapeDataString(replaced);
        }
        catch (UriFormatException)
        {
            return replaced;
        }
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        RpcResponse response,
        CancellationToken ct)
    {
        string body = response.SerializeBody();
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        string head = $"HTTP/1.1 {response.Status.ToString(CultureInfo.InvariantCulture)} {ReasonPhrase(response.Status)}\r\n"
            + $"Content-Type: {response.ContentType}\r\n"
            + $"Content-Length: {bodyBytes.Length.ToString(CultureInfo.InvariantCulture)}\r\n"
            + "Connection: close\r\n"
            + "\r\n";
        byte[] headBytes = Encoding.ASCII.GetBytes(head);
        await stream.WriteAsync(headBytes, ct).ConfigureAwait(false);
        await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string ReasonPhrase(int status) => status switch
    {
        200 => "OK",
        202 => "Accepted",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        409 => "Conflict",
        412 => "Precondition Failed",
        408 => "Request Timeout",
        413 => "Payload Too Large",
        422 => "Unprocessable Entity",
        423 => "Locked",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        504 => "Gateway Timeout",
        _ => "Status",
    };
}
