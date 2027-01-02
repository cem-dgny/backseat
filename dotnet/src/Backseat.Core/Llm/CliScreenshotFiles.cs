using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace Backseat.Core.Llm;

internal sealed class CliScreenshotFiles
{
    private const double StaleShotAgeSeconds = 120.0;

    private readonly string _workdir;
    private readonly ILogger _logger;

    public CliScreenshotFiles(string workdir, ILogger logger)
    {
        _workdir = workdir;
        _logger = logger;
    }

    public void Write(IReadOnlyList<CapturedImage> images, List<string> paths)
    {
        Directory.CreateDirectory(_workdir);
        for (int idx = 0; idx < images.Count; idx++)
        {
            CapturedImage image = images[idx];
            string ext = ExtensionForMime(image.Mime);
            string path = Path.GetFullPath(
                Path.Combine(_workdir, $"shot_{Guid.NewGuid():N}_{idx}.{ext}"));
            paths.Add(path);
            File.WriteAllBytes(path, image.Data);
        }
    }

    private static string ExtensionForMime(string? mime)
    {
        return (mime ?? string.Empty).ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" => "jpg",
            "image/webp" => "webp",
            _ => "png",
        };
    }

    public void Cleanup(IEnumerable<string> paths)
    {
        foreach (string path in paths)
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
                // Still open by a dying CLI on Windows; start() sweeps it later.
                _logger.LogWarning(ex, "Failed to remove temp screenshot {Path}", path);
            }
        }
    }

    public void SweepStale()
    {
        if (!Directory.Exists(_workdir))
        {
            return;
        }

        DateTime cutoff = DateTime.UtcNow.AddSeconds(-StaleShotAgeSeconds);
        IEnumerable<string> candidates;
        try
        {
            candidates = Directory.EnumerateFiles(_workdir, "shot_*");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (string path in candidates)
        {
            try
            {
                if (File.GetLastWriteTimeUtc(path) < cutoff)
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not remove stale screenshot {Path}", path);
            }
        }
    }
}
