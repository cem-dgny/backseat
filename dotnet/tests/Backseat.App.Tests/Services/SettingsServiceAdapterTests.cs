using Backseat.App.Services;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class SettingsServiceAdapterTests
{
    [Fact]
    public async Task Patch_reloads_hotkeys_updates_snapshot_and_applies_shared_config_values()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var hotkeys = new AppTestHotkeyService();
        var adapter = new SettingsServiceAdapter(inner, bus, hotkeys);

        ConfigPatchResult result = await adapter.PatchAsync(new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch { PttVision = "F11" },
            Audio = new AudioConfigPatch { ChimesVolume = 0.42 },
            Llm = new LlmConfigPatch { CompactAtTurns = 8 },
            Tts = new TtsConfigPatch { Speed = 1.25 },
            Memory = new MemoryConfigPatch { Enabled = false, HistoryLimit = 25 },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("F11", config.Hotkeys.PttVision);
        Assert.Equal(0.42, config.Audio.ChimesVolume);
        Assert.Equal(8, config.Llm.CompactAtTurns);
        Assert.Equal(1.25, config.Tts.Speed);
        Assert.False(config.Memory.Enabled);
        Assert.Equal(25, config.Memory.HistoryLimit);

        Assert.Single(hotkeys.Reloads);
        Assert.Equal("F11", hotkeys.Reloads[0].PttVision);
        Assert.Equal("F11", bus.Snapshot.Hotkeys.PttVision);
        Assert.Equal(8, bus.Snapshot.Compaction.AutoAtTurns);
        Assert.Equal("F11", result.Config.Hotkeys.PttVision);
    }

    [Fact]
    public async Task Patch_auto_compact_toggle_emits_effective_auto_at_turns()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var adapter = new SettingsServiceAdapter(inner, bus);
        using var events = new System.Collections.Concurrent.BlockingCollection<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add);
        Assert.IsType<UiSnapshotEvent>(NextEvent(events));

        await adapter.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch { AutoCompact = false },
        });

        Assert.False(config.Llm.AutoCompact);
        Assert.Equal(0, bus.Snapshot.Compaction.AutoAtTurns);
        UiCompactionEvent disabledEvent = NextCompactionEvent(events);
        Assert.Equal(0, disabledEvent.State.AutoAtTurns);

        await adapter.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch { AutoCompact = true },
        });

        Assert.True(config.Llm.AutoCompact);
        Assert.Equal(16, bus.Snapshot.Compaction.AutoAtTurns);
        UiCompactionEvent enabledEvent = NextCompactionEvent(events);
        Assert.Equal(16, enabledEvent.State.AutoAtTurns);

        await adapter.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch { AutoCompact = false, CompactAtTurns = 12 },
        });

        Assert.False(config.Llm.AutoCompact);
        Assert.Equal(0, bus.Snapshot.Compaction.AutoAtTurns);
        UiCompactionEvent offEvent = NextCompactionEvent(events);
        Assert.Equal(0, offEvent.State.AutoAtTurns);
    }

    [Fact]
    public async Task Patch_without_hotkeys_does_not_reload_listener()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var hotkeys = new AppTestHotkeyService();
        var adapter = new SettingsServiceAdapter(inner, bus, hotkeys);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { ChimesEnabled = false },
        });

        Assert.Empty(hotkeys.Reloads);
        Assert.False(config.Audio.ChimesEnabled);
        Assert.False(bus.Snapshot.Hotkeys.PttVision == string.Empty);
    }

    [Fact]
    public async Task Invalid_patch_leaves_snapshot_and_hotkeys_unchanged()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var hotkeys = new AppTestHotkeyService();
        var adapter = new SettingsServiceAdapter(inner, bus, hotkeys);
        string originalHotkey = bus.Snapshot.Hotkeys.PttVision;

        await Assert.ThrowsAsync<ConfigValidationException>(() => adapter.PatchAsync(new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch { PttVision = "F11" },
            Audio = new AudioConfigPatch { ChimesVolume = 5.0 },
        }));

        Assert.Empty(hotkeys.Reloads);
        Assert.Equal(originalHotkey, bus.Snapshot.Hotkeys.PttVision);
        Assert.Equal("F9", config.Hotkeys.PttVision);
    }

    [Fact]
    public async Task Patch_model_calls_orchestrator_reload_once_without_restart_keys()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var orchestrator = new FakeReloadOrchestrator();
        var adapter = new SettingsServiceAdapter(inner, bus, orchestrator: orchestrator);

        ConfigPatchResult result = await adapter.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch { Model = "gemini-4-neon-high" },
        });

        Assert.Equal(1, orchestrator.ReloadCalls);
        Assert.Equal("gemini-4-neon-high", config.Llm.Model);
        Assert.Equal("gemini-4-neon-high", result.Config.Llm.Model);
        Assert.Empty(result.RestartRequired);
        Assert.Equal("gemini-4-neon-low", bus.Snapshot.Engine.LlmModel);
    }

    [Fact]
    public async Task Patch_effort_calls_orchestrator_reload_once_without_restart_keys()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", "[llm]\nmodel = \"gemini-4-pro\"\n");
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var orchestrator = new FakeReloadOrchestrator();
        var adapter = new SettingsServiceAdapter(inner, bus, orchestrator: orchestrator);

        ConfigPatchResult result = await adapter.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch { Effort = "high" },
        });

        Assert.Equal(1, orchestrator.ReloadCalls);
        Assert.Equal("high", config.Llm.Effort);
        Assert.Equal("high", result.Config.Llm.Effort);
        Assert.Empty(result.RestartRequired);
    }

    [Fact]
    public async Task Patch_non_llm_values_do_not_reload_orchestrator()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var orchestrator = new FakeReloadOrchestrator();
        var adapter = new SettingsServiceAdapter(inner, orchestrator: orchestrator);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { ChimesEnabled = false },
            Llm = new LlmConfigPatch { CompactAtTurns = 10 },
            Tts = new TtsConfigPatch { Speed = 1.2 },
        });

        Assert.Equal(0, orchestrator.ReloadCalls);
        Assert.False(config.Audio.ChimesEnabled);
        Assert.Equal(10, config.Llm.CompactAtTurns);
        Assert.Equal(1.2, config.Tts.Speed);
    }

    [Fact]
    public async Task Patch_without_orchestrator_falls_back_to_bus_llm_config()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var adapter = new SettingsServiceAdapter(inner, bus);

        await adapter.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch { Model = "claude-sonnet-5-5", Effort = "max" },
        });

        Assert.Equal("claude-sonnet-5-5", bus.Snapshot.Engine.LlmModel);
        Assert.Equal("max", bus.Snapshot.Engine.LlmEffort);
        Assert.True(bus.Snapshot.Engine.LlmReady);
    }

    [Fact]
    public async Task Patch_reload_failure_rolls_back_model_and_effort_emits_error_and_rethrows()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var orchestrator = new FakeReloadOrchestrator
        {
            OnReload = _ => Task.FromException(new InvalidOperationException("model rejected")),
        };
        var logger = new RecordingLogger();
        var adapter = new SettingsServiceAdapter(inner, bus, logger: logger, orchestrator: orchestrator);

        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => adapter.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Model = "gemini-4-pro", Effort = "high" },
            }));

        Assert.Equal("model rejected", thrown.Message);
        Assert.Equal("gemini-4-neon-low", config.Llm.Model);
        Assert.Equal("", config.Llm.Effort);
        AppConfig persisted = new ConfigLoader().Load(configPath);
        Assert.Equal("gemini-4-neon-low", persisted.Llm.Model);
        Assert.Equal("", persisted.Llm.Effort);
        Assert.Equal("gemini-4-neon-low", inner.GetView().Llm.Model);
        Assert.Equal("", inner.GetView().Llm.Effort);
        UiErrorInfo error = Assert.IsType<UiErrorInfo>(bus.Snapshot.Error);
        Assert.Equal("llm_reload_failed", error.Code);
        Assert.Equal("Could not switch models", error.Title);
        Assert.Equal("model rejected", error.Message);
        Assert.True(error.Recoverable);
        Assert.Equal(
            "Check the selected provider CLI (agy, claude, codex, or pi) and its login, then retry or reset the session.",
            error.Hint);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error && entry.Exception is InvalidOperationException);
        Assert.Equal("gemini-4-neon-low", bus.Snapshot.Engine.LlmModel);
        Assert.Equal("", bus.Snapshot.Engine.LlmEffort);
        Assert.Equal(1, orchestrator.ReloadCalls);
    }

    [Fact]
    public async Task Patch_local_reload_failure_emits_local_server_hint_instead_of_api_key()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile(
            "config.toml",
            "[llm]\nprovider = \"local\"\nmodel = \"llama3.2:latest\"\napi_base_url = \"http://localhost:11434/v1\"\n");
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var orchestrator = new FakeReloadOrchestrator
        {
            OnReload = _ => Task.FromException(new InvalidOperationException("local server offline")),
        };
        var logger = new RecordingLogger();
        var adapter = new SettingsServiceAdapter(inner, bus, logger: logger, orchestrator: orchestrator);

        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => adapter.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Model = "qwen2.5vl:7b" },
            }));

        Assert.Equal("local server offline", thrown.Message);
        Assert.Equal("llama3.2:latest", config.Llm.Model);
        UiErrorInfo error = Assert.IsType<UiErrorInfo>(bus.Snapshot.Error);
        Assert.Equal("llm_reload_failed", error.Code);
        Assert.Equal("Could not switch models", error.Title);
        Assert.Equal(
            "Start Ollama or LM Studio and check your Local server URL in Settings -> AI & Model, then retry.",
            error.Hint);
        Assert.DoesNotContain("API key", error.Hint, StringComparison.OrdinalIgnoreCase);
        Assert.True(error.Recoverable);
    }

    [Fact]
    public async Task Patch_provider_calls_orchestrator_reload_without_restart_keys()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var orchestrator = new FakeReloadOrchestrator();
        var adapter = new SettingsServiceAdapter(inner, bus, orchestrator: orchestrator);

        ConfigPatchResult result = await adapter.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch { Provider = "claude", Model = "sonnet" },
        });

        Assert.Equal(1, orchestrator.ReloadCalls);
        Assert.Equal("claude", config.Llm.Provider);
        Assert.Equal("sonnet", config.Llm.Model);
        Assert.Equal("claude", result.Config.Llm.Provider);
        Assert.Equal("sonnet", result.Config.Llm.Model);
        Assert.Empty(result.RestartRequired);
        Assert.Equal("claude", new ConfigLoader().Load(configPath).Llm.Provider);
        Assert.Equal("sonnet", new ConfigLoader().Load(configPath).Llm.Model);
    }

    [Fact]
    public async Task Patch_without_orchestrator_emits_provider_on_llm_config_event()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var adapter = new SettingsServiceAdapter(inner, bus);
        using var events = new System.Collections.Concurrent.BlockingCollection<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add);
        Assert.IsType<UiSnapshotEvent>(NextEvent(events));

        await adapter.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch
            {
                Provider = "pi",
                Model = "opencode-go/deepseek-v4.1-flash",
                Effort = "low",
            },
        });

        UiLlmConfigEvent llmEvent = NextLlmConfigEvent(events);
        Assert.Equal("pi", llmEvent.Provider);
        Assert.Equal("opencode-go/deepseek-v4.1-flash", llmEvent.Model);
        Assert.Equal("low", llmEvent.Effort);
        Assert.Equal("pi", bus.Snapshot.Engine.LlmProvider);
        Assert.Equal("opencode-go/deepseek-v4.1-flash", bus.Snapshot.Engine.LlmModel);
    }

    [Fact]
    public async Task Patch_provider_reload_failure_rolls_back_provider_model_and_effort_and_emits_restored_provider()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var orchestrator = new FakeReloadOrchestrator
        {
            OnReload = _ => Task.FromException(new InvalidOperationException("provider rejected")),
        };
        var logger = new RecordingLogger();
        var adapter = new SettingsServiceAdapter(inner, bus, logger: logger, orchestrator: orchestrator);
        using var events = new System.Collections.Concurrent.BlockingCollection<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add);
        Assert.IsType<UiSnapshotEvent>(NextEvent(events));

        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => adapter.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Provider = "claude", Model = "sonnet", Effort = "low" },
            }));

        Assert.Equal("provider rejected", thrown.Message);
        Assert.Equal("agy", config.Llm.Provider);
        Assert.Equal("gemini-4-neon-low", config.Llm.Model);
        Assert.Equal("", config.Llm.Effort);
        AppConfig persisted = new ConfigLoader().Load(configPath);
        Assert.Equal("agy", persisted.Llm.Provider);
        Assert.Equal("gemini-4-neon-low", persisted.Llm.Model);
        Assert.Equal("", persisted.Llm.Effort);
        Assert.Equal("agy", inner.GetView().Llm.Provider);
        Assert.Equal("gemini-4-neon-low", inner.GetView().Llm.Model);
        Assert.Equal("", inner.GetView().Llm.Effort);
        UiErrorInfo error = Assert.IsType<UiErrorInfo>(bus.Snapshot.Error);
        Assert.Equal("llm_reload_failed", error.Code);
        Assert.Contains("selected provider CLI", error.Hint, StringComparison.Ordinal);
        Assert.True(error.Recoverable);
        Assert.Equal("agy", bus.Snapshot.Engine.LlmProvider);
        Assert.Equal("gemini-4-neon-low", bus.Snapshot.Engine.LlmModel);
        Assert.Equal("", bus.Snapshot.Engine.LlmEffort);
        UiLlmConfigEvent restoredEvent = NextLlmConfigEvent(events);
        Assert.Equal("agy", restoredEvent.Provider);
        Assert.Equal("gemini-4-neon-low", restoredEvent.Model);
        Assert.Equal("", restoredEvent.Effort);
        Assert.Equal(1, orchestrator.ReloadCalls);
    }

    [Fact]
    public async Task Patch_reload_cancellation_propagates_and_rolls_back()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var orchestrator = new FakeReloadOrchestrator
        {
            OnReload = _ => Task.FromException(new OperationCanceledException("cancelled")),
        };
        var adapter = new SettingsServiceAdapter(inner, orchestrator: orchestrator);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch { Model = "gemini-4-neon-medium" },
        }));

        Assert.Equal("gemini-4-neon-low", config.Llm.Model);
        Assert.Equal("gemini-4-neon-low", new ConfigLoader().Load(configPath).Llm.Model);
    }

    [Fact]
    public async Task Patch_emits_ui_settings_event_only_when_ui_or_recording_mode_changes()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var adapter = new SettingsServiceAdapter(inner, bus);
        using var events = new System.Collections.Concurrent.BlockingCollection<UiEvent>();
        using IDisposable subscription = bus.Subscribe(evt => events.Add(evt));

        Assert.IsType<UiSnapshotEvent>(NextEvent(events));

        await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Speed = 1.2 },
            Audio = new AudioConfigPatch { ChimesEnabled = false },
        });
        bus.EmitContextUsage(null);
        UiEvent? next;
        while (true)
        {
            next = NextEvent(events);
            if (next is UiContextUsageEvent)
            {
                break;
            }

            Assert.IsNotType<UiSettingsEvent>(next);
        }

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { RecordingMode = "tap_silence" },
        });
        UiSettingsEvent recordingEvent = Assert.IsType<UiSettingsEvent>(NextEvent(events));
        Assert.Equal("tap_silence", recordingEvent.Settings.RecordingMode);

        await adapter.PatchAsync(new ConfigPatch
        {
            Ui = new UiConfigPatch { MinimizeToTray = true },
        });
        UiSettingsEvent uiEvent = Assert.IsType<UiSettingsEvent>(NextEvent(events));
        Assert.True(uiEvent.Settings.MinimizeToTray);
    }

    [Fact]
    public async Task Patch_tts_muted_broadcasts_ui_setting_and_stops_speaking_when_muted_during_speech()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var orchestrator = new FakeReloadOrchestrator();
        var adapter = new SettingsServiceAdapter(inner, bus, orchestrator: orchestrator);
        using var events = new System.Collections.Concurrent.BlockingCollection<UiEvent>();
        using IDisposable subscription = bus.Subscribe(evt => events.Add(evt));
        Assert.IsType<UiSnapshotEvent>(NextEvent(events));
        bus.EmitState(UiState.Speaking, detail: "Answer playing");
        Assert.IsType<UiStateEvent>(NextEvent(events));

        ConfigPatchResult result = await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { TtsMuted = true },
        });

        Assert.Empty(result.RestartRequired);
        Assert.True(config.Audio.TtsMuted);
        Assert.True(result.Config.Audio.TtsMuted);
        Assert.True(bus.Snapshot.Ui.TtsMuted);
        Assert.Equal(1, orchestrator.StopSpeakingCalls);
        UiSettingsEvent settingsEvent = Assert.IsType<UiSettingsEvent>(NextEvent(events));
        Assert.True(settingsEvent.Settings.TtsMuted);
    }

    [Theory]
    [InlineData(UiState.Ready)]
    [InlineData(UiState.Thinking)]
    [InlineData(UiState.Listening)]
    public async Task Patch_tts_muted_does_not_stop_speaking_outside_speaking_state(UiState state)
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var orchestrator = new FakeReloadOrchestrator();
        var adapter = new SettingsServiceAdapter(inner, bus, orchestrator: orchestrator);
        bus.EmitState(state);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { TtsMuted = true },
        });

        Assert.True(config.Audio.TtsMuted);
        Assert.True(bus.Snapshot.Ui.TtsMuted);
        Assert.Equal(0, orchestrator.StopSpeakingCalls);
        Assert.Equal(["muted"], orchestrator.ExitConversationCalls);
    }

    [Theory]
    [InlineData(UiState.Listening)]
    [InlineData(UiState.Thinking)]
    [InlineData(UiState.Speaking)]
    [InlineData(UiState.Ready)]
    public async Task Patch_tts_muted_exits_conversation_regardless_of_state(UiState state)
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var orchestrator = new FakeReloadOrchestrator();
        var adapter = new SettingsServiceAdapter(inner, bus, orchestrator: orchestrator);
        bus.EmitState(state);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { TtsMuted = true },
        });

        Assert.True(config.Audio.TtsMuted);
        Assert.Equal(["muted"], orchestrator.ExitConversationCalls);
    }

    [Fact]
    public async Task Patch_conversation_hotkey_hot_reloads_without_restart_required()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var hotkeys = new AppTestHotkeyService();
        var adapter = new SettingsServiceAdapter(inner, bus, hotkeys);

        ConfigPatchResult result = await adapter.PatchAsync(new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch { Conversation = "F7" },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("F7", config.Hotkeys.Conversation);
        Assert.Equal("F7", result.Config.Hotkeys.Conversation);
        Assert.Single(hotkeys.Reloads);
        Assert.Equal("F7", hotkeys.Reloads[0].Conversation);
        Assert.Equal("F7", bus.Snapshot.Hotkeys.Conversation);
        Assert.Equal("F7", new ConfigLoader().Load(configPath).Hotkeys.Conversation);
    }

    [Fact]
    public async Task Patch_unmute_does_not_stop_speaking_while_speaking()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", "[audio]\ntts_muted = true\n");
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var orchestrator = new FakeReloadOrchestrator();
        var adapter = new SettingsServiceAdapter(inner, bus, orchestrator: orchestrator);
        bus.EmitState(UiState.Speaking);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { TtsMuted = false },
        });

        Assert.False(config.Audio.TtsMuted);
        Assert.False(bus.Snapshot.Ui.TtsMuted);
        Assert.Equal(0, orchestrator.StopSpeakingCalls);
        Assert.Empty(orchestrator.ExitConversationCalls);
    }

    [Fact]
    public async Task Patch_tts_voice_updates_engine_status_on_bus()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var adapter = new SettingsServiceAdapter(inner, bus);
        string previousVoice = bus.Snapshot.Engine.TtsVoice;

        ConfigPatchResult result = await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Voice = "af_bella" },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("af_bella", config.Tts.Voice);
        Assert.NotEqual(previousVoice, bus.Snapshot.Engine.TtsVoice);
        Assert.Equal("af_bella", bus.Snapshot.Engine.TtsVoice);
        Assert.False(bus.Snapshot.Engine.TtsReady);
    }

    [Fact]
    public async Task Patch_to_tap_vad_triggers_vad_warmup_without_blocking_save()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vad = new AppTestVoiceActivityDetector
        {
            OnEnsureReady = async _ =>
            {
                await release.Task.ConfigureAwait(false);
                return true;
            },
        };
        var adapter = new SettingsServiceAdapter(inner, vad: vad);

        Task<ConfigPatchResult> patchTask = adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                RecordingMode = "tap_silence",
                SilenceDetector = "vad",
            },
        });

        ConfigPatchResult result = await patchTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(result.RestartRequired);
        Assert.True(
            SpinWait.SpinUntil(() => vad.EnsureReadyCalls == 1, TimeSpan.FromSeconds(5)),
            $"Expected one VAD warmup call, saw {vad.EnsureReadyCalls}.");
        Assert.False(vad.IsReady);

        release.SetResult();
        Assert.True(
            SpinWait.SpinUntil(() => vad.IsReady, TimeSpan.FromSeconds(5)),
            "Expected the background warmup to complete.");
        Assert.Equal(1, vad.EnsureReadyCalls);
    }

    [Fact]
    public async Task Patch_in_hold_mode_never_triggers_vad_warmup()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = true };
        var adapter = new SettingsServiceAdapter(inner, vad: vad);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { ChimesEnabled = false },
        });
        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { RecordingMode = "hold", SilenceDetector = "vad" },
        });

        Assert.Equal(0, vad.EnsureReadyCalls);
    }

    [Fact]
    public async Task Patch_to_open_mic_vad_triggers_vad_warmup_and_audio_reload()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = true };
        var orchestrator = new FakeReloadOrchestrator();
        var adapter = new SettingsServiceAdapter(
            inner,
            vad: vad,
            orchestrator: orchestrator);

        ConfigPatchResult result = await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                RecordingMode = "open_mic",
                SilenceDetector = "vad",
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("open_mic", config.Audio.RecordingMode);
        Assert.Equal(1, orchestrator.AudioReloadCalls);
        Assert.True(
            SpinWait.SpinUntil(() => vad.EnsureReadyCalls == 1, TimeSpan.FromSeconds(5)),
            $"Expected one VAD warmup call, saw {vad.EnsureReadyCalls}.");
        Assert.True(
            SpinWait.SpinUntil(() => vad.IsReady, TimeSpan.FromSeconds(5)),
            "Expected the background warmup to complete.");
    }

    [Fact]
    public async Task Patch_controller_tap_voice_mode_triggers_vad_warmup_in_hold_mode()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = true };
        var adapter = new SettingsServiceAdapter(inner, vad: vad);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                RecordingMode = "hold",
                SilenceDetector = "vad",
            },
            ControllerHotkeys = new ControllerHotkeysConfigPatch
            {
                Enabled = true,
                VoiceTriggerMode = "tap",
            },
        });

        Assert.True(
            SpinWait.SpinUntil(() => vad.EnsureReadyCalls == 1, TimeSpan.FromSeconds(5)),
            $"Expected one VAD warmup call, saw {vad.EnsureReadyCalls}.");
        Assert.True(
            SpinWait.SpinUntil(() => vad.IsReady, TimeSpan.FromSeconds(5)),
            "Expected the background warmup to complete.");
    }

    [Fact]
    public async Task Patch_open_mic_vad_warmup_failure_reports_error_to_orchestrator()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = false };
        var orchestrator = new FakeReloadOrchestrator();
        var adapter = new SettingsServiceAdapter(
            inner,
            vad: vad,
            orchestrator: orchestrator);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                RecordingMode = "open_mic",
                SilenceDetector = "vad",
            },
        });

        Assert.True(
            SpinWait.SpinUntil(
                () => orchestrator.VadWarmupReports.Count == 1,
                TimeSpan.FromSeconds(5)),
            "Expected the adapter to report VAD warmup status to the orchestrator.");
        (bool Ready, string? Error) report = orchestrator.VadWarmupReports[0];
        Assert.False(report.Ready);
        Assert.NotNull(report.Error);
        Assert.Contains("VAD", report.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Patch_in_tap_rms_mode_never_triggers_vad_warmup()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = true };
        var adapter = new SettingsServiceAdapter(inner, vad: vad);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                RecordingMode = "tap_silence",
                SilenceDetector = "rms",
            },
        });

        Assert.Equal(0, vad.EnsureReadyCalls);
    }

    [Fact]
    public async Task Patch_in_tap_vad_when_already_ready_does_not_rewarm()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile(
            "config.toml",
            "[audio]\nrecording_mode = \"tap_silence\"\nsilence_detector = \"vad\"\n");
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var vad = new AppTestVoiceActivityDetector { IsReady = true, EnsureReadyResult = true };
        var adapter = new SettingsServiceAdapter(inner, vad: vad);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { ChimesEnabled = false },
        });

        Assert.Equal(0, vad.EnsureReadyCalls);
    }

    [Fact]
    public async Task Patch_to_tap_vad_when_not_ready_triggers_warmup_even_if_previous_was_tap_vad()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile(
            "config.toml",
            "[audio]\nrecording_mode = \"tap_silence\"\nsilence_detector = \"vad\"\n");
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var vad = new AppTestVoiceActivityDetector { IsReady = false, EnsureReadyResult = true };
        var adapter = new SettingsServiceAdapter(inner, vad: vad);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { VadThreshold = 0.6 },
        });

        Assert.True(
            SpinWait.SpinUntil(() => vad.EnsureReadyCalls == 1, TimeSpan.FromSeconds(5)),
            $"Expected one VAD warmup call, saw {vad.EnsureReadyCalls}.");
    }

    [Fact]
    public async Task Patch_vad_warmup_failure_logs_warning_and_does_not_fail_patch()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = false };
        var logger = new RecordingLogger();
        var adapter = new SettingsServiceAdapter(inner, logger: logger, vad: vad);

        ConfigPatchResult result = await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                RecordingMode = "tap_silence",
                SilenceDetector = "vad",
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("tap_silence", config.Audio.RecordingMode);
        Assert.Equal("vad", config.Audio.SilenceDetector);
        Assert.True(
            SpinWait.SpinUntil(
                () => logger.Entries.Any(entry =>
                    entry.Level == LogLevel.Warning
                    && entry.Message.Contains("Silero VAD warmup", StringComparison.Ordinal)),
                TimeSpan.FromSeconds(5)),
            "Expected a warning log when VAD warmup returns false.");
        Assert.Equal(1, vad.EnsureReadyCalls);
    }

    [Fact]
    public async Task Dispose_cancels_and_waits_for_in_flight_vad_warmup()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vad = new AppTestVoiceActivityDetector
        {
            OnEnsureReady = async ct =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                    return true;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    canceled.TrySetResult();
                    return false;
                }
            },
        };
        var logger = new RecordingLogger();
        var adapter = new SettingsServiceAdapter(inner, logger: logger, vad: vad);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                RecordingMode = "tap_silence",
                SilenceDetector = "vad",
            },
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        adapter.Dispose();

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, vad.EnsureReadyCalls);
        Assert.DoesNotContain(
            logger.Entries,
            entry => entry.Level == LogLevel.Warning
                && entry.Message.Contains("Silero VAD warmup", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Patch_vad_warmup_exception_logs_warning_and_does_not_fail_patch()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var vad = new AppTestVoiceActivityDetector
        {
            OnEnsureReady = _ => Task.FromException<bool>(new InvalidOperationException("vad boom")),
        };
        var logger = new RecordingLogger();
        var adapter = new SettingsServiceAdapter(inner, logger: logger, vad: vad);

        ConfigPatchResult result = await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                RecordingMode = "tap_silence",
                SilenceDetector = "vad",
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.True(
            SpinWait.SpinUntil(
                () => logger.Entries.Any(entry =>
                    entry.Level == LogLevel.Warning
                    && entry.Exception is InvalidOperationException),
                TimeSpan.FromSeconds(5)),
            "Expected a warning log for the VAD warmup exception.");
        Assert.Equal(1, vad.EnsureReadyCalls);
    }

    [Fact]
    public async Task Patch_audio_devices_reloads_orchestrator_with_only_changed_devices()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var orchestrator = new FakeReloadOrchestrator();
        var adapter = new SettingsServiceAdapter(inner, orchestrator: orchestrator);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { InputDevice = "USB Mic" },
        });
        Assert.Single(orchestrator.ReloadAudioDeviceCalls);
        Assert.Equal("USB Mic", orchestrator.ReloadAudioDeviceCalls[0].Input);
        Assert.Null(orchestrator.ReloadAudioDeviceCalls[0].Output);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { InputDevice = "USB Mic" },
        });
        Assert.Single(orchestrator.ReloadAudioDeviceCalls);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { OutputDevice = "Desk Speakers" },
        });
        Assert.Equal("Desk Speakers", orchestrator.ReloadAudioDeviceCalls[^1].Output);
        Assert.Null(orchestrator.ReloadAudioDeviceCalls[^1].Input);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { InputDevice = "", OutputDevice = "" },
        });
        Assert.Equal(string.Empty, orchestrator.ReloadAudioDeviceCalls[^1].Input);
        Assert.Equal(string.Empty, orchestrator.ReloadAudioDeviceCalls[^1].Output);

        await adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { ChimesEnabled = false },
        });
        Assert.Equal(3, orchestrator.ReloadAudioDeviceCalls.Count);
    }

    [Fact]
    public async Task Patch_invalid_audio_device_does_not_reload_audio_devices()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var orchestrator = new FakeReloadOrchestrator();
        var adapter = new SettingsServiceAdapter(inner, orchestrator: orchestrator);

        await Assert.ThrowsAsync<ConfigValidationException>(() => adapter.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { InputDevice = "New Mic", ChimesVolume = 5.0 },
        }));

        Assert.Empty(orchestrator.ReloadAudioDeviceCalls);
        Assert.Equal(string.Empty, config.Audio.InputDevice);
    }

    [Fact]
    public async Task Patch_stt_and_tts_compute_devices_pass_through_and_surface_restart_required()
    {
        var captured = new List<ConfigPatch>();
        var fakeInner = new ComputeDeviceFakeConfigService(patch =>
        {
            captured.Add(patch);
            return new ConfigPatchResult
            {
                Config = new ConfigView
                {
                    Stt = new SttConfigView { Device = patch.Stt?.Device ?? "cuda" },
                    Tts = new TtsConfigView { Device = patch.Tts?.Device ?? "cuda" },
                },
                RestartRequired = [],
            };
        });
        using var adapter = new SettingsServiceAdapter(fakeInner);

        ConfigPatchResult sttResult = await adapter.PatchAsync(new ConfigPatch
        {
            Stt = new SttConfigPatch { Device = "cpu" },
        });

        Assert.Single(captured);
        Assert.Equal("cpu", captured[0].Stt!.Device);
        Assert.Equal(["stt.device"], sttResult.RestartRequired);

        ConfigPatchResult ttsResult = await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Device = "cpu" },
        });

        Assert.Equal(2, captured.Count);
        Assert.Equal("cpu", captured[1].Tts!.Device);
        Assert.Equal(["tts.device"], ttsResult.RestartRequired);

        var dedupInner = new ComputeDeviceFakeConfigService(patch => new ConfigPatchResult
        {
            Config = new ConfigView
            {
                Stt = new SttConfigView { Device = patch.Stt?.Device ?? "cuda" },
                Tts = new TtsConfigView { Device = patch.Tts?.Device ?? "cuda" },
                Poe2 = new Poe2ConfigView { Enabled = patch.Poe2?.Enabled ?? true },
            },
            RestartRequired = ["poe2.enabled", "stt.device", "tts.device"],
        });
        using var dedupAdapter = new SettingsServiceAdapter(dedupInner);
        ConfigPatchResult combined = await dedupAdapter.PatchAsync(new ConfigPatch
        {
            Stt = new SttConfigPatch { Device = "cpu" },
            Tts = new TtsConfigPatch { Device = "cpu" },
            Poe2 = new Poe2ConfigPatch { Enabled = false },
        });

        Assert.Equal(["poe2.enabled", "stt.device", "tts.device"], combined.RestartRequired);
    }

    [Fact]
    public async Task Patch_reverting_compute_devices_to_running_value_clears_restart_keys()
    {
        var inner = new ComputeDeviceFakeConfigService(patch => new ConfigPatchResult
        {
            Config = new ConfigView
            {
                Stt = new SttConfigView { Device = patch.Stt?.Device ?? "cuda" },
                Tts = new TtsConfigView { Device = patch.Tts?.Device ?? "cuda" },
            },
            RestartRequired = ["stt.device", "tts.device"],
        });
        using var adapter = new SettingsServiceAdapter(inner);

        ConfigPatchResult changed = await adapter.PatchAsync(new ConfigPatch
        {
            Stt = new SttConfigPatch { Device = "cpu" },
            Tts = new TtsConfigPatch { Device = "cpu" },
        });
        Assert.Equal(["stt.device", "tts.device"], changed.RestartRequired);

        ConfigPatchResult revertedStt = await adapter.PatchAsync(new ConfigPatch
        {
            Stt = new SttConfigPatch { Device = "cuda" },
        });
        Assert.Equal(["tts.device"], revertedStt.RestartRequired);

        ConfigPatchResult revertedBoth = await adapter.PatchAsync(new ConfigPatch
        {
            Stt = new SttConfigPatch { Device = "cuda" },
            Tts = new TtsConfigPatch { Device = "cuda" },
        });
        Assert.Empty(revertedBoth.RestartRequired);
    }

    private sealed class ComputeDeviceFakeConfigService(Func<ConfigPatch, ConfigPatchResult> onPatch) : IConfigService
    {
        public AppConfig Config { get; } = new();

        public ConfigView GetView() => new();

        public Task<ConfigPatchResult> PatchAsync(ConfigPatch patch) => Task.FromResult(onPatch(patch));
    }

    private static UiEvent NextEvent(
        System.Collections.Concurrent.BlockingCollection<UiEvent> events)
    {
        bool taken = events.TryTake(out UiEvent? evt, TimeSpan.FromSeconds(5));
        Assert.True(taken, "Timed out waiting for a UI event.");
        return evt!;
    }

    private static UiLlmConfigEvent NextLlmConfigEvent(
        System.Collections.Concurrent.BlockingCollection<UiEvent> events)
    {
        UiEvent? evt = null;
        while (evt is not UiLlmConfigEvent)
        {
            bool taken = events.TryTake(out evt, TimeSpan.FromSeconds(5));
            Assert.True(taken, "Timed out waiting for a UI LLM config event.");
        }

        return (UiLlmConfigEvent)evt;
    }

    private static UiCompactionEvent NextCompactionEvent(
        System.Collections.Concurrent.BlockingCollection<UiEvent> events)
    {
        while (true)
        {
            UiEvent evt = NextEvent(events);
            if (evt is UiCompactionEvent compaction)
            {
                return compaction;
            }
        }
    }
}

