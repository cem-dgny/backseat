using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Updates;

namespace Backseat.Core.Tests.Updates;

internal sealed record CapturedRequest(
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

internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
    private readonly List<CapturedRequest> _requests = [];

    public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : this((request, _) => Task.FromResult(responder(request)))
    {
    }

    public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        _responder = responder;
    }

    public IReadOnlyList<CapturedRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return _requests.ToArray();
            }
        }
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
        {
            headers[header.Key] = header.Value.ToArray();
        }

        if (request.Content is not null)
        {
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Content.Headers)
            {
                headers[header.Key] = header.Value.ToArray();
            }
        }

        lock (_requests)
        {
            _requests.Add(new CapturedRequest(
                request.Method,
                request.RequestUri ?? new Uri("https://invalid.local/", UriKind.Absolute),
                headers));
        }

        return _responder(request, cancellationToken);
    }
}

internal sealed class TrackingHttpMessageHandler : HttpMessageHandler
{
    public bool Disposed { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}

internal sealed class FixedClock : IClock
{
    public FixedClock(DateTimeOffset utcNow)
    {
        UtcNow = utcNow;
    }

    public DateTimeOffset UtcNow { get; set; }

    public double MonotonicSeconds => 0;

    public double UnixSeconds => UtcNow.ToUnixTimeMilliseconds() / 1000.0;
}

internal sealed class FakeReleaseClient : IGitHubReleaseClient
{
    private readonly object _gate = new();
    private readonly Queue<Func<string?, CancellationToken, Task<GitHubReleaseFetchResult>>> _responders = new();

    public List<string?> RequestedETags { get; } = [];

    public FakeReleaseClient Enqueue(Func<string?, CancellationToken, Task<GitHubReleaseFetchResult>> responder)
    {
        lock (_gate)
        {
            _responders.Enqueue(responder);
        }

        return this;
    }

    public FakeReleaseClient EnqueueResult(GitHubReleaseFetchResult result) =>
        Enqueue((_, _) => Task.FromResult(result));

    public FakeReleaseClient EnqueueThrows(Exception exception) =>
        Enqueue((_, _) => Task.FromException<GitHubReleaseFetchResult>(exception));

    public Task<GitHubReleaseFetchResult> FetchReleasesAsync(string? etag, CancellationToken ct = default)
    {
        Func<string?, CancellationToken, Task<GitHubReleaseFetchResult>> responder;
        lock (_gate)
        {
            RequestedETags.Add(etag);
            if (_responders.Count == 0)
            {
                throw new InvalidOperationException("No fake release response was queued.");
            }

            responder = _responders.Dequeue();
        }

        return responder.Invoke(etag, ct);
    }
}

internal sealed class FakeStateStore : IUpdateStateStore
{
    private readonly object _gate = new();
    public UpdatePreferences Preferences { get; set; } = new();

    public List<UpdatePreferences> Saved { get; } = [];

    public bool ThrowOnSave { get; set; }

    public Func<UpdatePreferences, CancellationToken, Task>? SaveHandler { get; set; }

    public UpdatePreferences Load() => Preferences;

    public async Task SaveAsync(UpdatePreferences preferences, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Func<UpdatePreferences, CancellationToken, Task>? handler = SaveHandler;
        if (handler is not null)
        {
            await handler(preferences, ct).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        if (ThrowOnSave)
        {
            throw new IOException("Simulated state write failure.");
        }

        lock (_gate)
        {
            Preferences = preferences;
            Saved.Add(preferences);
        }
    }
}

internal sealed class FakeInstallModeDetector : IInstallModeDetector
{
    public FakeInstallModeDetector(UpdateInstallMode mode)
    {
        Mode = mode;
    }

    public UpdateInstallMode Mode { get; set; }

    public UpdateInstallMode Detect() => Mode;
}

internal sealed class RecordingProgress : IProgress<UpdateDownloadProgress>
{
    private readonly List<UpdateDownloadProgress> _reports = [];

    public IReadOnlyList<UpdateDownloadProgress> Reports => _reports;

    public Action<UpdateDownloadProgress>? OnReport { get; set; }

