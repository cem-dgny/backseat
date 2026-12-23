using System.Collections.Concurrent;
using System.IO;
using System.Windows.Input;
using Backseat.App;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Memory;
using Backseat.Core.Storage;
using Backseat.Windows.Audio;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class F5CompositionTests
{
    private const string ConfigText = """
[profiles]
active = "poe2"

[profiles.poe2]
display_name = "Path of Exile 2"
prompt_file = "profiles/poe2.md"
gear_file = "profiles/poe2_gear.md"
character_file = "profiles/poe2_character.json"
handoff_file = "profiles/poe2_handoff.md"
memory_schema = "poe2"

[profiles.general]
display_name = "General Gaming"
prompt_file = "profiles/general.md"
character_file = "profiles/general_character.json"
handoff_file = "profiles/general_handoff.md"
memory_schema = "generic"
""";

    [Fact]
    public void Repo_root_locator_resolves_from_simulated_visual_studio_bin_directory()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("config.example.toml", "x");
        Directory.CreateDirectory(temp.Combine("profiles"));
        string bin = temp.Combine("dotnet", "src", "Backseat.App", "bin", "Debug", "net10.0-windows");
        Directory.CreateDirectory(bin);

        RepoRootResult result = Backseat.App.Services.RepoRootLocator.Locate(
            args: [],
            currentDirectory: bin,
            baseDirectory: bin);

        Assert.Equal(Path.GetFullPath(temp.Root), result.RepositoryRoot);
        Assert.Equal(Path.GetFullPath(Path.Combine(temp.Root, "config.toml")), result.ConfigPath);
        Assert.False(result.FromExplicitConfig);
    }

    [Fact]
    public void Repo_root_locator_honors_explicit_config_from_any_directory()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        string elsewhere = temp.Combine("somewhere");
        Directory.CreateDirectory(elsewhere);

        RepoRootResult result = Backseat.App.Services.RepoRootLocator.Locate(
            args: ["--config", configPath],
            currentDirectory: elsewhere,
            baseDirectory: elsewhere);

        Assert.True(result.FromExplicitConfig);
        Assert.Equal(Path.GetFullPath(configPath), result.ConfigPath);
        Assert.Equal(Path.GetFullPath(temp.Root), result.RepositoryRoot);
    }

    [Fact]
    public async Task AppHost_startup_warmup_shutdown_lifecycle_with_fake_engines()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("dotnet/src/Backseat.MemCli/bin/Debug/net10.0/backseat-mem.exe", "fake");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var memory = new AppTestMemoryService();
        var stt = new AppTestSpeechToText();
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        int prepareCudaCalls = 0;
        var dependencies = CreateDependencies(
            logger,
            memory,
            stt,
            tts,
            llm,
            orchestrator,
            hotkeys,
            _ => prepareCudaCalls++);

        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            dependencies);

        Assert.Equal(Path.GetFullPath(configPath), host.ConfigPath);
        Assert.Equal(Path.GetFullPath(temp.Root), host.RepositoryRoot);
        Assert.Equal("poe2", host.Config.ActiveProfileKey);
        Assert.Equal(UiState.Starting, host.Bus.Snapshot.State);
        Assert.Equal("Initializing local models", host.Bus.Snapshot.Detail);
        Assert.Equal(0, stt.WarmupCalls);
        Assert.Equal(0, tts.WarmupCalls);
        Assert.Equal(0, llm.StartCalls);
        Assert.NotNull(host.MemoryToken);
        Assert.Equal(64, host.MemoryToken!.Length);
        Assert.True(host.MemoryToken.All(character => Uri.IsHexDigit(character)));
        Assert.NotNull(host.MemCliPath);
        Assert.EndsWith("backseat-mem.exe", host.MemCliPath, StringComparison.OrdinalIgnoreCase);

        await host.StartAsync();

        Assert.Equal(1, prepareCudaCalls);
        Assert.Equal(1, stt.WarmupCalls);
        Assert.Equal(1, tts.WarmupCalls);
        Assert.Equal(1, llm.StartCalls);
        Assert.True(hotkeys.Started);
        Assert.Equal(UiState.Ready, host.Bus.Snapshot.State);
        Assert.Equal("F8 Talk \u00B7 Hold F9 + Screenshot", host.Bus.Snapshot.Detail);
        Assert.Equal(1, orchestrator.MarkReadyCalls);
        Assert.True(host.Bus.Snapshot.Engine.SttReady);
        Assert.True(host.Bus.Snapshot.Engine.TtsReady);
        Assert.True(host.Bus.Snapshot.Engine.LlmReady);
        Assert.NotNull(host.RpcServer);
        Assert.True(host.RpcServer!.Port > 0);

        host.Logger.Info("test", $"extension token={host.MemoryToken}");
        string logText = File.ReadAllText(logger.LogFilePath);
        Assert.Contains("Resolved config=", logText);
        Assert.Contains($"repository={Path.GetFullPath(temp.Root)}", logText);
        Assert.Contains("active_profile=poe2", logText);
        Assert.Contains("Whisper STT ready", logText);
        Assert.Contains("Hotkey listener started", logText);
        Assert.DoesNotContain(host.MemoryToken, logText);
        Assert.Contains("[REDACTED]", logText);

        await host.ShutdownAsync();

        Assert.True(host.IsShutdown);
        Assert.True(hotkeys.StopCalls >= 1);
        Assert.True(hotkeys.Disposed);
        Assert.NotEmpty(orchestrator.CloseCalls);
        Assert.True(memory.Closed);
        Assert.Equal(1, memory.CloseCalls);

        await host.ShutdownAsync();
        Assert.Single(orchestrator.CloseCalls);
        Assert.Equal(1, memory.CloseCalls);
    }

    [Fact]
    public async Task AppHost_llm_startup_failure_reaches_ready_with_hotkeys_active()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var memory = new AppTestMemoryService();
        var stt = new AppTestSpeechToText();
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend
        {
            OnStart = _ => throw new InvalidOperationException("agy missing"),
        };
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
            },
            CreateDependencies(logger, memory, stt, tts, llm, orchestrator, hotkeys));

        var errorEvent = new TaskCompletionSource<UiErrorEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable subscription = host.Bus.Subscribe(evt =>
        {
            if (evt is UiErrorEvent error)
            {
                errorEvent.TrySetResult(error);
            }
        });

        await host.StartAsync();

        Assert.Equal(UiState.Ready, host.Bus.Snapshot.State);
        Assert.Equal("LLM unavailable; hotkeys active", host.Bus.Snapshot.Detail);
        Assert.Null(host.Bus.Snapshot.Error);
        UiErrorEvent captured = await errorEvent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        UiErrorInfo? error = captured.Error;
        Assert.NotNull(error);
        Assert.Equal("llm_startup_failed", error!.Code);
        Assert.Equal("LLM backend failed to start", error.Title);
        Assert.Contains("agy missing", error.Message);
        Assert.Equal("Check agy installation and login, then retry.", error.Hint);
        Assert.True(error.Recoverable);
        Assert.False(host.Bus.Snapshot.Engine.LlmReady);
        Assert.True(host.Bus.Snapshot.Engine.SttReady);
        Assert.True(host.Bus.Snapshot.Engine.TtsReady);
        Assert.True(hotkeys.Started);
        Assert.Equal(1, orchestrator.MarkReadyCalls);

        await host.ShutdownAsync();
        Assert.True(memory.Closed);
        Assert.NotEmpty(orchestrator.CloseCalls);
    }

    [Fact]
    public async Task AppHost_tap_silence_mode_emits_tap_ready_detail_and_marks_ready()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile(
            "config.toml",
            ConfigText + "\n[audio]\nrecording_mode = \"tap_silence\"\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var memory = new AppTestMemoryService();
        var stt = new AppTestSpeechToText();
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = true };
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
            },
            CreateDependencies(
                logger,
                memory,
                stt,
                tts,
                llm,
                orchestrator,
                hotkeys,
                voiceActivityDetector: vad));

        await host.StartAsync();

        Assert.Equal(UiState.Ready, host.Bus.Snapshot.State);
        Assert.Equal("F8 Talk \u00B7 Tap F9 + Screenshot", host.Bus.Snapshot.Detail);
        Assert.Equal(1, orchestrator.MarkReadyCalls);
        Assert.Equal(1, vad.EnsureReadyCalls);

        await host.ShutdownAsync();
    }

    [Fact]
    public async Task AppHost_wires_tester_services_and_settings_patch_updates_ui_snapshot()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var memory = new AppTestMemoryService();
        var stt = new AppTestSpeechToText();
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var audioTest = new AppTestAudioTestService();
        var diagnostics = new AppTestHotkeyDiagnosticsLauncher();
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            CreateDependencies(
                logger,
                memory,
                stt,
                tts,
                llm,
                orchestrator,
                hotkeys,
                audioTest: audioTest,
                hotkeyDiagnostics: diagnostics));

        Assert.Same(audioTest, host.AudioTestService);
        Assert.Same(diagnostics, host.HotkeyDiagnostics);
        Assert.IsType<SettingsServiceAdapter>(host.Settings);
        Assert.False(host.Shell.MinimizeToTray);
        Assert.False(host.Shell.CloseToTray);
        Assert.False(host.Shell.TrayEnabled);

        ConfigPatchResult patch = await host.Settings.PatchAsync(new ConfigPatch
        {
            Ui = new UiConfigPatch
            {
                SpeakTypedReplies = true,
                MinimizeToTray = true,
                CloseToTray = true,
            },
        });

        Assert.Empty(patch.RestartRequired);
        Assert.True(host.Config.Ui.SpeakTypedReplies);
        Assert.True(host.Config.Ui.MinimizeToTray);
        Assert.True(host.Config.Ui.CloseToTray);
        Assert.True(host.Bus.Snapshot.Ui.SpeakTypedReplies);
        Assert.True(host.Bus.Snapshot.Ui.MinimizeToTray);
        Assert.True(host.Bus.Snapshot.Ui.CloseToTray);
        SpinWait.SpinUntil(
            () => host.Shell.MinimizeToTray
                && host.Shell.CloseToTray
                && host.Shell.TrayEnabled
                && host.Shell.Live.SpeakTypedReplies,
            TimeSpan.FromSeconds(5));
        Assert.True(host.Shell.MinimizeToTray);
        Assert.True(host.Shell.CloseToTray);
        Assert.True(host.Shell.TrayEnabled);
        Assert.True(host.Shell.Live.SpeakTypedReplies);

        await host.StartAsync();

        Assert.Equal(UiState.Ready, host.Bus.Snapshot.State);
        Assert.Equal("F8 Talk \u00B7 Hold F9 + Screenshot", host.Bus.Snapshot.Detail);
        Assert.Equal(1, orchestrator.MarkReadyCalls);

        await host.ShutdownAsync();

        Assert.Equal(1, audioTest.DisposeCalls);
        Assert.Equal(1, diagnostics.DisposeCalls);
    }

    [Fact]
    public async Task AppHost_settings_adapter_reloads_orchestrator_on_model_and_effort_patches()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var memory = new AppTestMemoryService();
        var stt = new AppTestSpeechToText();
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            CreateDependencies(logger, memory, stt, tts, llm, orchestrator, hotkeys));
        try
        {
            await host.StartAsync();

            Assert.IsType<SettingsServiceAdapter>(host.Settings);
            Assert.Equal(UiState.Ready, host.Bus.Snapshot.State);

            ConfigPatchResult modelPatch = await host.Settings.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Model = "gemini-4-pro" },
            });

            Assert.Empty(modelPatch.RestartRequired);
            Assert.Equal("gemini-4-pro", host.Config.Llm.Model);
            Assert.Equal(1, orchestrator.ReloadLlmCalls);

            ConfigPatchResult effortPatch = await host.Settings.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch { Effort = "high" },
            });

            Assert.Empty(effortPatch.RestartRequired);
            Assert.Equal("high", host.Config.Llm.Effort);
            Assert.Equal(2, orchestrator.ReloadLlmCalls);

            ConfigPatchResult unrelatedPatch = await host.Settings.PatchAsync(new ConfigPatch
            {
                Audio = new AudioConfigPatch { ChimesEnabled = false },
            });

            Assert.Empty(unrelatedPatch.RestartRequired);
            Assert.Equal(2, orchestrator.ReloadLlmCalls);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public void Lazy_speech_wrappers_forward_progress_to_inner_instances()
    {
        var stt = new AppTestSpeechToText();
        stt.OnWarmup = () => stt.LastWarmupProgress?.Report(0.42);
        var tts = new AppTestTextToSpeech();
        tts.OnWarmup = () => tts.LastWarmupProgress?.Report(0.25);
        using var lazyStt = new AppHost.LazySpeechToText(_ => stt, "whisper-large-v3-turbo", "cuda");
        using var lazyTts = new AppHost.LazyTextToSpeech(_ => tts, "af_heart", "cuda");
        var sttProgress = new CollectingProgress();
        var ttsProgress = new CollectingProgress();

        lazyStt.Warmup(sttProgress);
        lazyTts.Warmup(ttsProgress);

        Assert.Same(sttProgress, stt.LastWarmupProgress);
        Assert.Same(ttsProgress, tts.LastWarmupProgress);
        Assert.Equal(1, stt.ProgressWarmupCalls);
        Assert.Equal(0, stt.ParameterlessWarmupCalls);
        Assert.Equal(1, tts.ProgressWarmupCalls);
        Assert.Equal(0, tts.ParameterlessWarmupCalls);
        Assert.Equal(new[] { 0.42 }, sttProgress.Values);
        Assert.Equal(new[] { 0.25 }, ttsProgress.Values);
    }

    [Fact]
    public async Task AppHost_startup_emits_ordered_warmup_steps_and_clears_on_ready()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var memory = new AppTestMemoryService();
        var stt = new AppTestSpeechToText();
        stt.OnWarmup = () => stt.LastWarmupProgress?.Report(0.42);
        var tts = new AppTestTextToSpeech();
        tts.OnWarmup = () => tts.LastWarmupProgress?.Report(0.25);
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            CreateDependencies(logger, memory, stt, tts, llm, orchestrator, hotkeys));
        var events = new List<UiEvent>();
        using IDisposable subscription = host.Bus.Subscribe(events.Add, new InlineSynchronizationContext());
        try
        {
            await host.StartAsync();

            Assert.Equal(UiState.Ready, host.Bus.Snapshot.State);
            Assert.Null(host.Bus.Snapshot.Warmup);
            List<WarmupProgress> warmups = events
                .OfType<UiWarmupEvent>()
                .Select(evt => evt.Progress)
                .ToList();
            Assert.NotEmpty(warmups);

            string[] order =
            [
                WarmupStepIds.Cuda,
                WarmupStepIds.ClientLog,
                WarmupStepIds.Whisper,
                WarmupStepIds.Kokoro,
                WarmupStepIds.Agy,
            ];
            int[] firstRunningEvents = order
                .Select(id => warmups.FindIndex(progress => progress.Steps.Any(
                    step => step.Id == id && step.State == WarmupStepState.Running)))
                .ToArray();
            Assert.All(firstRunningEvents, index => Assert.True(index >= 0));
            Assert.Equal(firstRunningEvents.OrderBy(index => index).ToArray(), firstRunningEvents);
            Assert.Contains(warmups, progress => Step(progress, WarmupStepIds.Whisper).ProgressPercent == 42.0);
            Assert.Contains(warmups, progress => Step(progress, WarmupStepIds.Kokoro).ProgressPercent == 25.0);

            WarmupProgress final = warmups[^1];
            Assert.Equal(order, final.Steps.Select(step => step.Id).ToArray());
            Assert.All(final.Steps, step => Assert.Equal(WarmupStepState.Done, step.State));
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_speech_warmup_failure_emits_startup_failed_error()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var memory = new AppTestMemoryService();
        var stt = new AppTestSpeechToText
        {
            OnWarmup = () => throw new InvalidOperationException("whisper model missing"),
        };
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
            },
            CreateDependencies(logger, memory, stt, tts, llm, orchestrator, hotkeys));

        await host.StartAsync();

        Assert.Equal(UiState.Error, host.Bus.Snapshot.State);
        Assert.NotNull(host.Bus.Snapshot.Error);
        Assert.Equal("startup_failed", host.Bus.Snapshot.Error!.Code);
        Assert.Equal("Engine startup failed", host.Bus.Snapshot.Error.Title);
        Assert.Contains("whisper model missing", host.Bus.Snapshot.Error.Message);
        Assert.Equal(0, hotkeys.StartCalls);

        await host.ShutdownAsync();
        Assert.True(memory.Closed);
        Assert.NotEmpty(orchestrator.CloseCalls);
    }

    [Fact]
    public async Task AppHost_shutdown_releases_memory_owner_lock()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", "# Path of Exile 2");
        temp.WriteFile("profiles/general.md", "# General");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var stt = new AppTestSpeechToText();
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var dependencies = new AppHostDependencies
        {
            Logger = logger,
            Dispatcher = new ImmediateUiDispatcher(),
            SpeechToText = stt,
            TextToSpeech = tts,
            LlmBackend = llm,
            Orchestrator = orchestrator,
            Hotkeys = hotkeys,
            Recorder = new AppTestRecorder(),
            Player = new AppTestPlayer(),
            ScreenCapture = new AppTestScreenCapture(),
            Clipboard = new AppTestClipboard(),
            DisableChimes = true,
            DisableClientLog = true,
            PrepareCuda = _ => Task.CompletedTask,
        };

        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
            },
            dependencies);

        Assert.NotNull(host.Memory);
        await host.StartAsync();
        string lockPath = temp.Combine("profiles", ".backseat-history", ".owner.lock");
        Assert.True(File.Exists(lockPath), $"Expected owner lock at {lockPath}");

        using (var probe = new OwnerLock(lockPath))
        {
            Assert.False(probe.Acquire());
        }

        await host.ShutdownAsync();

        using (var probeAfter = new OwnerLock(lockPath))
        {
            Assert.True(probeAfter.Acquire());
            probeAfter.Release();
        }
    }

    [Fact]
    public async Task AppHost_shutdown_marshals_character_bindings_and_disposes_toasts_on_ui_thread()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        using var dispatcher = new SingleThreadUiDispatcher();
        var memory = new AppTestMemoryService();
        var stt = new AppTestSpeechToText();
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
            },
            CreateDependencies(logger, memory, stt, tts, llm, orchestrator, hotkeys, dispatcher: dispatcher));

        host.Shell.Navigate(AppView.Character);
        int violations = 0;
        void Bind(ICommand command)
        {
            command.CanExecuteChanged += (_, _) =>
            {
                if (!dispatcher.CheckAccess())
                {
                    Interlocked.Increment(ref violations);
                    throw new InvalidOperationException(
                        "The calling thread cannot access this object because a different thread owns it.");
                }
            };
        }

        Bind(host.Shell.Character.Gear.AskAboutItemCommand);
        Bind(host.Shell.Character.Gear.CopyRawCommand);
        Bind(host.Shell.Character.Gear.DeleteSlotCommand);
        Bind(host.Shell.Character.Gear.SaveFromClipboardCommand);
        Bind(host.Shell.Character.Gear.ClearAllCommand);
        Bind(host.Shell.Character.Gear.ConfirmClearAllCommand);
        Bind(host.Shell.Character.Gear.CancelClearAllCommand);
        Bind(host.Shell.Character.Gear.ToggleRawCommand);

        await host.ShutdownAsync();

        Assert.Equal(0, violations);
        Assert.True(dispatcher.ActionInvokeCount >= 3);
        string logText = File.ReadAllText(logger.LogFilePath);
        Assert.DoesNotContain("InvalidOperationException", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("UI resource disposal failed", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("UI dispatcher did not complete", logText, StringComparison.Ordinal);
        Assert.Contains("UI resources disposed", logText, StringComparison.Ordinal);
        Assert.True(host.IsShutdown);
    }

    [Fact]
    public async Task AppHost_shutdown_falls_back_to_llm_close_when_orchestrator_close_fails()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var memory = new AppTestMemoryService();
        var stt = new AppTestSpeechToText();
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new FailingCloseOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
            },
            CreateDependencies(logger, memory, stt, tts, llm, orchestrator, hotkeys));

        await host.StartAsync();
        await host.ShutdownAsync();

        Assert.True(host.IsShutdown);
        Assert.True(llm.CloseCalls >= 1);
        string logText = File.ReadAllText(logger.LogFilePath);
        Assert.Contains("LLM backend closed during shutdown fallback", logText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AppHost_hotkey_events_reach_orchestrator_in_strict_fifo_order()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var memory = new AppTestMemoryService();
        var stt = new AppTestSpeechToText();
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var pressStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGate = new ManualResetEventSlim(false);
        var actionProcessed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        orchestrator.OnPtt = evt =>
        {
            if (evt.Action == PttAction.Press)
            {
                pressStarted.TrySetResult();
                releaseGate.Wait(TimeSpan.FromSeconds(5));
            }

            return Task.CompletedTask;
        };
        orchestrator.AfterAction = _ => actionProcessed.TrySetResult();
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
            },
            CreateDependencies(logger, memory, stt, tts, llm, orchestrator, hotkeys));

        try
        {
            hotkeys.RaisePtt(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            await pressStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            hotkeys.RaisePtt(new PttEvent(PttMode.Vision, PttAction.Release, 2.0));
            hotkeys.RaiseAction(new ActionEvent(HotkeyActionKind.StopSpeaking, 3.0));
            releaseGate.Set();

            await actionProcessed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(
                ["ptt:Press:Vision", "ptt:Release:Vision", "action:StopSpeaking"],
                orchestrator.Sequence);
        }
        finally
        {
            releaseGate.Set();
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_wires_voice_preview_voice_catalog_and_window_state_store()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var memory = new AppTestMemoryService();
        var stt = new AppTestSpeechToText();
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var audioTest = new AppTestAudioTestService();
        var preview = new AppTestVoicePreviewService();
        var catalog = new AppTestVoiceCatalog
        {
            Voices = [new VoiceOption("af_heart", "af_heart (Heart, US Female)")],
        };
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            CreateDependencies(
                logger,
                memory,
                stt,
                tts,
                llm,
                orchestrator,
                hotkeys,
                audioTest: audioTest,
                voicePreview: preview,
                voiceCatalog: catalog));

        Assert.Same(preview, host.VoicePreviewService);
        Assert.Same(catalog, host.VoiceCatalog);
        Assert.Equal(
            Path.Combine(temp.Root, ".backseat-ui-state.json"),
            host.WindowStateStore.StatePath);

        await host.Shell.Settings.EnsureLoadedAsync();

        Assert.True(catalog.Calls >= 1);
        Assert.Contains(
            host.Shell.Settings.VoiceOptions,
            option => option.Id == "af_heart" && option.Label == "af_heart (Heart, US Female)");

        await host.ShutdownAsync();
    }

    [Fact]
    public async Task AppHost_defaults_audio_test_service_as_voice_preview_and_wires_kokoro_catalog()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            CreateDependencies(
                logger,
                new AppTestMemoryService(),
                new AppTestSpeechToText(),
                new AppTestTextToSpeech(),
                new AppTestLlmBackend(),
                new AppTestOrchestrator(),
                new AppTestHotkeyService()));

        Assert.IsType<Backseat.Windows.Audio.AudioTestService>(host.AudioTestService);
        Assert.Same(host.AudioTestService, host.VoicePreviewService);
        Assert.IsType<Backseat.Speech.Kokoro.KokoroVoiceCatalog>(host.VoiceCatalog);

        await host.ShutdownAsync();
    }

    [Fact]
    public async Task AppHost_default_orchestrator_imports_dropped_image_bytes_through_image_codec_importer()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            CreateDependencies(
                logger,
                new AppTestMemoryService(),
                new AppTestSpeechToText(),
                new AppTestTextToSpeech(),
                new AppTestLlmBackend(),
                orchestrator: null,
                new AppTestHotkeyService(),
                useDefaultOrchestrator: true));

        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl6ZQAAAABJRU5ErkJggg==");
        bool staged = await host.Orchestrator.StageImageBytesAsync(png, "image/png", "drop.png");

        Assert.True(staged);
        StagingState state = host.Orchestrator.GetStagingState();
        StagedItemInfo item = Assert.Single(state.Images);
        Assert.Equal("drop.png", item.Label);
        Assert.NotNull(item.Preview);

        await host.ShutdownAsync();
    }

    [Fact]
    public async Task AppHost_restores_persisted_active_profile_without_cli_override()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile(".backseat-ui-state.json", """{"version":1,"active_profile":"general"}""");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            CreateDependencies(
                logger,
                new AppTestMemoryService(),
                new AppTestSpeechToText(),
                new AppTestTextToSpeech(),
                new AppTestLlmBackend(),
                new AppTestOrchestrator(),
                new AppTestHotkeyService()));

        Assert.Equal("general", host.Config.ActiveProfileKey);
        Assert.Equal("general", host.Bus.Snapshot.ActiveProfile);

        await host.ShutdownAsync();
    }

    [Fact]
    public async Task AppHost_cli_profile_override_beats_persisted_active_profile()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile(".backseat-ui-state.json", """{"version":1,"active_profile":"general"}""");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
                Profile = "poe2",
            },
            CreateDependencies(
                logger,
                new AppTestMemoryService(),
                new AppTestSpeechToText(),
                new AppTestTextToSpeech(),
                new AppTestLlmBackend(),
                new AppTestOrchestrator(),
                new AppTestHotkeyService()));

        Assert.Equal("poe2", host.Config.ActiveProfileKey);
        Assert.Equal("poe2", host.Bus.Snapshot.ActiveProfile);

        await host.ShutdownAsync();
    }

    [Fact]
    public async Task AppHost_ignores_missing_persisted_profile_and_keeps_config_active_profile()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile(".backseat-ui-state.json", """{"version":1,"active_profile":"missing"}""");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            CreateDependencies(
                logger,
                new AppTestMemoryService(),
                new AppTestSpeechToText(),
                new AppTestTextToSpeech(),
                new AppTestLlmBackend(),
                new AppTestOrchestrator(),
                new AppTestHotkeyService()));

        Assert.Equal("poe2", host.Config.ActiveProfileKey);
        Assert.Equal("poe2", host.Bus.Snapshot.ActiveProfile);

        await host.ShutdownAsync();
    }

    [Fact]
    public void App_shutdown_timeout_exceeds_host_stage_budget()
    {
        Assert.True(App.HostShutdownTimeout > AppHost.TotalShutdownBudget);
        Assert.True(AppHost.TotalShutdownBudget < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public void AppHost_unknown_profile_fails_with_available_profiles_listed()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));

        ArgumentException error = Assert.Throws<ArgumentException>(() =>
            CompositionRoot.Create(
                new StartupOptions
                {
                    ConfigPath = configPath,
                    RepositoryRoot = temp.Root,
                    Profile = "missing",
                },
                new AppHostDependencies
                {
                    Logger = logger,
                    Dispatcher = new ImmediateUiDispatcher(),
                    DisableChimes = true,
                    DisableClientLog = true,
                }));

        Assert.Contains("missing", error.Message);
        Assert.Contains("poe2", error.Message);
        Assert.Contains("general", error.Message);
    }

    private static WarmupStepInfo Step(WarmupProgress progress, string id) =>
        Assert.Single(progress.Steps, step => step.Id == id);

    private sealed class CollectingProgress : IProgress<double>
    {
        public List<double> Values { get; } = [];

        public void Report(double value) => Values.Add(value);
    }

    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    private static AppHostDependencies CreateDependencies(
        RotatingFileLogger logger,
        AppTestMemoryService memory,
        AppTestSpeechToText stt,
        AppTestTextToSpeech tts,
        AppTestLlmBackend llm,
        IOrchestrator? orchestrator,
        AppTestHotkeyService hotkeys,
        Action<CancellationToken>? onPrepareCuda = null,
        IUiDispatcher? dispatcher = null,
        IAudioTestService? audioTest = null,
        IHotkeyDiagnosticsLauncher? hotkeyDiagnostics = null,
        IVoicePreviewService? voicePreview = null,
        IVoiceCatalog? voiceCatalog = null,
        bool useDefaultOrchestrator = false,
        IVoiceActivityDetector? voiceActivityDetector = null)
    {
        return new AppHostDependencies
        {
            AudioTestService = audioTest,
            VoiceActivityDetector = voiceActivityDetector,
            VoicePreviewService = voicePreview,
            VoiceCatalog = voiceCatalog,
            HotkeyDiagnostics = hotkeyDiagnostics,
            Logger = logger,
            Dispatcher = dispatcher ?? new ImmediateUiDispatcher(),
            MemoryService = memory,
            SpeechToText = stt,
            TextToSpeech = tts,
            LlmBackend = llm,
            Orchestrator = useDefaultOrchestrator ? null : orchestrator,
            Hotkeys = hotkeys,
            Recorder = new AppTestRecorder(),
            Player = new AppTestPlayer(),
            ScreenCapture = new AppTestScreenCapture(),
            Clipboard = new AppTestClipboard(),
            AudioDeviceService = new AppTestAudioDeviceService(),
            DisableChimes = true,
            DisableClientLog = true,
            PrepareCuda = ct =>
            {
                onPrepareCuda?.Invoke(ct);
                return Task.CompletedTask;
            },
        };
    }

    private sealed class SingleThreadUiDispatcher : IUiDispatcher, IDisposable
    {
        private readonly BlockingCollection<(Action Action, TaskCompletionSource Completion)> _queue = new();
        private readonly Thread _thread;
        private int _actionInvokeCount;

        public SingleThreadUiDispatcher()
        {
            _thread = new Thread(Pump)
            {
                IsBackground = true,
                Name = "Backseat F5 UI Dispatcher",
            };
            _thread.Start();
        }

        public int ActionInvokeCount => Volatile.Read(ref _actionInvokeCount);

        public bool CheckAccess() => ReferenceEquals(Thread.CurrentThread, _thread);

        public void BeginInvoke(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            if (CheckAccess())
            {
                action();
                return;
            }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add((action, completion));
        }

        public Task InvokeAsync(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            Interlocked.Increment(ref _actionInvokeCount);
            if (CheckAccess())
            {
                try
                {
                    action();
                    return Task.CompletedTask;
                }
                catch (Exception ex)
                {
                    return Task.FromException(ex);
                }
            }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add((action, completion));
            return completion.Task;
        }

        public Task InvokeAsync(Func<Task> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatch(() => _ = RunAsync(action, completion));
            return completion.Task;
        }

        public Task<T> InvokeAsync<T>(Func<T> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatch(() =>
            {
                try
                {
                    completion.SetResult(action());
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            });
            return completion.Task;
        }

        public Task<T> InvokeAsync<T>(Func<Task<T>> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatch(() => _ = RunAsync(action, completion));
            return completion.Task;
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(2));
            _queue.Dispose();
        }

        private void Pump()
        {
            foreach ((Action action, TaskCompletionSource completion) in _queue.GetConsumingEnumerable())
            {
                try
                {
                    action();
                    completion.TrySetResult();
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            }
        }

        private void Dispatch(Action action)
        {
            if (CheckAccess())
            {
                action();
                return;
            }

            _queue.Add((action, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)));
        }

        private static async Task RunAsync(Func<Task> action, TaskCompletionSource completion)
        {
            try
            {
                await action().ConfigureAwait(false);
                completion.TrySetResult();
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        }

        private static async Task RunAsync<T>(Func<Task<T>> action, TaskCompletionSource<T> completion)
        {
            try
            {
                completion.TrySetResult(await action().ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        }
    }

    private sealed class FailingCloseOrchestrator : IOrchestrator
    {
        public CopilotOrchestratorSnapshot Snapshot { get; } = new();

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

        public Task<GameProfile> SwitchProfileToAsync(string key) =>
            Task.FromResult(new GameProfile(key, key));

        public Task ResetSessionAsync() => Task.CompletedTask;

        public Task StopSpeakingAsync() => Task.CompletedTask;

        public Task CancelCurrentTurnAsync() => Task.CompletedTask;

        public Task ReloadProfilePromptAsync(string key, string content) => Task.CompletedTask;

        public void HandleBackendRecycle(string reason)
        {
        }

        public Task CloseAsync() =>
            Task.FromException(new InvalidOperationException("orchestrator close failed"));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
