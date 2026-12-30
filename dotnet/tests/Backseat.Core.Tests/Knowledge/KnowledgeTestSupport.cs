using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Knowledge;

namespace Backseat.Core.Tests.Knowledge;

internal sealed record KnowledgeCapturedRequest(
    HttpMethod Method,
    Uri RequestUri,
    IReadOnlyDictionary<string, string[]> Headers)
{
    public bool HasHeader(string name) => Headers.ContainsKey(name);

    public string? GetHeaderValue(string name) =>
        Headers.TryGetValue(name, out string[]? values) && values.Length > 0 ? values[0] : null;

    public string[] GetHeaderValues(string name) =>
        Headers.TryGetValue(name, out string[]? values) ? values : [];
}

internal sealed class KnowledgeHttpHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
    private readonly List<KnowledgeCapturedRequest> _requests = [];

    public KnowledgeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : this((request, _) => Task.FromResult(responder(request)))
    {
    }

    public KnowledgeHttpHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        _responder = responder;
    }

    public IReadOnlyList<KnowledgeCapturedRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return _requests.ToArray();
            }
        }
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
        {
            headers[header.Key] = new[] { string.Join(" ", header.Value) };
        }

        if (request.Content is not null)
        {
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Content.Headers)
            {
                headers[header.Key] = new[] { string.Join(" ", header.Value) };
            }
        }

        lock (_requests)
        {
            _requests.Add(new KnowledgeCapturedRequest(
                request.Method,
                request.RequestUri ?? new Uri("https://invalid.local/", UriKind.Absolute),
                headers));
        }

        return _responder(request, cancellationToken);
    }
}

internal sealed class KnowledgeTestClock : IClock
{
    public KnowledgeTestClock(DateTimeOffset utcNow)
    {
        UtcNow = utcNow;
    }

    public DateTimeOffset UtcNow { get; set; }

    public double MonotonicSeconds => 0;

    public double UnixSeconds => UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    public void Advance(TimeSpan delta)
    {
        UtcNow = UtcNow.Add(delta);
    }
}

internal sealed class KnowledgeNoLengthContent : HttpContent
{
    private readonly byte[] _payload;

    public KnowledgeNoLengthContent(byte[] payload)
    {
        _payload = payload;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        stream.WriteAsync(_payload, 0, _payload.Length);

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}

internal sealed class KnowledgeLyingLengthContent : HttpContent
{
    private readonly byte[] _payload;