    public void Report(UpdateDownloadProgress value)
    {
        _reports.Add(value);
        OnReport?.Invoke(value);
    }
}

internal sealed class NoLengthContent : HttpContent
{
    private readonly byte[] _payload;

    public NoLengthContent(byte[] payload)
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

internal static class UpdateTestData
{
    public const string DefaultOwner = "cem-dgny";
    public const string DefaultRepo = "backseat";

    public static Uri ReleasePage(string tag) =>
        new($"https://github.com/{DefaultOwner}/{DefaultRepo}/releases/tag/{tag}", UriKind.Absolute);

    public static Uri ReleaseAssetUrl(string tag, string fileName) =>
        new($"https://github.com/{DefaultOwner}/{DefaultRepo}/releases/download/{tag}/{fileName}", UriKind.Absolute);

    public static string SetupName(SemVer version) => $"Backseat-v{version}-Setup.exe";

    public static string PortableName(SemVer version) => $"Backseat-v{version}-win-x64.zip";

    public static GitHubReleaseInfo CreateRelease(
        string tag,
        bool isPrerelease = false,
        bool includeSetup = true,
        bool includePortable = true,
        bool includeChecksums = true,
        string? setupNameOverride = null,
        string? checksumsNameOverride = null,
        Uri? htmlUrlOverride = null)
    {
        SemVer version = SemVer.Parse(tag);
        string setupName = setupNameOverride ?? SetupName(version);
        string portableName = PortableName(version);
        string checksumsName = checksumsNameOverride ?? UpdateLimits.ChecksumsFileName;

        UpdateAssetInfo? setup = includeSetup
            ? new UpdateAssetInfo(setupName, ReleaseAssetUrl(tag, setupName), 123456)
            : null;
        UpdateAssetInfo? portable = includePortable
            ? new UpdateAssetInfo(portableName, ReleaseAssetUrl(tag, portableName), 654321)
            : null;
        UpdateAssetInfo? checksums = includeChecksums
            ? new UpdateAssetInfo(checksumsName, ReleaseAssetUrl(tag, checksumsName), 128)
            : null;

        return new GitHubReleaseInfo(
            tag,
            version,
            isPrerelease,
            $"Backseat {tag}",
            $"Release notes for {tag}",
            htmlUrlOverride ?? ReleasePage(tag),
            new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            setup,
            portable,
            checksums);
    }

    public static JsonObject AssetNode(string name, string url, long size) => new()
    {
        ["name"] = name,
        ["browser_download_url"] = url,
        ["size"] = size,
    };

    public static JsonObject AssetNodeWithOverride(string name, string url, object? size)
    {
        var node = new JsonObject
        {
            ["name"] = name,
            ["browser_download_url"] = url,
        };
        if (size is long sizeValue)
        {
            node["size"] = sizeValue;
        }
        else if (size is int intValue)
        {
            node["size"] = intValue;
        }

        return node;
    }

    public static JsonObject ReleaseNode(
        string tag,
        bool draft = false,
        bool prerelease = false,
        string? name = null,
        string? body = "",
        string? htmlUrl = null,
        bool includeHtmlUrl = true,
        string? publishedAt = "2026-01-02T03:04:05Z",
        bool includePublishedAt = true,
        params JsonObject[] assets)
    {
        var node = new JsonObject
        {
            ["tag_name"] = tag,
            ["draft"] = draft,
            ["prerelease"] = prerelease,
            ["name"] = name ?? $"Backseat {tag}",
            ["body"] = body ?? string.Empty,
        };

        if (includeHtmlUrl)
        {
            node["html_url"] = htmlUrl ?? ReleasePage(tag).AbsoluteUri;
        }

        if (includePublishedAt && publishedAt is not null)
        {
            node["published_at"] = publishedAt;
        }

        var assetArray = new JsonArray();
        foreach (JsonObject asset in assets)
        {
            assetArray.Add(asset);
        }

        node["assets"] = assetArray;
        return node;
    }

    public static string ReleasesJson(params JsonObject[] releases)
    {
        var array = new JsonArray();
        foreach (JsonObject release in releases)
        {
            array.Add(release);
        }

        return array.ToJsonString();
    }

    public static string ToSha256Hex(byte[] data) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();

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
        catch (IOException)
        {
            // Best-effort cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

}
