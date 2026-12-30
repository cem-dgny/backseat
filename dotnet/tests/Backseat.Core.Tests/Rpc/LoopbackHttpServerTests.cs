using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Rpc;
using Xunit;

namespace Backseat.Core.Tests.Rpc;

public sealed class LoopbackHttpServerTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Stalled_client_times_out_with_408_or_clean_close()
    {
        await using var server = new LoopbackHttpServer(
            (_, _) => Task.FromResult(RpcResponse.Json(200, new JsonObject { ["ok"] = true })),
            connectionTimeout: TimeSpan.FromMilliseconds(200));
        server.Start();

        using var tcp = new TcpClient();
        Stopwatch stopwatch = Stopwatch.StartNew();
        await tcp.ConnectAsync("127.0.0.1", server.Port);
        using NetworkStream stream = tcp.GetStream();
        byte[] partial = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: 127.0.0.1\r\n");
        await stream.WriteAsync(partial);
        await stream.FlushAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var received = new MemoryStream();
        byte[] buffer = new byte[1024];
        while (true)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer, cts.Token);
            }
            catch (IOException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            if (read == 0)
            {
                break;
            }

            received.Write(buffer, 0, read);
        }

        stopwatch.Stop();
        Assert.True(stopwatch.Elapsed < SlowCiTimeout, $"connection took {stopwatch.Elapsed}");
        string response = Encoding.ASCII.GetString(received.ToArray());
        if (response.Length > 0)
        {
            Assert.StartsWith("HTTP/1.1 408 Request Timeout\r\n", response, StringComparison.Ordinal);
        }
    }
}
