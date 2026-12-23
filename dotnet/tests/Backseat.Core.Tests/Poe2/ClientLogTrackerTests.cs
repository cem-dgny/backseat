using System.Text;
using Backseat.Core.Poe2;
using Backseat.Core.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.Poe2;

public sealed class ClientLogTrackerTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static string LogLine(string message, string stamp = "2026/01/01 12:00:00")
    {
        return $"{stamp} [INFO Client 1234] : {message}\n";
    }

    [Fact]
    public void Initial_tail_read_and_parsing()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        string old = LogLine("You have entered Old Zone.");
        string filler = string.Concat(Enumerable.Range(0, 30).Select(i => LogLine($"filler message {i}")));
        string recent = LogLine("You have entered The Clearfell.")
            + LogLine("MyLich (Lich) is now level 28");
        File.WriteAllText(logPath, old + filler + recent, Utf8NoBom);

        var tracker = new ClientLogTracker(logPath, tailBytes: Encoding.UTF8.GetByteCount(recent) + 20);
        Poe2LiveState state = tracker.Poll();
        Assert.Equal(
            new Poe2LiveState
            {
                Zone = "The Clearfell",
                Character = "MyLich",
                CharacterClass = "Lich",
                Level = 28,
                Deaths = 0,
            },
            state);
    }

    [Fact]
    public void Discards_first_partial_tail_line()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        string discardLine = LogLine("You have entered DiscardZone.");
        string keepLine = LogLine("You have entered KeepZone.");
        string content = discardLine + keepLine;
        File.WriteAllText(logPath, content, Utf8NoBom);

        // Tail starts right at "[INFO ..." so the partial remainder still matches the zone regex.
        int start = content.IndexOf("[INFO", StringComparison.Ordinal);
        int tailBytes = Encoding.UTF8.GetByteCount(content) - start;
        var tracker = new ClientLogTracker(logPath, tailBytes: tailBytes);
        Assert.Equal("KeepZone", tracker.Poll().Zone);
    }

    [Fact]
    public void Incremental_polling_on_appended_lines()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(logPath, LogLine("You have entered The Clearfell."), Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);

        Poe2LiveState first = tracker.Poll();
        Assert.Equal("The Clearfell", first.Zone);
        Assert.Null(first.Level);

        File.AppendAllText(logPath, LogLine("MyLich (Lich) is now level 28"), Utf8NoBom);
        Poe2LiveState second = tracker.Poll();
        Assert.Equal("The Clearfell", second.Zone);
        Assert.Equal("MyLich", second.Character);
        Assert.Equal("Lich", second.CharacterClass);
        Assert.Equal(28, second.Level);
        Assert.Equal(0, second.Deaths);

        // No new bytes: same snapshot.
        Assert.Equal(second, tracker.Poll());

        File.AppendAllText(logPath, LogLine("MyLich has been slain."), Utf8NoBom);
        Assert.Equal(1, tracker.Poll().Deaths);
        Assert.Equal(1, tracker.Poll().Deaths);
    }

    [Fact]
    public void Waits_for_partial_appended_line()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(logPath, LogLine("You have entered The Clearfell."), Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);
        Assert.Equal(0, tracker.Poll().Deaths);

        string death = LogLine("MyLich has been slain.");
        int split = death.Length / 2;
        File.AppendAllText(logPath, death[..split], Utf8NoBom);
        Assert.Equal(0, tracker.Poll().Deaths);

        File.AppendAllText(logPath, death[split..], Utf8NoBom);
        Poe2LiveState state = tracker.Poll();
        Assert.Equal(1, state.Deaths);
        Assert.Equal("MyLich", state.Character);
    }

    [Fact]
    public void Death_increments_and_sets_character_when_empty()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(
            logPath,
            LogLine("OtherGuy has been slain.") + LogLine("OtherGuy has been slain."),
            Utf8NoBom);
        Poe2LiveState state = new ClientLogTracker(logPath).Poll();
        Assert.Equal("OtherGuy", state.Character);
        Assert.Equal(2, state.Deaths);
        Assert.Equal("", state.Zone);
        Assert.Null(state.Level);
    }

    [Fact]
    public void Death_keeps_existing_character()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(
            logPath,
            LogLine("MyLich (Lich) is now level 28") + LogLine("SomeoneElse has been slain."),
            Utf8NoBom);
        Poe2LiveState state = new ClientLogTracker(logPath).Poll();
        Assert.Equal("MyLich", state.Character);
        Assert.Equal(1, state.Deaths);
    }

    [Fact]
    public void Poll_returns_copies()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(logPath, LogLine("You have entered The Clearfell."), Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);
        Poe2LiveState first = tracker.Poll();
        first.Zone = "Mutated";
        Assert.Equal("The Clearfell", tracker.Poll().Zone);
    }

    [Fact]
    public void Truncation_recovery()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(
            logPath,
            LogLine("You have entered Old Zone.") + LogLine("MyLich (Lich) is now level 10"),
            Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);
        Assert.Equal("Old Zone", tracker.Poll().Zone);

        File.WriteAllText(logPath, LogLine("You have entered New Zone."), Utf8NoBom);
        Poe2LiveState state = tracker.Poll();
        Assert.Equal("New Zone", state.Zone);
        Assert.Equal("", state.Character);
        Assert.Null(state.Level);

        File.AppendAllText(logPath, LogLine("MyLich (Lich) is now level 12"), Utf8NoBom);
        Assert.Equal(12, tracker.Poll().Level);
    }

    [Fact]
    public void Rotation_recovery()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(
            logPath,
            LogLine("You have entered Old Zone.") + LogLine("OldChar (Warrior) is now level 50"),
            Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);
        Assert.Equal("Old Zone", tracker.Poll().Zone);

        File.Move(logPath, temp.Combine("Client.txt.1"));
        File.WriteAllText(logPath, LogLine("You have entered Rotated Zone."), Utf8NoBom);

        Assert.Equal("Rotated Zone", tracker.Poll().Zone);
    }

    [Fact]
    public void Missing_file_resilience_and_empty_context()
    {
        using var temp = new TempDirectory();
        string missing = temp.Combine("absent", "Client.txt");
        var tracker = new ClientLogTracker(missing, discoveryFn: _ => null);
        Assert.Equal(new Poe2LiveState(), tracker.Poll());
        Assert.Equal("", tracker.FormatContext());
        Assert.Equal("", tracker.Path);
    }

    [Fact]
    public void Missing_explicit_path_warns_once_even_on_io_errors()
    {
        using var temp = new TempDirectory();
        string missing = temp.Combine("missing", "Client.txt");
        var logger = new CaptureLogger();
        var tracker = new ClientLogTracker(missing, logger: logger);
        Assert.Equal(new Poe2LiveState(), tracker.Poll());
        Assert.Equal(new Poe2LiveState(), tracker.Poll());

        var warnings = logger.Entries
            .Where(entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Client.txt path", StringComparison.Ordinal))
            .ToList();
        Assert.Single(warnings);
        Assert.Contains(missing, warnings[0].Message, StringComparison.Ordinal);
        Assert.Contains("PoE2 Client.txt path does not exist or cannot be read:", warnings[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Logs_os_error_and_keeps_state()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(logPath, LogLine("You have entered The Clearfell."), Utf8NoBom);
        var logger = new CaptureLogger();
        var tracker = new ClientLogTracker(logPath, logger: logger);
        Assert.Equal("The Clearfell", tracker.Poll().Zone);

        File.Delete(logPath);
        Poe2LiveState state = tracker.Poll();
        Assert.Equal("The Clearfell", state.Zone);
        Assert.Contains(
            logger.Entries,
            entry => entry.Level == LogLevel.Debug
                && entry.Message.Contains("poll failed", StringComparison.Ordinal));
    }

    [Fact]
    public void Uses_custom_discovery_fn_only_once_after_resolution()
    {
        using var temp = new TempDirectory();
        string logPath = temp.WriteFile("elsewhere.txt", LogLine("You have entered The Clearfell."));
        var seen = new List<string>();
        string? Discovery(string explicitPath)
        {
            seen.Add(explicitPath);
            return logPath;
        }

        var tracker = new ClientLogTracker("some-hint", discoveryFn: Discovery);
        Assert.Equal("The Clearfell", tracker.Poll().Zone);
        Assert.Equal(["some-hint"], seen);
        tracker.Poll();
        Assert.Equal(["some-hint"], seen);
        Assert.Equal(logPath, tracker.Path);
    }

    [Fact]
    public void Handles_crlf_log_lines()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        string content = (LogLine("You have entered The Clearfell.")
                + LogLine("MyLich (Lich) is now level 28")
                + LogLine("MyLich has been slain."))
            .Replace("\n", "\r\n", StringComparison.Ordinal);
        File.WriteAllBytes(logPath, Encoding.UTF8.GetBytes(content));
        Poe2LiveState state = new ClientLogTracker(logPath).Poll();
        Assert.Equal("The Clearfell", state.Zone);
        Assert.Equal(28, state.Level);
        Assert.Equal(1, state.Deaths);
    }

    [Fact]
    public void Format_context_cases()
    {
        using var temp = new TempDirectory();
        Assert.Equal("", new ClientLogTracker(temp.Combine("absent.txt")).FormatContext());

        string zonePath = temp.Combine("zone.Client.txt");
        File.WriteAllText(zonePath, LogLine("You have entered The Clearfell."), Utf8NoBom);
        Assert.Equal("[LIVE POE2 STATE] Zone: The Clearfell", new ClientLogTracker(zonePath).FormatContext());

        string charPath = temp.Combine("char.Client.txt");
        File.WriteAllText(charPath, LogLine("MyLich (Lich) is now level 28"), Utf8NoBom);
        Assert.Equal(
            "[LIVE POE2 STATE] Character: MyLich (Lich, Level 28)",
            new ClientLogTracker(charPath).FormatContext());

        string bothPath = temp.Combine("both.Client.txt");
        File.WriteAllText(
            bothPath,
            LogLine("You have entered The Clearfell.") + LogLine("MyLich (Lich) is now level 28"),
            Utf8NoBom);
        Assert.Equal(
            "[LIVE POE2 STATE] Zone: The Clearfell | Character: MyLich (Lich, Level 28)",
            new ClientLogTracker(bothPath).FormatContext());

        string deathPath = temp.Combine("death.Client.txt");
        File.WriteAllText(deathPath, LogLine("MyLich has been slain."), Utf8NoBom);
        var deathTracker = new ClientLogTracker(deathPath);
        Assert.Equal("MyLich", deathTracker.Poll().Character);
        Assert.Equal("", deathTracker.FormatContext());
    }

    [Fact]
    public void Parses_loading_screen_and_area_level_fixture()
    {
        using var temp = new TempDirectory();
        string logPath = temp.WriteFile("Client.txt", ItemParserTests.LoadFixture("sample_client_log.txt"));
        var tracker = new ClientLogTracker(logPath);
        Poe2LiveState state = tracker.Poll();
        Assert.Equal("Hunting Grounds", state.Zone);
        Assert.Equal(10, state.AreaLevel);
        Assert.Equal("Herrocem", state.Character);
        Assert.Equal("Sorceress", state.CharacterClass);
        Assert.Equal(10, state.Level);
        Assert.Equal(
            "[LIVE POE2 STATE] Zone: Hunting Grounds (Area Level 10) | Character: Herrocem (Sorceress, Level 10)",
            tracker.FormatContext());
    }

    [Fact]
    public void Loading_screen_null_zone_is_ignored()
    {
        using var temp = new TempDirectory();
        string logPath = temp.WriteFile(
            "Client.txt",
            LogLine("You have entered The Clearfell.")
            + LogLine("[LOADING SCREEN] (null) Duration = 1.0 seconds"));
        Assert.Equal("The Clearfell", new ClientLogTracker(logPath).Poll().Zone);
    }

    [Fact]
    public void Generating_area_sets_zone_only_when_empty()
    {
        using var temp = new TempDirectory();
        string logPath = temp.WriteFile(
            "Client.txt",
            "2026/12/14 21:06:05 23890875 2caa05ff [DEBUG Client 37152] Generating level 10 area \"G1_11\" with seed 1456820788\n");
        Poe2LiveState state = new ClientLogTracker(logPath).Poll();
        Assert.Equal("G1_11", state.Zone);
        Assert.Equal(10, state.AreaLevel);
    }

    [Fact]
    public void Rotation_resets_state_when_new_file_is_larger()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        string old = LogLine("You have entered Old Zone.")
            + LogLine("OldChar (Warrior) is now level 50")
            + LogLine("OldChar has been slain.");
        File.WriteAllText(logPath, old, Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);
        Poe2LiveState initial = tracker.Poll();
        Assert.Equal("Old Zone", initial.Zone);
        Assert.Equal("OldChar", initial.Character);
        Assert.Equal(50, initial.Level);
        Assert.Equal(1, initial.Deaths);

        File.Move(logPath, temp.Combine("Client.txt.1"));
        string fresh = LogLine("filler " + new string('x', 400)) + LogLine("You have entered New Zone.");
        Assert.True(Encoding.UTF8.GetByteCount(fresh) > Encoding.UTF8.GetByteCount(old));
        File.WriteAllText(logPath, fresh, Utf8NoBom);

        Assert.Equal(new Poe2LiveState { Zone = "New Zone" }, tracker.Poll());
    }

    [Fact]
    public void Truncation_resets_derived_state()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        string old = LogLine("You have entered Old Zone.")
            + LogLine("OldChar (Warrior) is now level 50")
            + LogLine("OldChar has been slain.");
        File.WriteAllText(logPath, old, Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);
        Assert.Equal(1, tracker.Poll().Deaths);

        File.WriteAllText(logPath, LogLine("You have entered New Zone."), Utf8NoBom);
        Assert.Equal(new Poe2LiveState { Zone = "New Zone" }, tracker.Poll());
    }

    [Fact]
    public void Bounds_huge_unterminated_partial_line()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        string initial = LogLine("You have entered Old Zone.");
        File.WriteAllText(logPath, initial, Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);
        Assert.Equal("Old Zone", tracker.Poll().Zone);
        long initialSize = Encoding.UTF8.GetByteCount(initial);

        using (var handle = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.Read))
        {
            handle.Write(new byte[200_000].Select(_ => (byte)'x').ToArray());
        }

        Assert.Equal("Old Zone", tracker.Poll().Zone);
        Assert.True(tracker.Offset > initialSize + 100_000);
        long offsetAfterHuge = tracker.Offset;

        Assert.Equal("Old Zone", tracker.Poll().Zone);
        Assert.Equal(offsetAfterHuge, tracker.Offset);

        File.AppendAllText(logPath, "\n" + LogLine("You have entered New Zone."), Utf8NoBom);
        Assert.Equal("New Zone", tracker.Poll().Zone);
    }

    [Fact]
    public void Oversized_complete_line_is_dropped_and_following_line_parsed()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(logPath, LogLine("You have entered Old Zone."), Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);
        Assert.Equal("Old Zone", tracker.Poll().Zone);

        string hugeLine = new string('x', 70_000);
        File.AppendAllText(logPath, hugeLine + "\n" + LogLine("You have entered New Zone."), Utf8NoBom);
        Assert.Equal("New Zone", tracker.Poll().Zone);
    }

    [Fact]
    public async Task Concurrent_polls_parse_growing_log_without_corruption()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(
            logPath,
            LogLine("You have entered The Clearfell.")
            + LogLine("MyLich (Lich) is now level 28")
            + LogLine("MyLich has been slain."),
            Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);
        const int appendedDeaths = 99;
        const int totalDeaths = 1 + appendedDeaths;

        using var gate = new ManualResetEventSlim(false);
        Task[] readers = Enumerable.Range(0, 6)
            .Select(_ => Task.Run(() =>
            {
                gate.Wait();
                for (int index = 0; index < 150; index++)
                {
                    Poe2LiveState state = tracker.Poll();
                    if (!string.Equals(state.Zone, "The Clearfell", StringComparison.Ordinal)
                        || !string.Equals(state.Character, "MyLich", StringComparison.Ordinal)
                        || !string.Equals(state.CharacterClass, "Lich", StringComparison.Ordinal)
                        || state.Level != 28
                        || state.Deaths < 1
                        || state.Deaths > totalDeaths)
                    {
                        throw new InvalidOperationException(
                            $"Corrupted snapshot: zone='{state.Zone}' character='{state.Character}' "
                            + $"class='{state.CharacterClass}' level={state.Level} deaths={state.Deaths}");
                    }
                }
            }))
            .ToArray();
        Task writer = Task.Run(() =>
        {
            gate.Wait();
            for (int index = 0; index < appendedDeaths; index++)
            {
                File.AppendAllText(logPath, LogLine("MyLich has been slain."), Utf8NoBom);
                Thread.SpinWait(150);
            }
        });

        gate.Set();
        await Task.WhenAll(readers.Append(writer));

        Poe2LiveState final = tracker.Poll();
        Assert.Equal("The Clearfell", final.Zone);
        Assert.Equal("MyLich", final.Character);
        Assert.Equal("Lich", final.CharacterClass);
        Assert.Equal(28, final.Level);
        Assert.Equal(totalDeaths, final.Deaths);
    }

    private sealed class CaptureLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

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
}
