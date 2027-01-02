using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;
using Backseat.Windows.Input;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Input;

public sealed class HotkeyListenerServiceTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    private const int F8 = 0x77;
    private const int F9 = 0x78;
    private const int F10 = 0x79;
    private const int F11 = 0x7A;
    private const int F12 = 0x7B;
    private const int Ctrl = 0x11;
    private const int Shift = 0x10;
    private const int Alt = 0x12;
    private const int X = 0x58;

    private static (HotkeyListenerService Listener, FakeNativeKeyState Keys, List<PttEvent> Ptt, List<ActionEvent> Actions)
        CreateListener(HotkeysConfig? cfg = null, IClock? clock = null)
    {
        var keys = new FakeNativeKeyState();
        var ptt = new List<PttEvent>();
        var actions = new List<ActionEvent>();
        var listener = new HotkeyListenerService(cfg ?? new HotkeysConfig(), keys, clock);
        listener.PttReceived += ptt.Add;
        listener.ActionReceived += actions.Add;
        return (listener, keys, ptt, actions);
    }

    [Fact]
    public void Ptt_press_and_release_edges_emit_once()
    {
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, _) = CreateListener();
        using (listener)
        {
            keys.Set(F9);
            listener.PollOnce(now: 1.0);
            listener.PollOnce(now: 1.02);
            Assert.Equal([new PttEvent(PttMode.Vision, PttAction.Press, 1.0)], ptt);

            keys.Clear(F9);
            listener.PollOnce(now: 1.10);
            listener.PollOnce(now: 1.12);
            Assert.Equal(
                [
                    new PttEvent(PttMode.Vision, PttAction.Press, 1.0),
                    new PttEvent(PttMode.Vision, PttAction.Release, 1.10),
                ],
                ptt);
        }
    }

    [Fact]
    public void Ptt_clipboard_and_voice_modes_emit_press_and_release()
    {
        var cfg = new HotkeysConfig { PttVision = "F9", PttClipboard = "F10", PttVoiceOnly = "F8", Conversation = "" };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, _) = CreateListener(cfg);
        using (listener)
        {
            keys.Set(F10);
            listener.PollOnce(now: 2.0);
            keys.Clear(F10);
            listener.PollOnce(now: 2.5);

            keys.Set(F8);
            listener.PollOnce(now: 3.0);
            keys.Clear(F8);
            listener.PollOnce(now: 3.5);

            Assert.Equal(
                [
                    new PttEvent(PttMode.Clipboard, PttAction.Press, 2.0),
                    new PttEvent(PttMode.Clipboard, PttAction.Release, 2.5),
                    new PttEvent(PttMode.Voice, PttAction.Press, 3.0),
                    new PttEvent(PttMode.Voice, PttAction.Release, 3.5),
                ],
                ptt);
        }
    }

    [Fact]
    public void Default_config_registers_f8_talk_and_f9_screenshot_and_skips_unbound_voice_with_clipboard()
    {
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
            CreateListener(new HotkeysConfig());
        using (listener)
        {
            keys.Set(F10);
            listener.PollOnce(now: 1.0);
            keys.Clear(F10);
            listener.PollOnce(now: 1.1);
            Assert.Empty(ptt);
            Assert.Empty(actions);

            keys.Set(F9);
            listener.PollOnce(now: 2.0);
            keys.Clear(F9);
            listener.PollOnce(now: 2.1);
            Assert.Equal(
                [
                    new PttEvent(PttMode.Vision, PttAction.Press, 2.0),
                    new PttEvent(PttMode.Vision, PttAction.Release, 2.1),
                ],
                ptt);

            keys.Set(F8);
            listener.PollOnce(now: 3.0);
            keys.Clear(F8);
            listener.PollOnce(now: 3.1);
            Assert.Equal([new ActionEvent(HotkeyActionKind.ToggleConversation, 3.0)], actions);
        }
    }

    [Fact]
    public void Whitespace_voice_with_clipboard_is_skipped_cleanly_and_legacy_f10_still_registers()
    {
        var whitespace = new HotkeysConfig { PttClipboard = "   " };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, _) =
            CreateListener(whitespace);
        using (listener)
        {
            keys.Set(F10);
            listener.PollOnce(now: 1.0);
            keys.Clear(F10);
            listener.PollOnce(now: 1.1);
            Assert.Empty(ptt);
        }

        var legacy = new HotkeysConfig { PttClipboard = "F10" };
        (HotkeyListenerService legacyListener, FakeNativeKeyState legacyKeys, List<PttEvent> legacyPtt, _) =
            CreateListener(legacy);
        using (legacyListener)
        {
            legacyKeys.Set(F10);
            legacyListener.PollOnce(now: 1.0);
            legacyKeys.Clear(F10);
            legacyListener.PollOnce(now: 1.1);
            Assert.Equal(
                [
                    new PttEvent(PttMode.Clipboard, PttAction.Press, 1.0),
                    new PttEvent(PttMode.Clipboard, PttAction.Release, 1.1),
                ],
                legacyPtt);
        }
    }

    [Fact]
    public void Conversation_hotkey_emits_toggle_action_on_press_edge_and_rearms_after_release()
    {
        var cfg = new HotkeysConfig
        {
            PttVision = "F9",
            PttClipboard = "F10",
            PttVoiceOnly = "",
            Conversation = "F8",
        };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
            CreateListener(cfg);
        using (listener)
        {
            keys.Set(F8);
            listener.PollOnce(now: 4.0);
            listener.PollOnce(now: 4.05);
            Assert.Equal([new ActionEvent(HotkeyActionKind.ToggleConversation, 4.0)], actions);
            Assert.Empty(ptt);

            keys.Clear(F8);
            listener.PollOnce(now: 4.1);
            Assert.Equal([new ActionEvent(HotkeyActionKind.ToggleConversation, 4.0)], actions);

            keys.Set(F8);
            listener.PollOnce(now: 4.2);
            Assert.Equal(
                [
                    new ActionEvent(HotkeyActionKind.ToggleConversation, 4.0),
                    new ActionEvent(HotkeyActionKind.ToggleConversation, 4.2),
                ],
                actions);
            Assert.Empty(ptt);
        }
    }

    [Fact]
    public void Modifier_suppresses_single_key_ptt_and_fires_chord_action()
    {
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
            CreateListener();
        using (listener)
        {
            keys.Set(Ctrl, F9);
            listener.PollOnce(now: 5.0);

            Assert.Empty(ptt);
            Assert.Equal([new ActionEvent(HotkeyActionKind.SnapVision, 5.0)], actions);

            // Releasing CTRL while F9 is still held must not start the suppressed PTT.
            keys.Clear(Ctrl);
            listener.PollOnce(now: 5.1);
            Assert.Empty(ptt);

            keys.Clear(F9);
            listener.PollOnce(now: 5.2);
            Assert.Empty(ptt);
            Assert.Equal([HotkeyActionKind.SnapVision], actions.Select(e => e.Action));
        }
    }

    [Fact]
    public void Ptt_mutex_blocks_second_mode_until_release()
    {
        var cfg = new HotkeysConfig { PttVision = "F9", PttClipboard = "F10", PttVoiceOnly = "" };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, _) = CreateListener(cfg);
        using (listener)
        {
            keys.Set(F9);
            listener.PollOnce(now: 10.0);
            Assert.Equal([new PttEvent(PttMode.Vision, PttAction.Press, 10.0)], ptt);

            keys.Set(F10);
            listener.PollOnce(now: 10.1);
            listener.PollOnce(now: 10.2);
            Assert.Equal([new PttEvent(PttMode.Vision, PttAction.Press, 10.0)], ptt);

            keys.Clear(F9);
            listener.PollOnce(now: 10.3);
            Assert.Equal(
                [
                    new PttEvent(PttMode.Vision, PttAction.Press, 10.0),
                    new PttEvent(PttMode.Vision, PttAction.Release, 10.3),
                ],
                ptt);

            keys.Clear(F10);
            listener.PollOnce(now: 10.4);
            keys.Set(F10);
            listener.PollOnce(now: 10.5);
            keys.Clear(F10);
            listener.PollOnce(now: 10.6);
            Assert.Equal(
                [
                    new PttEvent(PttMode.Vision, PttAction.Press, 10.0),
                    new PttEvent(PttMode.Vision, PttAction.Release, 10.3),
                    new PttEvent(PttMode.Clipboard, PttAction.Press, 10.5),
                    new PttEvent(PttMode.Clipboard, PttAction.Release, 10.6),
                ],
                ptt);
        }
    }

    [Fact]
    public void Action_chord_fires_on_rising_edge_and_rearms_after_release()
    {
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
            CreateListener();
        using (listener)
        {
            keys.Set(Ctrl);
            listener.PollOnce(now: 20.0);
            keys.Set(Shift);
            listener.PollOnce(now: 20.1);
            Assert.Empty(actions);

            keys.Set(X);
            listener.PollOnce(now: 20.2);
            listener.PollOnce(now: 20.3);
            Assert.Equal([new ActionEvent(HotkeyActionKind.StopSpeaking, 20.2)], actions);
            Assert.Empty(ptt);

            keys.Clear(Shift);
            listener.PollOnce(now: 20.4);
            keys.Set(Shift);
            listener.PollOnce(now: 20.5);
            listener.PollOnce(now: 20.6);
            Assert.Equal(
                [
                    new ActionEvent(HotkeyActionKind.StopSpeaking, 20.2),
                    new ActionEvent(HotkeyActionKind.StopSpeaking, 20.5),
                ],
                actions);
        }
    }

    [Fact]
    public void Empty_bindings_are_ignored()
    {
        var cfg = new HotkeysConfig
        {
            PttVision = "",
            PttClipboard = "",
            PttVoiceOnly = "",
            Conversation = "",
            StopSpeaking = "",
            SnapVision = "",
            SnapClipboard = "",
            SwitchProfile = "",
            ResetMemory = "",
            SaveGear = "",
            CompactSession = "",
        };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
            CreateListener(cfg);
        using (listener)
        {
            keys.Set([.. Enumerable.Range(0x30, 0x60)]);
            listener.PollOnce(now: 30.0);
            Assert.Empty(ptt);
            Assert.Empty(actions);
        }
    }

    [Fact]
    public void Modifiers_pressed_while_holding_ptt_never_release_it()
    {
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, _) = CreateListener();
        using (listener)
        {
            keys.Set(F9);
            listener.PollOnce(now: 1.0);
            keys.Set(Shift);
            listener.PollOnce(now: 1.1);
            keys.Set(Ctrl);
            listener.PollOnce(now: 1.2);
            keys.Clear(Shift, Ctrl);
            listener.PollOnce(now: 1.3);
            Assert.Equal([(PttAction.Press, 1.0)], ptt.Select(e => (e.Action, e.Timestamp)));

            keys.Clear(F9);
            listener.PollOnce(now: 1.4);
            Assert.Equal(
                [(PttAction.Press, 1.0), (PttAction.Release, 1.4)],
                ptt.Select(e => (e.Action, e.Timestamp)));
        }
    }

    [Fact]
    public void Ctrl_during_held_ptt_does_not_fire_chord_sharing_the_ptt_key()
    {
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
            CreateListener();
        using (listener)
        {
            keys.Set(F9);
            listener.PollOnce(now: 1.0);
            keys.Set(Ctrl);
            listener.PollOnce(now: 1.1);
            keys.Clear(F9);
            listener.PollOnce(now: 1.2);
            keys.Clear(Ctrl);
            listener.PollOnce(now: 1.3);

            Assert.Empty(actions);
            Assert.Equal([PttAction.Press, PttAction.Release], ptt.Select(e => e.Action));
        }
    }

    [Fact]
    public void Unrelated_chord_still_fires_while_ptt_held()
    {
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
            CreateListener();
        using (listener)
        {
            keys.Set(F9);
            listener.PollOnce(now: 1.0);
            keys.Set(Ctrl, Shift, X);
            listener.PollOnce(now: 1.1);

            Assert.Equal([HotkeyActionKind.StopSpeaking], actions.Select(e => e.Action));
            Assert.Equal([PttAction.Press], ptt.Select(e => e.Action));
        }
    }

    [Fact]
    public void Shift_held_in_game_does_not_block_ptt_without_shift_chord()
    {
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
            CreateListener();
        using (listener)
        {
            keys.Set(Shift);
            listener.PollOnce(now: 1.0);
            keys.Set(F9);
            listener.PollOnce(now: 1.1);

            Assert.Equal([(PttMode.Vision, PttAction.Press)], ptt.Select(e => (e.Mode, e.Action)));
            Assert.Empty(actions);
        }
    }

    [Fact]
    public void Modifier_only_suppresses_when_it_completes_a_bound_chord()
    {
        var cfg = new HotkeysConfig { SnapVision = "" };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
            CreateListener(cfg);
        using (listener)
        {
            keys.Set(Ctrl, F9);
            listener.PollOnce(now: 1.0);

            Assert.Equal([(PttMode.Vision, PttAction.Press)], ptt.Select(e => (e.Mode, e.Action)));
            Assert.Empty(actions);
        }
    }

    [Fact]
    public void Default_config_triggers_all_seven_actions_via_their_chords()
    {
        (HotkeyActionKind Action, string Chord)[] cases =
        [
            (HotkeyActionKind.StopSpeaking, "CTRL+SHIFT+X"),
            (HotkeyActionKind.SnapVision, "CTRL+F9"),
            (HotkeyActionKind.SnapClipboard, "CTRL+F10"),
            (HotkeyActionKind.SwitchProfile, "CTRL+SHIFT+P"),
            (HotkeyActionKind.ResetMemory, "CTRL+SHIFT+R"),
            (HotkeyActionKind.SaveGear, "CTRL+SHIFT+G"),
            (HotkeyActionKind.CompactSession, "CTRL+ALT+C"),
        ];

        foreach ((HotkeyActionKind action, string chord) in cases)
        {
            var cfg = new HotkeysConfig();
            if (action == HotkeyActionKind.CompactSession)
            {
                cfg.CompactSession = chord;
            }

            (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
                CreateListener(cfg);
            using (listener)
            {
                int[] chordKeys = HotkeyBindingParser.Parse(chord);
                keys.Set(chordKeys);
                listener.PollOnce(now: 7.0);
                Assert.Equal([new ActionEvent(action, 7.0)], actions);
                Assert.Empty(ptt);

                keys.Clear(chordKeys);
                listener.PollOnce(now: 7.1);

                keys.Set(chordKeys);
                listener.PollOnce(now: 7.2);
                Assert.Equal(
                    [new ActionEvent(action, 7.0), new ActionEvent(action, 7.2)],
                    actions);
            }
        }
    }

    [Theory]
    [InlineData("LCTRL")]
    [InlineData("RCTRL")]
    public void Left_right_modifier_satisfies_ctrl_chord(string modifierAlias)
    {
        var cfg = new HotkeysConfig
        {
            PttVision = "",
            PttClipboard = "",
            PttVoiceOnly = "",
            Conversation = "",
            StopSpeaking = "",
            SnapVision = "CTRL+F11",
            SnapClipboard = "",
            SwitchProfile = "",
            ResetMemory = "",
            SaveGear = "",
            CompactSession = "",
        };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
            CreateListener(cfg);
        using (listener)
        {
            keys.Set(VkMap.Map[modifierAlias], F11);
            listener.PollOnce(now: 3.0);

            Assert.Equal([new ActionEvent(HotkeyActionKind.SnapVision, 3.0)], actions);
            Assert.Empty(ptt);
        }
    }

    [Fact]
    public void Timestamps_default_to_the_injected_monotonic_clock()
    {
        var clock = new FakeClock { MonotonicSeconds = 10.0 };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, _) =
            CreateListener(new HotkeysConfig(), clock);
        using (listener)
        {
            keys.Set(F9);
            listener.PollOnce();
            clock.MonotonicSeconds = 10.25;
            keys.Clear(F9);
            listener.PollOnce();

            Assert.Equal(
                [
                    new PttEvent(PttMode.Vision, PttAction.Press, 10.0),
                    new PttEvent(PttMode.Vision, PttAction.Release, 10.25),
                ],
                ptt);
        }
    }

    [Fact]
    public void Reload_rejects_invalid_binding_without_disturbing_state()
    {
        var cfg = new HotkeysConfig { PttVision = "F9", PttVoiceOnly = "", SnapVision = "" };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, _) = CreateListener(cfg);
        using (listener)
        {
            var bad = new HotkeysConfig
            {
                PttVision = "F11",
                PttVoiceOnly = "",
                SnapVision = "CTRL+NOPE",
            };
            ArgumentException ex = Assert.Throws<ArgumentException>(() => listener.Reload(bad));
            Assert.Contains("NOPE", ex.Message, StringComparison.Ordinal);

            keys.Set(F9);
            listener.PollOnce(now: 1.0);
            Assert.Equal([(PttMode.Vision, PttAction.Press)], ptt.Select(e => (e.Mode, e.Action)));

            keys.Clear(F9);
            listener.PollOnce(now: 1.1);
            ptt.Clear();

            keys.Set(F11);
            listener.PollOnce(now: 1.2);
            Assert.Empty(ptt);
        }
    }

    [Fact]
    public void Reload_rejects_duplicate_binding_without_disturbing_state()
    {
        var cfg = new HotkeysConfig { PttVision = "F9", SnapVision = "" };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, _) = CreateListener(cfg);
        using (listener)
        {
            ArgumentException ex = Assert.Throws<ArgumentException>(
                () => listener.Reload(new HotkeysConfig { SnapVision = "F9" }));
            Assert.Contains("duplicates", ex.Message, StringComparison.Ordinal);

            keys.Set(F9);
            listener.PollOnce(now: 1.0);
            Assert.Equal([(PttMode.Vision, PttAction.Press)], ptt.Select(e => (e.Mode, e.Action)));
        }
    }

    [Fact]
    public void Reload_releases_active_ptt()
    {
        var cfg = new HotkeysConfig { PttVision = "F9", PttVoiceOnly = "" };
        var clock = new FakeClock { MonotonicSeconds = 1.0 };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, _) = CreateListener(cfg, clock);
        using (listener)
        {
            keys.Set(F9);
            listener.PollOnce();
            clock.MonotonicSeconds = 50.0;
            listener.Reload(new HotkeysConfig { PttVision = "F11", PttVoiceOnly = "" });

            Assert.Equal(
                [
                    new PttEvent(PttMode.Vision, PttAction.Press, 1.0),
                    new PttEvent(PttMode.Vision, PttAction.Release, 50.0),
                ],
                ptt);
        }
    }

    [Fact]
    public void Reload_invalid_while_ptt_active_keeps_hold_active()
    {
        var cfg = new HotkeysConfig { PttVision = "F9", PttVoiceOnly = "", SnapVision = "" };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, _) = CreateListener(cfg);
        using (listener)
        {
            keys.Set(F9);
            listener.PollOnce(now: 1.0);

            Assert.Throws<ArgumentException>(
                () => listener.Reload(new HotkeysConfig { PttVision = "F9", SnapVision = "CTRL+NOPE" }));
            Assert.Single(ptt);
            Assert.Equal(PttAction.Press, ptt[0].Action);

            keys.Clear(F9);
            listener.PollOnce(now: 2.0);
            Assert.Equal([PttAction.Press, PttAction.Release], ptt.Select(e => e.Action));
        }
    }

    [Fact]
    public void Reload_updates_bindings_live_without_restarting_thread()
    {
        var cfg = new HotkeysConfig
        {
            PollHz = 200,
            PttVision = "F9",
            PttClipboard = "F10",
            PttVoiceOnly = "",
            SnapVision = "",
        };
        var keys = new FakeNativeKeyState();
        var ptt = new List<PttEvent>();
        var actions = new List<ActionEvent>();
        var pressed = new ManualResetEventSlim(false);
        using var listener = new HotkeyListenerService(cfg, keys);
        listener.PttReceived += evt =>
        {
            ptt.Add(evt);
            if (evt.Action == PttAction.Press)
            {
                pressed.Set();
            }
        };
        listener.ActionReceived += actions.Add;

        listener.Start();
        try
        {
            Assert.True(listener.IsRunning);

            var reloaded = new HotkeysConfig
            {
                PollHz = 200,
                PttVision = "F11",
                PttClipboard = "",
                PttVoiceOnly = "",
                SnapVision = "",
                SnapClipboard = "CTRL+F12",
                StopSpeaking = "",
                SwitchProfile = "",
                ResetMemory = "",
                SaveGear = "",
            };
            listener.Reload(reloaded);
            Assert.True(listener.IsRunning);

            keys.Set(F11);
            Assert.True(pressed.Wait(SlowCiTimeout), "reloaded PTT binding did not fire");
            Assert.Equal([(PttMode.Vision, PttAction.Press)], ptt.Take(1).Select(e => (e.Mode, e.Action)));
            Assert.Single(ptt, e => e.Action == PttAction.Press);
        }
        finally
        {
            listener.Stop();
        }

        keys.Clear(F11);
        listener.PollOnce(now: 1.9);
        ptt.Clear();
        actions.Clear();

        // Old bindings are gone after reload.
        keys.Set(F9, Ctrl);
        listener.PollOnce(now: 2.0);
        Assert.Empty(ptt);
        Assert.Empty(actions);

        keys.Clear(F9, Ctrl);
        keys.Set(Ctrl, F12);
        listener.PollOnce(now: 2.1);
        Assert.Equal([new ActionEvent(HotkeyActionKind.SnapClipboard, 2.1)], actions);
        Assert.Empty(ptt);
    }

    [Fact]
    public void PollOnce_isolates_throwing_subscribers_and_keeps_ptt_releasable()
    {
        var keys = new FakeNativeKeyState();
        var secondSubscriberEvents = new List<PttEvent>();
        using var listener = new HotkeyListenerService(new HotkeysConfig(), keys);
        listener.PttReceived += _ => throw new InvalidOperationException("subscriber failure");
        listener.PttReceived += secondSubscriberEvents.Add;

        keys.Set(F9);
        listener.PollOnce(now: 1.0);
        keys.Clear(F9);
        listener.PollOnce(now: 1.1);

        Assert.Equal(
            [
                new PttEvent(PttMode.Vision, PttAction.Press, 1.0),
                new PttEvent(PttMode.Vision, PttAction.Release, 1.1),
            ],
            secondSubscriberEvents);
    }

    [Fact]
    public void Background_thread_survives_callback_errors_and_delivers_later_events()
    {
        var cfg = new HotkeysConfig { PollHz = 200 };
        var keys = new FakeNativeKeyState();
        var secondSawPress = new ManualResetEventSlim(false);
        var secondSawRelease = new ManualResetEventSlim(false);
        using var listener = new HotkeyListenerService(cfg, keys);
        listener.PttReceived += evt =>
        {
            if (evt.Action == PttAction.Press)
            {
                throw new InvalidOperationException("Event loop is closed");
            }
        };
        listener.PttReceived += evt =>
        {
            if (evt.Action == PttAction.Press)
            {
                secondSawPress.Set();
            }
            else
            {
                secondSawRelease.Set();
            }
        };

        listener.Start();
        keys.Set(F9);
        Assert.True(secondSawPress.Wait(SlowCiTimeout), "polling thread did not deliver press");
        keys.Clear(F9);
        Assert.True(secondSawRelease.Wait(SlowCiTimeout), "polling thread died after callback error");
        Assert.True(listener.IsRunning);
    }

    [Fact]
    public void Background_thread_survives_action_callback_errors()
    {
        var cfg = new HotkeysConfig { PollHz = 200 };
        var keys = new FakeNativeKeyState();
        var sawAction = new ManualResetEventSlim(false);
        var sawPttPress = new ManualResetEventSlim(false);
        using var listener = new HotkeyListenerService(cfg, keys);
        listener.ActionReceived += _ => throw new InvalidOperationException("action callback failure");
        listener.ActionReceived += _ => sawAction.Set();
        listener.PttReceived += evt =>
        {
            if (evt.Action == PttAction.Press)
            {
                sawPttPress.Set();
            }
        };

        listener.Start();
        keys.Set(Ctrl, Shift, X);
        Assert.True(sawAction.Wait(SlowCiTimeout), "action event did not fire");
        keys.Clear(Ctrl, Shift, X);
        keys.Set(F9);
        Assert.True(sawPttPress.Wait(SlowCiTimeout), "polling thread died after action callback error");
        Assert.True(listener.IsRunning);
    }

    [Fact]
    public void Stop_then_start_while_callback_is_blocked_never_leaves_two_pollers()
    {
        var cfg = new HotkeysConfig { PollHz = 200 };
        var keys = new TrackingNativeKeyState();
        using var pressEntered = new ManualResetEventSlim(false);
        using var releaseCallback = new ManualResetEventSlim(false);
        using var listener = new HotkeyListenerService(cfg, keys);
        int callbackCount = 0;
        listener.PttReceived += evt =>
        {
            if (evt.Action == PttAction.Press && Interlocked.Increment(ref callbackCount) == 1)
            {
                pressEntered.Set();
                releaseCallback.Wait(SlowCiTimeout);
            }
        };

        try
        {
            listener.Start();
            keys.Set(F9);
            Assert.True(pressEntered.Wait(SlowCiTimeout), "first PTT callback did not start");

            listener.Stop();
            listener.Start();
            keys.Mark();
            releaseCallback.Set();

            Assert.True(
                SpinWait.SpinUntil(() => !listener.IsRunning, SlowCiTimeout),
                "blocked poller did not exit after its callback returned");
            Assert.Equal(0, keys.Calls);
            Assert.Equal(0, keys.DistinctThreadCount);
            Assert.True(keys.MaxConcurrent <= 1, "two pollers called GetAsyncKeyState concurrently");

            // The old poller has exited and is joined; reset recordings before starting a new one.
            keys.Clear(F9);
            keys.Mark();
            listener.Start();
            Assert.True(listener.IsRunning);
            Assert.True(
                SpinWait.SpinUntil(() => keys.Calls >= 4, SlowCiTimeout),
                "restarted poller did not poll");
            Assert.Equal(1, keys.DistinctThreadCount);
            Assert.True(keys.MaxConcurrent <= 1);
            listener.Stop();
            Assert.False(listener.IsRunning);
        }
        finally
        {
            releaseCallback.Set();
        }
    }

    [Fact]
    public void Stop_joins_thread_and_dispose_is_idempotent()
    {
        var cfg = new HotkeysConfig { PollHz = 200 };
        var keys = new FakeNativeKeyState();
        var listener = new HotkeyListenerService(cfg, keys);

        listener.Start();
        Assert.True(listener.IsRunning);
        listener.Stop();
        Assert.False(listener.IsRunning);
        listener.Stop();
        listener.Start();
        Assert.True(listener.IsRunning);
        listener.Dispose();
        Assert.False(listener.IsRunning);
        listener.Dispose();
        listener.Stop();
        Assert.Throws<ObjectDisposedException>(() => listener.Start());
    }

    [Fact]
    public async Task PollOnce_press_is_dispatched_before_reload_release()
    {
        var cfg = new HotkeysConfig { PttVision = "F9", PttVoiceOnly = "" };
        var keys = new FakeNativeKeyState();
        using var pressLogEntered = new ManualResetEventSlim(false);
        using var allowPressLog = new ManualResetEventSlim(false);
        var logger = new BlockingLogLogger(message =>
        {
            if (message.Contains("Hotkey PTT vision: press", StringComparison.Ordinal))
            {
                pressLogEntered.Set();
                allowPressLog.Wait(SlowCiTimeout);
            }
        });
        var order = new List<PttAction>();
        using var listener = new HotkeyListenerService(cfg, keys, logger: logger);
        listener.PttReceived += evt =>
        {
            lock (order)
            {
                order.Add(evt.Action);
            }
        };
        keys.Set(F9);

        Task pollTask = Task.Factory.StartNew(
            () => listener.PollOnce(now: 1.0),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        try
        {
            Assert.True(pressLogEntered.Wait(SlowCiTimeout), "press log was not entered");
            listener.Reload(new HotkeysConfig { PttVision = "F11", PttVoiceOnly = "" });
        }
        finally
        {
            allowPressLog.Set();
        }
        await pollTask.WaitAsync(SlowCiTimeout);

        lock (order)
        {
            Assert.Equal([PttAction.Press, PttAction.Release], order);
        }
    }

    [Fact]
    public void Reload_while_ptt_key_is_still_held_does_not_duplicate_press()
    {
        var cfg = new HotkeysConfig { PttVision = "F9", PttVoiceOnly = "" };
        var clock = new FakeClock { MonotonicSeconds = 1.0 };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, _) =
            CreateListener(cfg, clock);
        using (listener)
        {
            keys.Set(F9);
            listener.PollOnce();
            clock.MonotonicSeconds = 2.0;
            listener.Reload(new HotkeysConfig { PttVision = "F9", PttVoiceOnly = "" });
            listener.PollOnce();

            Assert.Equal(
                [
                    new PttEvent(PttMode.Vision, PttAction.Press, 1.0),
                    new PttEvent(PttMode.Vision, PttAction.Release, 2.0),
                ],
                ptt);

            keys.Clear(F9);
            listener.PollOnce();
            keys.Set(F9);
            listener.PollOnce();

            Assert.Equal(
                [
                    new PttEvent(PttMode.Vision, PttAction.Press, 1.0),
                    new PttEvent(PttMode.Vision, PttAction.Release, 2.0),
                    new PttEvent(PttMode.Vision, PttAction.Press, 2.0),
                ],
                ptt);
        }
    }

    [Fact]
    public void Tap_mode_reemits_a_fresh_press_after_release()
    {
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, _) =
            CreateListener();
        using (listener)
        {
            keys.Set(F9);
            listener.PollOnce(now: 1.0);
            keys.Clear(F9);
            listener.PollOnce(now: 1.1);
            keys.Set(F9);
            listener.PollOnce(now: 1.2);
            keys.Clear(F9);
            listener.PollOnce(now: 1.3);

            Assert.Equal(
                [
                    new PttEvent(PttMode.Vision, PttAction.Press, 1.0),
                    new PttEvent(PttMode.Vision, PttAction.Release, 1.1),
                    new PttEvent(PttMode.Vision, PttAction.Press, 1.2),
                    new PttEvent(PttMode.Vision, PttAction.Release, 1.3),
                ],
                ptt);
        }
    }

    [Fact]
    public void Toggle_mic_mute_hotkey_emits_distinct_action_kind()
    {
        var cfg = new HotkeysConfig { ToggleMicMute = "F12" };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
            CreateListener(cfg);
        using (listener)
        {
            keys.Set(F12);
            listener.PollOnce(now: 4.0);
            listener.PollOnce(now: 4.02);
            keys.Clear(F12);
            listener.PollOnce(now: 4.1);

            Assert.Empty(ptt);
            Assert.Equal([new ActionEvent(HotkeyActionKind.ToggleMicMute, 4.0)], actions);
            Assert.DoesNotContain(actions, evt => evt.Action == HotkeyActionKind.ToggleMute);
        }
    }

    [Fact]
    public void Toggle_hot_mic_hotkey_emits_distinct_action_kind()
    {
        var cfg = new HotkeysConfig { ToggleHotMic = "F12" };
        (HotkeyListenerService listener, FakeNativeKeyState keys, List<PttEvent> ptt, List<ActionEvent> actions) =
            CreateListener(cfg);
        using (listener)
        {
            keys.Set(F12);
            listener.PollOnce(now: 4.0);
            listener.PollOnce(now: 4.02);
            keys.Clear(F12);
            listener.PollOnce(now: 4.1);

            Assert.Empty(ptt);
            Assert.Equal([new ActionEvent(HotkeyActionKind.ToggleHotMic, 4.0)], actions);
            Assert.DoesNotContain(actions, evt => evt.Action == HotkeyActionKind.ToggleMicMute);
        }
    }
}

