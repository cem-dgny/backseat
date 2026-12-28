using System.Text;
using System.Text.Json;
using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Updates;
using Xunit;

namespace Backseat.Core.Tests.Updates;

public sealed class UpdateStateStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose()
    {
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Default_state_path_uses_local_app_data_backseat_folder()
    {
        var store = new UpdateStateStore();

        string expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Backseat",
            "update-state.json");

        Assert.Equal(Path.GetFullPath(expected), store.StateFilePath);
    }

    [Fact]
    public void Explicit_state_path_is_normalized()
    {
        string path = _temp.Combine("state", "..", "state", "custom-state.json");

        var store = new UpdateStateStore(path);

        Assert.Equal(Path.GetFullPath(path), store.StateFilePath);
    }

    [Fact]
    public void Load_returns_defaults_when_file_is_missing()
    {
        var store = new UpdateStateStore(_temp.Combine("missing", "update-state.json"));

        UpdatePreferences preferences = store.Load();

        Assert.True(preferences.CheckOnStartup);
        Assert.Null(preferences.IncludePrereleases);
        Assert.Null(preferences.LastCheckedUtc);
        Assert.Null(preferences.LastETag);
        Assert.Null(preferences.CachedReleasesJson);
        Assert.False(preferences.ResolveIncludePrereleases(SemVer.Parse("0.2.0")));
    }

    [Fact]
    public async Task SaveAsync_and_Load_round_trip_all_preferences()
    {
        string statePath = _temp.Combine("state", "update-state.json");
        var store = new UpdateStateStore(statePath);
        DateTimeOffset lastChecked = new(2026, 4, 5, 6, 7, 8, TimeSpan.Zero);
        var preferences = new UpdatePreferences
        {
            CheckOnStartup = false,
            IncludePrereleases = true,
            LastCheckedUtc = lastChecked,
            LastETag = "\"etag-123\"",
            CachedReleasesJson = "[]",
        };

        await store.SaveAsync(preferences);
        UpdatePreferences loaded = store.Load();

        Assert.False(loaded.CheckOnStartup);
        Assert.True(loaded.IncludePrereleases);
        Assert.Equal(lastChecked, loaded.LastCheckedUtc);
        Assert.Equal("\"etag-123\"", loaded.LastETag);
        Assert.Equal("[]", loaded.CachedReleasesJson);
        string[] tempFiles = Directory.GetFiles(Path.GetDirectoryName(statePath)!, "*.tmp.*");
        Assert.Empty(tempFiles);
        string json = await File.ReadAllTextAsync(statePath);
        Assert.Contains("\"checkOnStartup\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveAsync_atomically_overwrites_existing_state()
    {
        string statePath = _temp.Combine("state", "update-state.json");
        var store = new UpdateStateStore(statePath);

        await store.SaveAsync(new UpdatePreferences { CheckOnStartup = false, IncludePrereleases = true });
        await store.SaveAsync(new UpdatePreferences { CheckOnStartup = true, IncludePrereleases = false, LastETag = "second" });

        UpdatePreferences loaded = store.Load();
        Assert.True(loaded.CheckOnStartup);
        Assert.False(loaded.IncludePrereleases);
        Assert.Equal("second", loaded.LastETag);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(statePath)!, "*.tmp.*"));
    }

    [Theory]
    [InlineData("{ not valid json")]
    [InlineData("null")]
    [InlineData("{} trailing")]
    [InlineData("\"a string\"")]
    [InlineData("[1,2,3]")]
    public async Task Load_returns_defaults_for_corrupt_or_non_object_json(string content)
    {
        string statePath = _temp.WriteFile("state/update-state.json", content);
        var store = new UpdateStateStore(statePath);

        UpdatePreferences loaded = store.Load();

        Assert.True(loaded.CheckOnStartup);
        Assert.Null(loaded.IncludePrereleases);
        Assert.Null(loaded.LastCheckedUtc);
        Assert.Null(loaded.LastETag);
        Assert.Null(loaded.CachedReleasesJson);
    }

    [Fact]
    public void Load_defaults_individual_missing_fields()
    {
        string statePath = _temp.WriteFile("state/update-state.json", "{\"checkOnStartup\":false}");
        var store = new UpdateStateStore(statePath);

        UpdatePreferences loaded = store.Load();

        Assert.False(loaded.CheckOnStartup);
        Assert.Null(loaded.IncludePrereleases);
        Assert.Null(loaded.LastETag);
    }

    [Fact]
    public void Load_returns_defaults_when_file_exceeds_size_limit()
    {
        string statePath = _temp.Combine("state", "update-state.json");
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        File.WriteAllText(statePath, new string('x', UpdateStateStore.MaxStateBytes + 1));
        var store = new UpdateStateStore(statePath);

        UpdatePreferences loaded = store.Load();

        Assert.True(loaded.CheckOnStartup);
        Assert.Null(loaded.LastCheckedUtc);
    }

    [Fact]
    public async Task SaveAsync_caps_cached_releases_json_size()
    {
        string statePath = _temp.Combine("state", "update-state.json");
        var store = new UpdateStateStore(statePath);
        string oversized = new('a', UpdateLimits.MaxReleasesJsonBytes + 4096);

        await store.SaveAsync(new UpdatePreferences { CachedReleasesJson = oversized });
        UpdatePreferences loaded = store.Load();

        Assert.NotNull(loaded.CachedReleasesJson);
        Assert.True(
            Encoding.UTF8.GetByteCount(loaded.CachedReleasesJson!) <= UpdateLimits.MaxReleasesJsonBytes,
            "Cached JSON must be capped to the maximum releases response size.");
        Assert.Equal(UpdateLimits.MaxReleasesJsonBytes, loaded.CachedReleasesJson!.Length);
    }

    [Fact]
    public async Task SaveAsync_rejects_junction_parent_and_leaves_no_state_or_temp_files()
    {
        string target = _temp.CreateDirectory("state-target");
        string stateRoot = _temp.CreateDirectory("state-root");
        string linkParent = Path.Combine(stateRoot, "Backseat");
        if (!UpdateTestData.TryCreateJunction(linkParent, target))
        {
            return;
        }

        try
        {
            string statePath = Path.Combine(linkParent, "update-state.json");
            File.WriteAllText(
                Path.Combine(target, "update-state.json"),
                JsonSerializer.Serialize(new UpdatePreferences { CheckOnStartup = false, LastETag = "would-be-read" }));
            var store = new UpdateStateStore(statePath);

            UpdatePreferences loaded = store.Load();
            Assert.True(loaded.CheckOnStartup);
            Assert.Null(loaded.LastETag);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.SaveAsync(new UpdatePreferences { LastETag = "should-not-write" }));
            Assert.Empty(Directory.GetFiles(stateRoot, "*.tmp.*", SearchOption.AllDirectories));
            Assert.DoesNotContain(
                "should-not-write",
                await File.ReadAllTextAsync(Path.Combine(target, "update-state.json")),
                StringComparison.Ordinal);
        }
        finally
        {
            UpdateTestData.TryDeleteJunction(linkParent);
        }
    }

    [Fact]
    public async Task Load_and_SaveAsync_reject_reparse_point_ancestor()
    {
        string target = _temp.CreateDirectory("ancestor-state-target");
        string targetStateDir = Path.Combine(target, "Backseat");
        Directory.CreateDirectory(targetStateDir);
        string targetStateFile = Path.Combine(targetStateDir, "update-state.json");
        await File.WriteAllTextAsync(
            targetStateFile,
            JsonSerializer.Serialize(new UpdatePreferences { CheckOnStartup = false, LastETag = "hidden" }));
        string linked = Path.Combine(_temp.Root, "state-ancestor-link");
        if (!UpdateTestData.TryCreateJunction(linked, target))
        {
            return;
        }

        try
        {
            string statePath = Path.Combine(linked, "Backseat", "update-state.json");
            var store = new UpdateStateStore(statePath);

            UpdatePreferences loaded = store.Load();
            Assert.True(loaded.CheckOnStartup);
            Assert.Null(loaded.LastETag);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.SaveAsync(new UpdatePreferences { LastETag = "must-not-write" }));
            Assert.DoesNotContain(
                "must-not-write",
                await File.ReadAllTextAsync(targetStateFile),
                StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(targetStateDir, "*.tmp.*"));
        }
        finally
        {
            UpdateTestData.TryDeleteJunction(linked);
        }
    }

    [Theory]
    [InlineData("\\\\server\\share\\update-state.json")]
    [InlineData("\\/server/share/update-state.json")]
    [InlineData("/\\server/share/update-state.json")]
    [InlineData("//server/share/update-state.json")]
    [InlineData("\\\\?\\C:\\temp\\update-state.json")]
    [InlineData("\\\\.\\C:\\temp\\update-state.json")]
    [InlineData("C:\\temp\\Backseat:stream\\update-state.json")]
    [InlineData("C:\\temp\\update-state.json:stream")]
    [InlineData("update-state.json")]
    [InlineData(".\\update-state.json")]
    [InlineData("C:update-state.json")]
    [InlineData("   ")]
    public void Constructor_rejects_unsafe_local_state_paths(string statePath)
    {
        Assert.Throws<ArgumentException>(() => new UpdateStateStore(statePath));
    }

    [Fact]
    public async Task Reparse_point_state_file_is_rejected_fail_closed()
    {
        string target = _temp.WriteFile("target-state.json", JsonSerializer.Serialize(new UpdatePreferences { LastETag = "target" }));
        string stateDir = _temp.CreateDirectory("state");
        string linkPath = Path.Combine(stateDir, "update-state.json");
        try
        {
            File.CreateSymbolicLink(linkPath, target);
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or NotSupportedException)
        {
            return;
        }

        if ((File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) == 0)
        {
            return;
        }

        var store = new UpdateStateStore(linkPath);

        UpdatePreferences loaded = store.Load();
        Assert.True(loaded.CheckOnStartup);
        Assert.Null(loaded.LastETag);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.SaveAsync(new UpdatePreferences { LastETag = "new" }));
        Assert.Equal(
            JsonSerializer.Serialize(new UpdatePreferences { LastETag = "target" }),
            await File.ReadAllTextAsync(target));
    }

    [Fact]
    public async Task SaveAsync_honors_cancellation_before_writing()
    {
        string statePath = _temp.Combine("state", "update-state.json");
        var store = new UpdateStateStore(statePath);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.SaveAsync(new UpdatePreferences(), cts.Token));
        Assert.False(File.Exists(statePath));
    }

    [Fact]
    public async Task SaveAsync_rejects_when_state_path_is_a_directory()
    {
        string statePath = _temp.CreateDirectory("state", "update-state.json");
        var store = new UpdateStateStore(statePath);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.SaveAsync(new UpdatePreferences()));
    }
}
