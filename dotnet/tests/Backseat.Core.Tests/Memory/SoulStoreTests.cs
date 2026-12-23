using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class SoulStoreTests
{
    [Fact]
    public void Default_template_is_embedded_and_has_zero_em_dashes()
    {
        string template = SoulStore.LoadDefaultTemplate();
        Assert.Contains("# Backseat Soul", template, StringComparison.Ordinal);
        Assert.Contains("## Who I Am", template, StringComparison.Ordinal);
        Assert.Contains("## Never", template, StringComparison.Ordinal);
        Assert.DoesNotContain('\u2014', template);
        Assert.DoesNotContain('\r', template);
    }

    [Fact]
    public void Read_missing_returns_default_in_memory_without_creating_file()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Root, "SOUL.md");
        var store = new SoulStore(path);

        SoulDocument doc = store.Read();
        Assert.False(doc.Exists);
        Assert.True(doc.IsDefault);
        Assert.Equal(SoulStore.LoadDefaultTemplate(), doc.Content);
        Assert.False(File.Exists(path));
        Assert.Equal(Path.GetFullPath(path), doc.Path);
    }

    [Fact]
    public void EnsureSeeded_creates_expected_template_once()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Root, "SOUL.md");
        var store = new SoulStore(path);

        Assert.True(store.EnsureSeeded());
        Assert.True(File.Exists(path));
        string text = File.ReadAllText(path);
        Assert.Equal(SoulStore.LoadDefaultTemplate(), text);
        Assert.DoesNotContain('\u2014', text);
        byte[] bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

        Assert.False(store.EnsureSeeded());
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact]
    public void EnsureSeeded_never_overwrites_existing_custom_file()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("custom/SOUL.md", "# Owner soul\n");
        var store = new SoulStore(path);

        Assert.False(store.EnsureSeeded());
        Assert.Equal("# Owner soul\n", File.ReadAllText(path));
        SoulDocument doc = store.Read();
        Assert.True(doc.Exists);
        Assert.False(doc.IsDefault);
        Assert.Equal("# Owner soul\n", doc.Content);
    }

    [Fact]
    public void Save_validates_caps_null_bytes_and_em_dashes()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Root, "SOUL.md");
        var store = new SoulStore(path);

        MemoryOpError tooBig = Assert.Throws<MemoryOpError>(() =>
            store.Save(new string('a', SoulStore.MaxBytes + 1)));
        Assert.Equal(MemoryErrorCodes.ValidationError, tooBig.Code);

        MemoryOpError emDash = Assert.Throws<MemoryOpError>(() => store.Save("bad \u2014 dash"));
        Assert.Equal(MemoryErrorCodes.ValidationError, emDash.Code);

        MemoryOpError nullByte = Assert.Throws<MemoryOpError>(() => store.Save("bad\0byte"));
        Assert.Equal(MemoryErrorCodes.ValidationError, nullByte.Code);

        Assert.False(File.Exists(path));
        string max = new('a', SoulStore.MaxBytes);
        store.Save(max);
        Assert.Equal(max, File.ReadAllText(path));
        byte[] bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
    }

    [Fact]
    public void Save_fires_soul_changed_only_when_content_differs()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Root, "SOUL.md");
        var store = new SoulStore(path);
        var events = new List<SoulDocument>();
        store.SoulChanged += events.Add;

        SoulDocument saved = store.Save("# Custom soul\n");
        Assert.Single(events);
        Assert.Equal("# Custom soul\n", saved.Content);
        Assert.True(saved.Exists);
        Assert.False(saved.IsDefault);
        Assert.True(saved.SizeBytes > 0);

        store.Save("# Custom soul\n");
        Assert.Single(events);

        store.Save("# Second soul\n");
        Assert.Equal(2, events.Count);
        Assert.Equal("# Second soul\n", events[^1].Content);
    }

    [Fact]
    public void ResetToDefault_restores_exact_template()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Root, "SOUL.md");
        var store = new SoulStore(path);
        store.Save("# Owner edit\n");
        var events = new List<SoulDocument>();
        store.SoulChanged += events.Add;

        SoulDocument reset = store.ResetToDefault();
        Assert.True(reset.IsDefault);
        Assert.Equal(SoulStore.LoadDefaultTemplate(), reset.Content);
        Assert.Equal(SoulStore.LoadDefaultTemplate(), File.ReadAllText(path));
        Assert.Single(events);
    }

    [Fact]
    public void RefreshIfChanged_detects_external_edit_once()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Root, "SOUL.md");
        var store = new SoulStore(path);
        store.EnsureSeeded();
        store.Read();
        var events = new List<SoulDocument>();
        store.SoulChanged += events.Add;

        Assert.Null(store.RefreshIfChanged());
        Thread.Sleep(20);
        File.WriteAllText(path, "# Externally edited\n");

        SoulDocument? changed = store.RefreshIfChanged();
        Assert.NotNull(changed);
        Assert.Equal("# Externally edited\n", changed!.Content);
        Assert.Single(events);
        Assert.Null(store.RefreshIfChanged());
        Assert.Single(events);
        Assert.Equal(1, Encoding.UTF8.GetByteCount(events[0].Content) > 0 ? 1 : 0);
    }

    [Fact]
    public void SoulChanged_is_invoked_outside_lock_for_save_and_external_refresh()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Root, "SOUL.md");
        var store = new SoulStore(path);
        store.EnsureSeeded();
        store.Read();
        var results = new List<bool>();
        store.SoulChanged += _ =>
        {
            Task<bool> probe = Task.Run(() =>
            {
                _ = store.Read();
                return true;
            });
            results.Add(probe.Wait(TimeSpan.FromSeconds(5)));
        };

        store.Save("# Saved soul\n");
        Assert.Single(results);
        Assert.True(results[0]);

        Thread.Sleep(20);
        File.WriteAllText(path, "# Externally edited soul with a different length\n");
        SoulDocument? refreshed = store.RefreshIfChanged();
        Assert.NotNull(refreshed);
        Assert.Equal(2, results.Count);
        Assert.True(results[1]);
    }

    [Fact]
    public void RefreshIfChanged_detects_external_deletion()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Root, "SOUL.md");
        var store = new SoulStore(path);
        store.EnsureSeeded();
        store.Read();
        var events = new List<SoulDocument>();
        store.SoulChanged += events.Add;

        File.Delete(path);
        SoulDocument? changed = store.RefreshIfChanged();
        Assert.NotNull(changed);
        Assert.False(changed!.Exists);
        Assert.True(changed.IsDefault);
        Assert.Single(events);
    }
}
