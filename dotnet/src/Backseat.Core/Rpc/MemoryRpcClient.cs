using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;

namespace Backseat.Core.Rpc;

/// <summary>
/// Loopback HTTP client for the memory RPC. Disables proxies and maps transport
/// failures to the documented timeout/unreachable memory errors.
/// </summary>
public sealed class MemoryRpcClient : IDisposable
{
    private const string TokenHeader = "X-Backseat-Mem-Token";

    private readonly HttpClient _client;
    private readonly string _baseUrl;
    private readonly string _token;
    private bool _disposed;

    public MemoryRpcClient(string baseUrl, string? token = null, HttpMessageHandler? handler = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseUrl);
        _baseUrl = baseUrl.Trim().TrimEnd('/');
        _token = token?.Trim() ?? "";
        HttpMessageHandler effectiveHandler = handler ?? new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        _client = new HttpClient(effectiveHandler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public string BaseUrl => _baseUrl;

    public Task<RpcHttpResult> GetAsync(
        string pathAndQuery,
        TimeSpan timeout,
        CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, pathAndQuery, null, timeout, ct);

    public Task<RpcHttpResult> PostJsonAsync(
        string pathAndQuery,
        JsonObject body,
        TimeSpan timeout,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        string json = MemoryJson.Serialize(body);
        return SendAsync(HttpMethod.Post, pathAndQuery, json, timeout, ct);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client.Dispose();
    }

    private async Task<RpcHttpResult> SendAsync(
        HttpMethod method,
        string pathAndQuery,
        string? jsonBody,
        TimeSpan timeout,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string url = _baseUrl + pathAndQuery;
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (_token.Length > 0)
        {
            request.Headers.TryAddWithoutValidation(TokenHeader, _token);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }

        if (jsonBody is not null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Content = content;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            using HttpResponseMessage response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                .ConfigureAwait(false);
            byte[] bodyBytes = await response.Content
                .ReadAsByteArrayAsync(timeoutCts.Token)
                .ConfigureAwait(false);
            return new RpcHttpResult((int)response.StatusCode, Encoding.UTF8.GetString(bodyBytes));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.Timeout,
                "Backseat did not answer in time",
                "Make sure Backseat is running and not blocked, then retry.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            throw Unreachable(url, ex);
        }
        catch (IOException ex)
        {
            throw Unreachable(url, ex);
        }
        catch (SocketException ex)
        {
            throw Unreachable(url, ex);
        }
    }

    private static MemoryOpError Unreachable(string url, Exception ex) =>
        new(
            MemoryErrorCodes.Unreachable,
            $"Could not reach Backseat at {url}",
            "Make sure Backseat is running and the memory URL is correct.",
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["reason"] = ex.Message,
            });
}