internal sealed class FakeReloadOrchestrator : IOrchestrator
{
    public int ReloadCalls { get; private set; }

    public int AudioReloadCalls { get; private set; }

    public string? LastError { get; private set; }

    public List<(bool Ready, string? Error)> VadWarmupReports { get; } = [];

    public List<(string? Input, string? Output)> ReloadAudioDeviceCalls { get; } = [];

    public int StopSpeakingCalls { get; private set; }

    public List<string> ExitConversationCalls { get; } = [];

    public Func<CancellationToken, Task>? OnReload { get; set; }

    public CopilotOrchestratorSnapshot Snapshot => new();

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    public Task HandlePttAsync(PttEvent evt) => Task.CompletedTask;

    public Task HandleActionAsync(ActionEvent evt) => Task.CompletedTask;

    public int StageClipboardText(string text) => 0;

    public bool RemoveStagedItem(string itemId) => false;

    public void ClearStaging()
    {
    }

    public StagingState GetStagingState() => new();

    public IReadOnlyList<GearSlotInfo> GetGearSlots() => [];

    public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now") =>
        Task.FromResult("skipped");

    public Task<GameProfile> SwitchProfileToAsync(string key) => Task.FromResult(new GameProfile(key, key));

    public Task ResetSessionAsync() => Task.CompletedTask;

