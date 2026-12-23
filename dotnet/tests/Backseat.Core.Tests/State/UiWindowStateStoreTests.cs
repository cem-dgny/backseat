using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.State;
using Backseat.Core.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.State;

public sealed class UiWindowStateStoreTests
{
    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }

    private sealed class ThrowingFileStore : IAtomicFileStore
    {
        private readonly Exception _error;

        public ThrowingFileStore(Exception error)
        {
            _error = error;
        }

        public int Calls { get; private set; }

        public string? Path { get; private set; }

        public string? Content { get; private set; }

        public void WriteText(string path, string content)
        {
            Calls++;
            Path = path;
            Content = content;
            throw _error;
        }
    }

    private sealed class RecordingFileStore : IAtomicFileStore
    {
        public string? Path { get; private set; }

        public string? Content { get; private set; }

        public void WriteText(string path, string content)
        {
            Path = path;
            Content = content;
        }
    }

    private static UiWindowState FullState() => new()
    {
        Version = 1,
        Left = -120,
        Top = 48,
        Width = 1440,
        Height = 900,
        WindowState = "maximized",
        CompanionVisible = true,
        ActiveProfile = "poe2",
    };

    [Fact]
    public void Missing_file_returns_defaults_without_recovery_warning()
    {
        using var temp = new TempDirectory();
        var logger = new ListLogger();
        var store = new UiWindowStateStore(temp.Combine("missing-dir"), logger: logger);

        Assert.Equal(Path.Combine(temp.Root, "missing-dir", UiWindowStateStore.FileName), store.StatePath);
        UiWindowStateLoadResult result = store.Load();

        Assert.False(result.Recovered);
        Assert.Equal(new UiWindowState(), result.State);
        Assert.Equal(1, result.State.Version);
        Assert.Equal("normal", result.State.WindowState);
        Assert.Null(result.State.Left);
        Assert.Null(result.State.Top);
        Assert.Null(result.State.Width);
        Assert.Null(result.State.Height);
        Assert.Null(result.State.CompanionVisible);
        Assert.Null(result.State.ActiveProfile);
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public void Save_and_load_round_trip_snake_case_json_and_create_missing_directory()
    {
        using var temp = new TempDirectory();
        string configDir = temp.Combine("nested", "config");
        var store = new UiWindowStateStore(configDir);
        UiWindowState state = FullState();

        Assert.True(store.Save(state));
        Assert.True(File.Exists(store.StatePath));
        Assert.Equal(
            Path.Combine(configDir, UiWindowStateStore.FileName),
            store.StatePath);

        string json = File.ReadAllText(store.StatePath, Encoding.UTF8);
        Assert.Contains("\"version\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"left\": -120", json, StringComparison.Ordinal);
        Assert.Contains("\"window_state\": \"maximized\"", json, StringComparison.Ordinal);
        Assert.Contains("\"companion_visible\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"active_profile\": \"poe2\"", json, StringComparison.Ordinal);

        UiWindowStateLoadResult result = store.Load();
        Assert.False(result.Recovered);
        Assert.Equal(state, result.State);
    }

    [Fact]
    public void Physical_bounds_round_trip_and_legacy_json_defaults_to_false()
    {
        using var temp = new TempDirectory();
        var store = new UiWindowStateStore(temp.Root);
        UiWindowState physical = FullState() with { PhysicalBounds = true };

        Assert.True(store.Save(physical));
        string json = File.ReadAllText(store.StatePath, Encoding.UTF8);
        Assert.Contains("\"physical_bounds\": true", json, StringComparison.Ordinal);

        UiWindowStateLoadResult loaded = store.Load();
        Assert.False(loaded.Recovered);
        Assert.True(loaded.State.PhysicalBounds);

        temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"version\": 1, \"left\": 10, \"top\": 20, \"width\": 800, \"height\": 600}");
        UiWindowStateLoadResult legacy = store.Load();
        Assert.False(legacy.Recovered);
        Assert.False(legacy.State.PhysicalBounds);
    }

    [Fact]
    public void Load_missing_version_treats_as_version_one_and_ignores_unknown_fields()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"left\": 10, \"top\": 20, \"width\": 800, \"height\": 600, "
            + "\"companion_visible\": false, \"active_profile\": \"general\", \"extra\": {\"a\": 1}}");
        var store = new UiWindowStateStore(temp.Root);

        UiWindowStateLoadResult result = store.Load();

        Assert.False(result.Recovered);
        Assert.Equal(1, result.State.Version);
        Assert.Equal(10, result.State.Left);
        Assert.Equal(20, result.State.Top);
        Assert.Equal(800, result.State.Width);
        Assert.Equal(600, result.State.Height);
        Assert.False(result.State.CompanionVisible);
        Assert.Equal("general", result.State.ActiveProfile);
        Assert.Equal("normal", result.State.WindowState);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("")]
    [InlineData("{\"version\": 1,")]
    [InlineData("null")]
    [InlineData("[1, 2, 3]")]
    public void Corrupt_or_wrong_shape_json_recovers_with_warning(string json)
    {
        using var temp = new TempDirectory();
        temp.WriteFile(UiWindowStateStore.FileName, json);
        var logger = new ListLogger();
        var store = new UiWindowStateStore(temp.Root, logger: logger);

        UiWindowStateLoadResult result = store.Load();

        Assert.True(result.Recovered);
        Assert.Equal(new UiWindowState(), result.State);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public void Wrong_version_recovers_with_warning()
    {
        using var temp = new TempDirectory();
        temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"version\": 2, \"width\": 800, \"height\": 600}");
        var logger = new ListLogger();
        var store = new UiWindowStateStore(temp.Root, logger: logger);

        UiWindowStateLoadResult result = store.Load();

        Assert.True(result.Recovered);
        Assert.Equal(new UiWindowState(), result.State);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Theory]
    [InlineData("{\"version\": 1, \"width\": 0, \"height\": 600}")]
    [InlineData("{\"version\": 1, \"width\": 800, \"height\": 0}")]
    [InlineData("{\"version\": 1, \"width\": -1, \"height\": 600}")]
    [InlineData("{\"version\": 1, \"width\": 800, \"height\": -5}")]
    [InlineData("{\"version\": 1, \"width\": 100001, \"height\": 600}")]
    [InlineData("{\"version\": 1, \"width\": 800, \"height\": 100001}")]
    public void Invalid_bounds_recover_with_warning(string json)
    {
        using var temp = new TempDirectory();
        temp.WriteFile(UiWindowStateStore.FileName, json);
        var logger = new ListLogger();
        var store = new UiWindowStateStore(temp.Root, logger: logger);

        UiWindowStateLoadResult result = store.Load();

        Assert.True(result.Recovered);
        Assert.Equal(new UiWindowState(), result.State);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Theory]
    [InlineData("{\"version\": \"1\"}")]
    [InlineData("{\"version\": 1, \"left\": \"abc\"}")]
    [InlineData("{\"version\": 1, \"width\": 800.5}")]
    [InlineData("{\"version\": 1, \"companion_visible\": 1}")]
    [InlineData("{\"version\": 1, \"active_profile\": 5}")]
    public void Wrong_property_types_recover_with_warning(string json)
    {
        using var temp = new TempDirectory();
        temp.WriteFile(UiWindowStateStore.FileName, json);
        var logger = new ListLogger();
        var store = new UiWindowStateStore(temp.Root, logger: logger);

        UiWindowStateLoadResult result = store.Load();

        Assert.True(result.Recovered);
        Assert.Equal(new UiWindowState(), result.State);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public void Window_state_is_normalized_on_load_and_save()
    {
        using var temp = new TempDirectory();
        temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"version\": 1, \"window_state\": \"MINIMIZED\"}");
        var store = new UiWindowStateStore(temp.Root);

        UiWindowStateLoadResult unknown = store.Load();
        Assert.False(unknown.Recovered);
        Assert.Equal("normal", unknown.State.WindowState);

        temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"version\": 1, \"window_state\": \" Maximized \"}");
        UiWindowStateLoadResult maximized = store.Load();
        Assert.False(maximized.Recovered);
        Assert.Equal("maximized", maximized.State.WindowState);

        Assert.True(store.Save(new UiWindowState
        {
            Width = 800,
            Height = 600,
            WindowState = "weird-state",
        }));
        Assert.Equal("normal", store.Load().State.WindowState);

        var recording = new RecordingFileStore();
        var customStore = new UiWindowStateStore(temp.Root, recording);
        Assert.True(customStore.Save(new UiWindowState
        {
            Version = 99,
            Width = 1024,
            Height = 768,
            WindowState = "MAXIMIZED",
        }));
        Assert.Equal(customStore.StatePath, recording.Path);
        Assert.NotNull(recording.Content);
        Assert.Contains("\"version\": 1", recording.Content, StringComparison.Ordinal);
        Assert.Contains("\"window_state\": \"maximized\"", recording.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_io_failure_recovers_with_warning()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"version\": 1, \"width\": 800, \"height\": 600}");
        var logger = new ListLogger();
        var store = new UiWindowStateStore(temp.Root, logger: logger);

        using (var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            UiWindowStateLoadResult result = store.Load();
            Assert.True(result.Recovered);
            Assert.Equal(new UiWindowState(), result.State);
        }

        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Theory]
    [InlineData("io")]
    [InlineData("unauthorized")]
    [InlineData("notsupported")]
    public void Save_failure_returns_false_logs_warning_and_never_throws(string kind)
    {
        using var temp = new TempDirectory();
        Exception error = kind switch
        {
            "io" => new IOException("disk full"),
            "unauthorized" => new UnauthorizedAccessException("denied"),
            _ => new NotSupportedException("unsupported path"),
        };
        var fileStore = new ThrowingFileStore(error);
        var logger = new ListLogger();
        var store = new UiWindowStateStore(temp.Root, fileStore, logger);

        bool saved = store.Save(FullState());

        Assert.False(saved);
        Assert.Equal(1, fileStore.Calls);
        Assert.Equal(store.StatePath, fileStore.Path);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public void Save_null_state_returns_false_without_writing()
    {
        using var temp = new TempDirectory();
        var fileStore = new ThrowingFileStore(new IOException("should not run"));
        var logger = new ListLogger();
        var store = new UiWindowStateStore(temp.Root, fileStore, logger);

        Assert.False(store.Save(null!));
        Assert.Equal(0, fileStore.Calls);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public void Dismissed_player_profile_prompts_round_trip_and_legacy_missing_field()
    {
        using var temp = new TempDirectory();
        var store = new UiWindowStateStore(temp.Root);
        UiWindowState state = FullState() with
        {
            DismissedPlayerProfilePrompts = ["poe2", "general"],
        };

        Assert.True(store.Save(state));
        string json = File.ReadAllText(store.StatePath, Encoding.UTF8);
        Assert.Contains("\"dismissed_player_profile_prompts\"", json, StringComparison.Ordinal);
        Assert.Contains("\"poe2\"", json, StringComparison.Ordinal);
        Assert.Contains("\"general\"", json, StringComparison.Ordinal);

        UiWindowStateLoadResult loaded = store.Load();
        Assert.False(loaded.Recovered);
        Assert.Equal(
            ["poe2", "general"],
            loaded.State.DismissedPlayerProfilePrompts);

        temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"version\": 1, \"left\": 10, \"top\": 20, \"width\": 800, \"height\": 600}");
        UiWindowStateLoadResult legacy = store.Load();
        Assert.False(legacy.Recovered);
        Assert.Null(legacy.State.DismissedPlayerProfilePrompts);
        Assert.Empty(legacy.State.DismissedPlayerProfilePrompts ?? []);

        temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"version\": 1, \"dismissed_player_profile_prompts\": null}");
        UiWindowStateLoadResult explicitNull = store.Load();
        Assert.False(explicitNull.Recovered);
        Assert.Null(explicitNull.State.DismissedPlayerProfilePrompts);
    }

    [Fact]
    public void Companion_width_round_trips_defaults_null_when_missing_and_clamps_out_of_range()
    {
        Assert.Equal(260, UiWindowState.CompanionWidthMin);
        Assert.Equal(320, UiWindowState.CompanionWidthDefault);
        Assert.Equal(520, UiWindowState.CompanionWidthMax);
        Assert.Equal(260, UiWindowState.ClampCompanionWidth(100));
        Assert.Equal(520, UiWindowState.ClampCompanionWidth(900));
        Assert.Equal(380, UiWindowState.ClampCompanionWidth(380));

        using var temp = new TempDirectory();
        var store = new UiWindowStateStore(temp.Root);

        UiWindowState state = FullState() with
        {
            CompanionWidth = 410,
            DismissedPlayerProfilePrompts = ["poe2"],
        };
        Assert.True(store.Save(state));
        string json = File.ReadAllText(store.StatePath, Encoding.UTF8);
        Assert.Contains("\"companion_width\": 410", json, StringComparison.Ordinal);

        UiWindowStateLoadResult loaded = store.Load();
        Assert.False(loaded.Recovered);
        Assert.Equal(410, loaded.State.CompanionWidth);
        Assert.Equal(["poe2"], loaded.State.DismissedPlayerProfilePrompts);

        Assert.True(store.Save(state with { CompanionWidth = 100 }));
        Assert.Equal(260, store.Load().State.CompanionWidth);

        Assert.True(store.Save(state with { CompanionWidth = 900 }));
        Assert.Equal(520, store.Load().State.CompanionWidth);

        temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"version\": 1, \"companion_width\": 100}");
        Assert.Equal(260, store.Load().State.CompanionWidth);

        temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"version\": 1, \"companion_width\": 900}");
        Assert.Equal(520, store.Load().State.CompanionWidth);

        temp.WriteFile(
            UiWindowStateStore.FileName,
            "{\"version\": 1, \"left\": 10, \"top\": 20, \"width\": 800, \"height\": 600}");
        UiWindowStateLoadResult legacy = store.Load();
        Assert.False(legacy.Recovered);
        Assert.Null(legacy.State.CompanionWidth);
    }
}
