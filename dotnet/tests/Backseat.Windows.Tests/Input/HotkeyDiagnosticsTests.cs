using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;
using Backseat.Windows.Input;
using Xunit;

namespace Backseat.Windows.Tests.Input;

public sealed class HotkeyDiagnosticsTests
{
    [Fact]
    public void Keys_cover_every_mapped_vk_once_sorted_with_joined_aliases()
    {
        int[] expectedVks = [.. VkMap.Map.Values.Distinct().OrderBy(vk => vk)];
        Assert.Equal(expectedVks, HotkeyDiagnostics.Keys.Select(k => k.VirtualKey));
        Assert.Equal(expectedVks.Length, HotkeyDiagnostics.Keys.Count);

        Assert.Equal("XBUTTON1/MOUSE4", FindKey(0x05).Labels);
        Assert.Equal("XBUTTON2/MOUSE5", FindKey(0x06).Labels);
        Assert.Equal("CTRL/CONTROL", FindKey(0x11).Labels);
        Assert.Equal("ESCAPE/ESC", FindKey(0x1B).Labels);
        Assert.Equal("F9", FindKey(0x78).Labels);
        Assert.Equal("0x78", FindKey(0x78).VirtualKeyHex);
        Assert.Equal("0x05", FindKey(0x05).VirtualKeyHex);
    }

    [Fact]
    public void FormatBindings_matches_core_formatting()
    {
        var cfg = new HotkeysConfig { CompactSession = "CTRL+ALT+C" };
        string text = HotkeyDiagnostics.FormatBindings(cfg);

        Assert.Equal(HotkeyValidation.FormatHotkeys(cfg), text);
        Assert.StartsWith("Hotkeys:\n", text, StringComparison.Ordinal);
        Assert.Contains("compact_session", text, StringComparison.Ordinal);
        Assert.Contains("disabled", HotkeyDiagnostics.FormatBindings(new HotkeysConfig { PttVoiceOnly = "" }), StringComparison.Ordinal);
    }

    [Fact]
    public void Poll_reports_pressed_and_released_events_in_vk_order()
    {
        var keys = new FakeNativeKeyState();
        var diagnostics = new HotkeyDiagnostics(keys);

        // Baseline captures current state without emitting anything.
        keys.SetRaw(0x78, unchecked((short)0x8000));
        Assert.Empty(diagnostics.Poll());

        keys.SetRaw(0x78, 0);
        IReadOnlyList<HotkeyDiagnosticEvent> released = diagnostics.Poll();
        HotkeyDiagnosticEvent releaseEvent = Assert.Single(released);
        Assert.Equal(0x78, releaseEvent.Key.VirtualKey);
        Assert.False(releaseEvent.Pressed);
        Assert.True(releaseEvent.Released);
        Assert.Equal(unchecked((short)0x8000), releaseEvent.PreviousValue);
        Assert.Equal(0, releaseEvent.RawValue);
        Assert.Contains("F9", releaseEvent.Line, StringComparison.Ordinal);
        Assert.Contains("vk=120", releaseEvent.Line, StringComparison.Ordinal);
        Assert.Contains("0x78", releaseEvent.Line, StringComparison.Ordinal);
        Assert.Contains("released", releaseEvent.Line, StringComparison.Ordinal);
        Assert.Contains("GetAsyncKeyState=0x0000", releaseEvent.Line, StringComparison.Ordinal);

        // Unchanged readings emit nothing.
        Assert.Empty(diagnostics.Poll());

        keys.SetRaw(0x78, unchecked((short)0x8000));
        keys.SetRaw(0x70, unchecked((short)0x8000));
        IReadOnlyList<HotkeyDiagnosticEvent> pressed = diagnostics.Poll();
        Assert.Equal([0x70, 0x78], pressed.Select(e => e.Key.VirtualKey));
        Assert.All(pressed, e => Assert.True(e.Pressed));
        Assert.All(pressed, e => Assert.False(e.Released));
        Assert.Contains("F1", pressed[0].Line, StringComparison.Ordinal);
        Assert.Contains("pressed", pressed[0].Line, StringComparison.Ordinal);
        Assert.Contains("GetAsyncKeyState=0x8000", pressed[0].Line, StringComparison.Ordinal);
        Assert.Contains("F9", pressed[1].Line, StringComparison.Ordinal);
    }