internal sealed class TrackingNativeKeyState : INativeKeyState
{
    private readonly object _gate = new();
    private readonly Dictionary<int, short> _values = new();
    private readonly HashSet<int> _threads = [];
    private int _active;
    private int _maxActive;
    private int _calls;

    public int DistinctThreadCount
    {
        get
        {
            lock (_gate)
            {
                return _threads.Count;
            }
        }
    }

    public int MaxConcurrent
    {
        get
        {
            lock (_gate)
            {
                return _maxActive;
            }
        }
    }

    public int Calls
    {
        get
        {
            lock (_gate)
            {
                return _calls;
            }
        }
    }

    public void Set(params int[] virtualKeys)
    {
        lock (_gate)
        {
            foreach (int virtualKey in virtualKeys)
            {
                _values[virtualKey] = unchecked((short)0x8000);
            }
        }
    }

    public void Clear(params int[] virtualKeys)
    {
        lock (_gate)
        {
            foreach (int virtualKey in virtualKeys)
            {
                _values.Remove(virtualKey);
            }
        }
    }

    public void Mark()
    {
        lock (_gate)
        {
            _threads.Clear();
            _calls = 0;
            _maxActive = 0;
        }
    }

    public short GetAsyncKeyState(int virtualKey)
    {
        int active = Interlocked.Increment(ref _active);
        lock (_gate)
        {
            if (active > _maxActive)
            {
                _maxActive = active;
            }

            _threads.Add(Environment.CurrentManagedThreadId);
            _calls++;
        }

        Thread.Sleep(1);
        short result;
        lock (_gate)
        {
            result = _values.TryGetValue(virtualKey, out short value) ? value : (short)0;
        }

        Interlocked.Decrement(ref _active);
        return result;
    }

}

internal sealed class BlockingLogLogger : ILogger
{
    private readonly Action<string> _onLog;

    public BlockingLogLogger(Action<string> onLog)
    {
        _onLog = onLog;
    }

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
        _onLog(formatter(state, exception));
    }
}
