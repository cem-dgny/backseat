using System.Text;
using Backseat.Core.Storage;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Storage;

public sealed class AtomicFileStoreTests
{
    [Fact]
    public void WriteText_creates_parent_directories_and_writes_utf8_without_bom()
    {
        using var temp = new TempDirectory();
        string target = temp.Combine("nested", "dir", "config.toml");
        const string content = "title = \"caf\u00e9\"\nline = 2\n";

        new AtomicFileStore().WriteText(target, content);

        Assert.True(File.Exists(target));
        byte[] bytes = File.ReadAllBytes(target);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal(content, Encoding.UTF8.GetString(bytes));
        Assert.Equal([target], Directory.GetFiles(Path.GetDirectoryName(target)!));
    }

    [Fact]
    public void WriteText_replaces_existing_file_and_leaves_no_temp_files()
    {
        using var temp = new TempDirectory();
        string target = temp.WriteFile("config.toml", "old = true\n");

        new AtomicFileStore().WriteText(target, "new = true\n");

        Assert.Equal("new = true\n", File.ReadAllText(target));
        string[] files = Directory.GetFiles(temp.Root);
        Assert.Single(files);
        Assert.Equal(target, files[0]);
    }

    [Fact]
    public void WriteText_retries_target_sharing_lock_then_succeeds()
    {
        using var temp = new TempDirectory();
        string target = temp.WriteFile("config.toml", "old\n");
        using var hold = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.None);
        int retryCount = 0;
        var store = new AtomicFileStore(
            onReplaceRetry: (_, _) =>
            {
                retryCount++;
                hold.Dispose();
            },
            sleep: _ => { });

        store.WriteText(target, "replaced\n");

        Assert.True(retryCount >= 1);
        Assert.Equal("replaced\n", File.ReadAllText(target));
        Assert.Single(Directory.GetFiles(temp.Root));
    }

    [Fact]
    public void WriteText_cleans_up_temp_file_when_replace_fails()
    {
        using var temp = new TempDirectory();
        string target = temp.WriteFile("config.toml", "original\n");
        var store = new AtomicFileStore();

        using (var hold = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Exception? failure = Record.Exception(() => store.WriteText(target, "cannot replace\n"));
            Assert.True(failure is IOException or UnauthorizedAccessException, $"Unexpected exception: {failure}");
        }

        Assert.Equal("original\n", File.ReadAllText(target));
        string[] files = Directory.GetFiles(temp.Root);
        Assert.Single(files);
        Assert.Equal(target, files[0]);
    }
}