    public Task StopSpeakingAsync()
    {
        StopSpeakingCalls++;
        return Task.CompletedTask;
    }

    public Task ExitConversationAsync(string reason = "external", CancellationToken ct = default)
    {
        ExitConversationCalls.Add(reason);
        return Task.CompletedTask;
    }

    public Task CancelCurrentTurnAsync() => Task.CompletedTask;

    public Task ReloadProfilePromptAsync(string key, string content) => Task.CompletedTask;

    public void HandleBackendRecycle(string reason)
    {
    }

    public Task ReloadLlmConfigurationAsync(CancellationToken ct = default)
    {
        ReloadCalls++;
        return OnReload is null ? Task.CompletedTask : OnReload(ct);
    }

    public void ReloadAudioDevices(string? inputDevice, string? outputDevice)
    {
        ReloadAudioDeviceCalls.Add((inputDevice, outputDevice));
    }

    public void ReloadAudioConfiguration()
    {
        AudioReloadCalls++;
    }

    public void ReportVadWarmupStatus(bool ready, string? error)
    {
        LastError = ready ? null : error;
        VadWarmupReports.Add((ready, error));
    }

    public Task CloseAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class RecordingLogger : ILogger
{
    private readonly object _gate = new();
    private readonly List<(LogLevel Level, Exception? Exception, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, Exception? Exception, string Message)> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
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
        lock (_gate)
        {
            _entries.Add((logLevel, exception, formatter(state, exception)));
        }
    }
}