    public KnowledgeLyingLengthContent(byte[] payload, long declaredLength)
    {
        _payload = payload;
        Headers.ContentLength = declaredLength;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        stream.WriteAsync(_payload, 0, _payload.Length);

    protected override bool TryComputeLength(out long length)
    {
        length = 5;
        return true;
    }
}

internal static class KnowledgeHttp
{
    public static HttpResponseMessage OkJson(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    public static HttpResponseMessage JsonStatus(HttpStatusCode statusCode, string json) =>
        new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    public static HttpResponseMessage OkBytes(byte[] bytes, string contentType = "image/png")
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    public static HttpResponseMessage Redirect(HttpStatusCode statusCode, string location)
    {
        var response = new HttpResponseMessage(statusCode);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    public static HttpResponseMessage RedirectRaw(HttpStatusCode statusCode, string location)
    {
        var response = new HttpResponseMessage(statusCode);
        response.Headers.TryAddWithoutValidation("Location", location);
        return response;
    }

    public static string? GetQueryParameter(Uri uri, string name)
    {
        string query = uri.Query;
        if (query.StartsWith('?'))
        {
            query = query[1..];
        }

        foreach (string part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = part.IndexOf('=');
            string rawKey = equals < 0 ? part : part[..equals];
            string rawValue = equals < 0 ? string.Empty : part[(equals + 1)..];
            if (string.Equals(
                Uri.UnescapeDataString(rawKey),
                name,
                StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(rawValue);
            }
        }

        return null;
    }

    public static byte[] Png(int length = 128)
    {
        byte[] data = new byte[Math.Max(length, 8)];
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        signature.CopyTo(data, 0);
        for (int i = 8; i < data.Length; i++)
        {
            data[i] = (byte)(i % 251);
        }

        return data;
    }

    public static byte[] Jpeg(int length = 128)
    {
        byte[] data = new byte[Math.Max(length, 3)];
        data[0] = 0xFF;
        data[1] = 0xD8;
        data[2] = 0xFF;
        for (int i = 3; i < data.Length; i++)
        {
            data[i] = (byte)((i * 3) % 251);
        }

        return data;
    }

    public static byte[] Gif(int length = 128)
    {
        byte[] data = new byte[Math.Max(length, 6)];
        byte[] header = Encoding.ASCII.GetBytes("GIF89a");
        header.CopyTo(data, 0);
        for (int i = header.Length; i < data.Length; i++)
        {
            data[i] = (byte)((i * 5) % 251);
        }

        return data;
    }

    public static byte[] Webp(int length = 128)
    {
        byte[] data = new byte[Math.Max(length, 12)];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(data, 0);
        uint payloadSize = (uint)(data.Length - 8);
        data[4] = (byte)(payloadSize & 0xFF);
        data[5] = (byte)((payloadSize >> 8) & 0xFF);
        data[6] = (byte)((payloadSize >> 16) & 0xFF);
        data[7] = (byte)((payloadSize >> 24) & 0xFF);
        Encoding.ASCII.GetBytes("WEBP").CopyTo(data, 8);
        for (int i = 12; i < data.Length; i++)
        {
            data[i] = (byte)((i * 7) % 251);
        }

        return data;
    }

    public static byte[] FakeHtml() =>
        Encoding.UTF8.GetBytes("<!DOCTYPE html><html><body>not an image</body></html>");

    public static byte[] FakeExecutable() =>
        [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00];

    public static bool TryCreateJunction(string linkPath, string targetPath)
    {
        try
        {
            var startInfo = new ProcessStartInfo("cmd.exe")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using Process? process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            if (!process.WaitForExit(5000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // Process already exited.
                }

                return false;
            }

            return process.ExitCode == 0
                && Directory.Exists(linkPath)
                && (File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception
                or InvalidOperationException)
        {
            return false;
        }
    }

    public static void TryDeleteJunction(string linkPath)
    {
        try
        {
            if (Directory.Exists(linkPath))
            {
                Directory.Delete(linkPath, recursive: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }
}

internal static class KnowledgeFixtures
{
    public const string IconFileTitle = "File:Headhunter inventory icon.png";
    public const string IconUrl = "https://www.poe2wiki.net/images/Headhunter_inventory_icon.png";

    public static string HeadhunterItemsJson(
        string description = "A [[Unique|unique]] &quot;belt&quot;",
        string explicitStats = "&lt;br&gt;Grants [[Headhunter|Headhunter's]] buff&lt;br/&gt;[[Wraeclast]]",
        string icon = IconFileTitle)
    {
        var title = new JsonObject
        {
            ["page"] = "Headhunter",
            ["name"] = "Headhunter",
            ["itemClass"] = "Belt",
            ["rarity"] = "Unique",
            ["baseItem"] = "Heavy Belt",
            ["requiredLevel"] = "20",
            ["implicitStats"] = "&lt;span class=\"stat\"&gt;+20 to Strength&lt;/span&gt;",
            ["explicitStats"] = explicitStats,
            ["statText"] = "&lt;span&gt;Some stat&lt;/span&gt;",
            ["description"] = description,
            ["icon"] = icon,
        };
        var root = new JsonObject
        {
            ["cargoquery"] = new JsonArray(new JsonObject { ["title"] = title }),
        };
        return root.ToJsonString();
    }

    public static string SparkSkillJson() =>
        """
        {"cargoquery":[{"title":{"page":"Spark","name":"Spark","description":"Launches [[Projectile|projectiles]] of lightning.","statText":"&lt;span&gt;Deals 12 to 24 lightning damage&lt;/span&gt;&lt;br&gt;Fires 3 projectiles","castTime":"0.8 sec","icon":"File:Spark skill icon.png"}}]}
        """;

    public static string EmptyCargoJson() =>
        """{"cargoquery":[]}""";

    public static string XeshtSearchJson() =>
        """
        {"query":{"search":[{"title":"Xesht, We That Are One"},{"title":"Xesht"}]}}
        """;

    public static string XeshtExtractJson() =>
        """
        {"query":{"pages":{"123":{"pageid":123,"title":"Xesht, We That Are One","extract":"Xesht is a pinnacle boss found in the Breach mechanic. He uses powerful physical slams and breach attacks.","fullurl":"https://www.poe2wiki.net/wiki/Xesht,_We_That_Are_One"}}}}
        """;

    public static string HeadhunterImageInfoJson(
        string url = IconUrl,
        long size = 128,
        string mime = "image/png")
    {
        var page = new JsonObject
        {
            ["pageid"] = 456,
            ["title"] = "File:Headhunter inventory icon.png",
            ["imageinfo"] = new JsonArray(new JsonObject
            {
                ["url"] = url,
                ["size"] = size,
                ["mime"] = mime,
            }),
        };
        var root = new JsonObject
        {
            ["query"] = new JsonObject
            {
                ["pages"] = new JsonObject
                {
                    ["456"] = page,
                },
            },
        };
        return root.ToJsonString();
    }
}
