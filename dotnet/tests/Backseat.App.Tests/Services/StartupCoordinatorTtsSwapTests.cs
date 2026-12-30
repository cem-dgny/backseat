using Backseat.App.Services;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class StartupCoordinatorTtsSwapTests
{
    [Fact]
    public async Task Tts_startup_step_preserves_newer_engine_selection()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Kokoro;
        var bus = CreateBus(config);
        var tts = new AppTestTextToSpeech
        {
            OnWarmup = () => bus.PatchEngine(engine => engine with
            {
                TtsEngine = TtsEngineCatalog.Supertonic,
                TtsVoice = "F2",
                TtsDevice = "cpu",
                TtsReady = false,
            }),
        };
        StartupCoordinator coordinator = CreateCoordinator(config, bus, tts, new AppTestLlmBackend());

        await coordinator.RunAsync();

        EngineStatus engine = bus.GetSnapshot().Engine;
        Assert.Equal(TtsEngineCatalog.Supertonic, engine.TtsEngine);
        Assert.Equal("F2", engine.TtsVoice);
        Assert.Equal("cpu", engine.TtsDevice);
        Assert.False(engine.TtsReady);
        Assert.True(engine.LlmReady);
        Assert.True(engine.SttReady);
    }

    [Fact]
    public async Task Tts_startup_step_preserves_newer_warmup_error_and_does_not_mark_ready()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Kokoro;
        var bus = CreateBus(config);
        var tts = new AppTestTextToSpeech
        {
            OnWarmup = () => bus.PatchEngine(engine => engine with
            {
                TtsReady = false,
                TtsWarmupError = "newer warmup failure",
            }),
        };
        StartupCoordinator coordinator = CreateCoordinator(config, bus, tts, new AppTestLlmBackend());

        await coordinator.RunAsync();

        EngineStatus engine = bus.GetSnapshot().Engine;
        Assert.Equal(TtsEngineCatalog.Kokoro, engine.TtsEngine);
        Assert.False(engine.TtsReady);
        Assert.Equal("newer warmup failure", engine.TtsWarmupError);
        Assert.True(engine.LlmReady);
    }

    [Fact]
    public async Task Llm_startup_step_preserves_concurrent_tts_hot_swap_and_warmup_error()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Kokoro;
        var bus = CreateBus(config);
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend
        {
            OnStart = _ => bus.PatchEngine(engine => engine with
            {
                TtsEngine = TtsEngineCatalog.Supertonic,
                TtsVoice = "F3",
                TtsDevice = "cpu",
                TtsReady = false,
                TtsWarmupError = "hot swap failed",
            }),
        };
        StartupCoordinator coordinator = CreateCoordinator(config, bus, tts, llm);

        await coordinator.RunAsync();

        EngineStatus engine = bus.GetSnapshot().Engine;
        Assert.True(engine.LlmReady);
        Assert.Equal(TtsEngineCatalog.Supertonic, engine.TtsEngine);
        Assert.Equal("F3", engine.TtsVoice);
        Assert.Equal("cpu", engine.TtsDevice);
        Assert.False(engine.TtsReady);
        Assert.Equal("hot swap failed", engine.TtsWarmupError);
    }

    private static UiEventBus CreateBus(AppConfig config) =>
        new(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));

    private static StartupCoordinator CreateCoordinator(
        AppConfig config,
        UiEventBus bus,
        ITextToSpeech tts,
        ILlmBackend llm) =>
        new(
            config,
            bus,
            new AppTestOrchestrator(),
            new AppTestSpeechToText(),
            tts,
            llm,
            new AppTestHotkeyService(),
            NullLogger.Instance);
}
