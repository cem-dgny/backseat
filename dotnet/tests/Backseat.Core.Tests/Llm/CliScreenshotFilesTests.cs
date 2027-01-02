using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class CliScreenshotFilesTests
{
    [Fact]
    public void Write_creates_shot_files_with_mime_extensions()
    {
        using var temp = new TempDirectory();
        string workdir = temp.Combine("work");
        var files = new CliScreenshotFiles(workdir, NullLogger.Instance);
        var images = new[]
        {
            Image("image/png", "png-bytes"),
            Image("IMAGE/JPEG", "jpeg-bytes"),
            Image("image/jpg", "jpg-bytes"),
            Image("image/webp", "webp-bytes"),
            Image(null, "null-mime"),
            Image("image/gif", "unknown-mime"),
        };
        var paths = new List<string>();

        files.Write(images, paths);

        string resolvedWorkdir = Path.GetFullPath(workdir);
        Assert.Equal(images.Length, paths.Count);
        Assert.All(paths, path =>
        {
            Assert.True(Path.IsPathFullyQualified(path));
            Assert.Equal(resolvedWorkdir, Path.GetDirectoryName(path));
            Assert.StartsWith("shot_", Path.GetFileName(path));
            Assert.True(File.Exists(path));
        });
        Assert.EndsWith(".png", paths[0]);
        Assert.EndsWith(".jpg", paths[1]);
        Assert.EndsWith(".jpg", paths[2]);
        Assert.EndsWith(".webp", paths[3]);
        Assert.EndsWith(".png", paths[4]);
        Assert.EndsWith(".png", paths[5]);
        Assert.Equal("png-bytes", File.ReadAllText(paths[0]));
        Assert.Equal("webp-bytes", File.ReadAllText(paths[3]));
    }

    [Fact]
    public void Cleanup_removes_written_files_after_normal_turn()
    {
        using var temp = new TempDirectory();
        string workdir = temp.Combine("work");
        var files = new CliScreenshotFiles(workdir, NullLogger.Instance);
        var paths = new List<string>();
        files.Write([Image("image/png"), Image("image/webp")], paths);
        string sibling = Path.Combine(workdir, "notes.txt");
        File.WriteAllText(sibling, "keep");

        files.Cleanup(paths);

        Assert.All(paths, path => Assert.False(File.Exists(path)));
        Assert.True(File.Exists(sibling));
    }

    [Fact]
    public void Cleanup_after_cancelled_turn_removes_registered_files()
    {
        using var temp = new TempDirectory();
        string workdir = temp.Combine("work");
        var files = new CliScreenshotFiles(workdir, NullLogger.Instance);
        var paths = new List<string>();
        files.Write([Image("image/png"), Image("image/jpeg")], paths);
        paths.Add(Path.Combine(Path.GetFullPath(workdir), "shot_neverthere_0.png"));
        string unrelated = Path.Combine(workdir, "notes.txt");
        File.WriteAllText(unrelated, "keep");

        files.Cleanup(paths);
        files.Cleanup(paths);

        Assert.All(paths, path => Assert.False(File.Exists(path)));
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public void Partial_write_failure_leaves_written_file_registered_for_cleanup()
    {
        using var temp = new TempDirectory();
        string workdir = temp.Combine("work");
        var files = new CliScreenshotFiles(workdir, NullLogger.Instance);
        var paths = new List<string>();
        var images = new[]
        {
            Image("image/png"),
            new CapturedImage(null!, "image/webp", 0, 0, 0, 0),
            Image("image/jpeg"),
        };

        Assert.Throws<ArgumentNullException>(() => files.Write(images, paths));

        Assert.Equal(2, paths.Count);
        Assert.True(File.Exists(paths[0]));
        Assert.EndsWith(".webp", paths[1]);
        Assert.False(File.Exists(paths[1]));

        files.Cleanup(paths);

        Assert.False(File.Exists(paths[0]));
        Assert.Empty(Directory.GetFiles(workdir));
    }

    [Fact]
    public void SweepStale_removes_only_old_shot_files()
    {
        using var temp = new TempDirectory();
        string workdir = temp.CreateDirectory("work");
        string subdir = Directory.CreateDirectory(Path.Combine(workdir, "nested")).FullName;
        var files = new CliScreenshotFiles(workdir, NullLogger.Instance);
        string stale = Path.Combine(workdir, "shot_deadbeef_0.png");
        string recent = Path.Combine(workdir, "shot_cafebabe_0.png");
        string withinCutoff = Path.Combine(workdir, "shot_inside_0.png");
        string unrelatedOld = Path.Combine(workdir, "notes_old.txt");
        string nestedStale = Path.Combine(subdir, "shot_nested_0.png");
        File.WriteAllText(stale, "old");
        File.WriteAllText(recent, "new");
        File.WriteAllText(withinCutoff, "recent");
        File.WriteAllText(unrelatedOld, "keep");
        File.WriteAllText(nestedStale, "keep");
        DateTime now = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(stale, now.AddMinutes(-10));
        File.SetLastWriteTimeUtc(recent, now);
        File.SetLastWriteTimeUtc(withinCutoff, now.AddSeconds(-60));
        File.SetLastWriteTimeUtc(unrelatedOld, now.AddHours(-1));
        File.SetLastWriteTimeUtc(nestedStale, now.AddHours(-1));

        files.SweepStale();

        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(withinCutoff));
        Assert.True(File.Exists(unrelatedOld));
        Assert.True(File.Exists(nestedStale));
    }

    [Fact]
    public void SweepStale_does_nothing_when_workdir_is_missing()
    {
        using var temp = new TempDirectory();
        string workdir = temp.Combine("missing");
        var files = new CliScreenshotFiles(workdir, NullLogger.Instance);

        files.SweepStale();

        Assert.False(Directory.Exists(workdir));
    }

    private static CapturedImage Image(string? mime, string content = "image-bytes")
        => new(Encoding.UTF8.GetBytes(content), mime!, 0, 0, 0, 0);
}