    [Fact]
    public void Poll_reports_low_bit_only_changes_as_changed()
    {
        var keys = new FakeNativeKeyState();
        var diagnostics = new HotkeyDiagnostics(keys);
        Assert.Empty(diagnostics.Poll());

        keys.SetRaw(0x78, 0x0001);
        HotkeyDiagnosticEvent evt = Assert.Single(diagnostics.Poll());
        Assert.False(evt.Pressed);
        Assert.False(evt.Released);
        Assert.Contains("changed", evt.Line, StringComparison.Ordinal);
        Assert.Contains("GetAsyncKeyState=0x0001", evt.Line, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadAll_returns_current_reading_for_every_mapped_vk()
    {
        var keys = new FakeNativeKeyState();
        keys.SetRaw(0x78, unchecked((short)0x8000));
        keys.SetRaw(0x70, 0x0001);
        var diagnostics = new HotkeyDiagnostics(keys);

        IReadOnlyList<HotkeyDiagnosticReading> readings = diagnostics.ReadAll();
        Assert.Equal(HotkeyDiagnostics.Keys.Count, readings.Count);

        HotkeyDiagnosticReading f9 = Assert.Single(readings, r => r.Key.VirtualKey == 0x78);
        Assert.True(f9.IsDown);
        Assert.Equal("0x8000", f9.RawValueHex);

        HotkeyDiagnosticReading f1 = Assert.Single(readings, r => r.Key.VirtualKey == 0x70);
        Assert.False(f1.IsDown);
        Assert.Equal("0x0001", f1.RawValueHex);
    }

    [Fact]
    public void Reset_recaptures_baseline_on_next_poll()
    {
        var keys = new FakeNativeKeyState();
        var diagnostics = new HotkeyDiagnostics(keys);
        Assert.Empty(diagnostics.Poll());
        keys.SetRaw(0x78, unchecked((short)0x8000));
        Assert.Single(diagnostics.Poll());

        diagnostics.Reset();
        keys.SetRaw(0x78, 0);
        Assert.Empty(diagnostics.Poll());
        keys.SetRaw(0x78, unchecked((short)0x8000));
        Assert.Single(diagnostics.Poll());
    }

    [Fact]
    public void Header_and_summary_formatting_match_diagnostic_wording()
    {
        Assert.Equal(
            "Listening for hotkey keys for 10s. Press keys now...",
            HotkeyDiagnostics.FormatHeader(TimeSpan.FromSeconds(10)));
        Assert.Equal(
            "Listening for hotkey keys for 0s. Press keys now...",
            HotkeyDiagnostics.FormatHeader(TimeSpan.FromSeconds(-5)));
        Assert.Equal("No mapped key state changes detected.", HotkeyDiagnostics.FormatSummary(0));
        Assert.Equal("Detected 1 mapped key(s).", HotkeyDiagnostics.FormatSummary(1));
        Assert.Equal("Detected 3 mapped key(s).", HotkeyDiagnostics.FormatSummary(3));
    }

    [Fact]
    public void Run_emits_header_events_and_summary()
    {
        var scripted = new ScriptedKeyState();
        var diagnostics = new HotkeyDiagnostics(scripted);
        var lines = new List<string>();
        var events = new List<HotkeyDiagnosticEvent>();

        int exitCode = diagnostics.Run(
            TimeSpan.FromMilliseconds(30),
            onEvent: events.Add,
            onLine: lines.Add);

        Assert.Equal(0, exitCode);
        Assert.Equal("Listening for hotkey keys for 0s. Press keys now...", lines[0]);
        Assert.Equal("Detected 1 mapped key(s).", lines[^1]);
        HotkeyDiagnosticEvent evt = Assert.Single(events);
        Assert.Equal(0x78, evt.Key.VirtualKey);
        Assert.True(evt.Pressed);
        Assert.Contains(evt.Line, lines);
    }

    [Fact]
    public void Run_with_zero_duration_reports_no_changes()
    {
        var keys = new FakeNativeKeyState();
        var diagnostics = new HotkeyDiagnostics(keys);
        var lines = new List<string>();

        int exitCode = diagnostics.Run(TimeSpan.Zero, onLine: lines.Add);

        Assert.Equal(0, exitCode);
        Assert.Equal(2, lines.Count);
        Assert.Equal("No mapped key state changes detected.", lines[1]);
    }

    private static HotkeyDiagnosticKey FindKey(int vk)
    {
        return Assert.Single(HotkeyDiagnostics.Keys, key => key.VirtualKey == vk);
    }

    private sealed class ScriptedKeyState : INativeKeyState
    {
        private int _f9Reads;

        public short GetAsyncKeyState(int virtualKey)
        {
            if (virtualKey != 0x78)
            {
                return 0;
            }

            _f9Reads++;
            return _f9Reads >= 2 ? unchecked((short)0x8000) : (short)0;
        }
    }
}
