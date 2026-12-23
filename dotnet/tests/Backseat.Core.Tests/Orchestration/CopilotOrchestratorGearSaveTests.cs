using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class CopilotOrchestratorGearSaveTests
{
    private static AppConfig GearCfg(TempDirectory temp)
    {
        var cfg = new AppConfig();
        cfg.Profiles["poe2"].GearFile = temp.Combine("poe2_gear.md");
        return cfg;
    }

    private static GearSlotInfo OccupiedHelm(string name = "Gale Crown")
    {
        return new GearSlotInfo
        {
            Slot = "Helm",
            Group = "equipment",
            Occupied = true,
            Name = name,
        };
    }

    [Fact]
    public async Task SaveGearFromTextAsync_memory_path_applies_gear_set_and_emits_gear_updated_without_clipboard()
    {
        var memory = new FakeMemory { GearSlotData = [OccupiedHelm()] };
        var sink = new FakeSink();
        var h = new OrchestratorHarness(memory: memory, eventSink: sink, clipboard: "WRONG CLIPBOARD TEXT");
        h.Clipboard.Error = new InvalidOperationException("clipboard must not be read by text save");
        try
        {
            GearSaveResult result = await h.Orch.SaveGearFromTextAsync(TestItems.Helmet);

            Assert.True(result.Saved);
            Assert.Equal("Helm", result.Slot);
            Assert.Equal("Gale Crown", result.ItemName);
            Assert.True(result.Replaced);
            Assert.Equal("", result.Error);
            Assert.Equal(0, h.Clipboard.ReadCalls);

            (string profileKey, OpsRequest request, MemoryOrigin origin) = Assert.Single(memory.Applies);
            Assert.Equal("poe2", profileKey);
            Assert.Equal(MemoryOrigin.Ui, origin);
            Assert.Equal("Gear diff save", request.Reason);
            Assert.Equal("gear.set", request.Ops[0]["op"]?.GetValue<string>());
            Assert.Equal(TestItems.Helmet, request.Ops[0]["item_text"]?.GetValue<string>());

            Assert.NotEmpty(sink.GearUpdates);
            (IReadOnlyList<GearSlotInfo> slots, string? _) = sink.GearUpdates[^1];
            Assert.Contains(slots, slot => slot.Slot == "Helm" && slot.Occupied);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task SaveGearFromTextAsync_locker_path_saves_item_without_memory_or_clipboard()
    {
        using var temp = new TempDirectory();
        AppConfig cfg = GearCfg(temp);
        string gearFile = cfg.Profiles["poe2"].GearFile;
        var sink = new FakeSink();
        var h = new OrchestratorHarness(
            cfg: cfg,
            eventSink: sink,
            clipboard: "WRONG CLIPBOARD TEXT",
            gearLocker: new GearLocker(gearFile));
        h.Clipboard.Error = new InvalidOperationException("clipboard must not be read by text save");
        try
        {
            GearSaveResult first = await h.Orch.SaveGearFromTextAsync(TestItems.Helmet);

            Assert.True(first.Saved);
            Assert.Equal("Helm", first.Slot);
            Assert.Equal("Gale Crown", first.ItemName);
            Assert.False(first.Replaced);
            Assert.Equal("", first.Error);
            Assert.Equal(0, h.Clipboard.ReadCalls);
            Assert.True(File.Exists(gearFile));
            string text = File.ReadAllText(gearFile);
            Assert.Contains("Gale Crown", text, StringComparison.Ordinal);
            Assert.Contains(TestItems.Helmet, text.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.Equal("Helm", sink.GearUpdates[^1].SavedSlot);
            Assert.Contains(sink.GearUpdates[^1].Slots, slot => slot.Occupied && slot.Name == "Gale Crown");

            GearSaveResult second = await h.Orch.SaveGearFromTextAsync(TestItems.Helmet);
            Assert.True(second.Saved);
            Assert.True(second.Replaced);
            Assert.Equal(0, h.Clipboard.ReadCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task SaveGearFromTextAsync_invalid_empty_and_memory_failure_results_do_not_read_clipboard()
    {
        var memory = new FakeMemory();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(memory: memory, eventSink: sink, clipboard: "WRONG");
        h.Clipboard.Error = new InvalidOperationException("clipboard must not be read");
        try
        {
            foreach (string? text in new string?[] { null, "", "   " })
            {
                GearSaveResult empty = await h.Orch.SaveGearFromTextAsync(text!);
                Assert.False(empty.Saved);
                Assert.Contains("Clipboard is empty", empty.Error, StringComparison.Ordinal);
                Assert.Equal("", empty.Slot);
                Assert.Equal("", empty.ItemName);
                Assert.False(empty.Replaced);
            }

            GearSaveResult invalid = await h.Orch.SaveGearFromTextAsync("not a Path of Exile 2 item");
            Assert.False(invalid.Saved);
            Assert.NotEmpty(invalid.Error);
            Assert.Equal("", invalid.ItemName);
            Assert.Equal(0, h.Clipboard.ReadCalls);
            Assert.Empty(memory.Applies);
            Assert.Empty(sink.GearUpdates);

            memory.ApplyError = new InvalidOperationException("memory unavailable");
            GearSaveResult failed = await h.Orch.SaveGearFromTextAsync(TestItems.Helmet);
            Assert.False(failed.Saved);
            Assert.Equal("memory unavailable", failed.Error);
            Assert.Equal(0, h.Clipboard.ReadCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task SaveGearFromTextAsync_rejects_closed_and_cancelled_requests_without_side_effects()
    {
        var memory = new FakeMemory { GearSlotData = [OccupiedHelm()] };
        var h = new OrchestratorHarness(memory: memory, clipboard: TestItems.Helmet);
        try
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(
                () => h.Orch.SaveGearFromTextAsync(TestItems.Helmet, cts.Token));
            Assert.Equal(0, h.Clipboard.ReadCalls);
            Assert.Empty(memory.Applies);

            await h.Orch.CloseAsync();
            GearSaveResult closed = await h.Orch.SaveGearFromTextAsync(TestItems.Helmet);
            Assert.False(closed.Saved);
            Assert.Equal("Orchestrator is closed.", closed.Error);
            Assert.Equal(0, h.Clipboard.ReadCalls);
            Assert.Empty(memory.Applies);

            GearSaveResult closedClipboard = await h.Orch.SaveGearFromClipboardAsync();
            Assert.False(closedClipboard.Saved);
            Assert.Equal("Orchestrator is closed.", closedClipboard.Error);
            Assert.Equal(0, h.Clipboard.ReadCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task SaveGearFromClipboardAsync_still_reads_clipboard_and_uses_gear_ui_save_reason()
    {
        var memory = new FakeMemory { GearSlotData = [OccupiedHelm()] };
        var h = new OrchestratorHarness(memory: memory, clipboard: TestItems.Helmet);
        try
        {
            GearSaveResult result = await h.Orch.SaveGearFromClipboardAsync();

            Assert.True(result.Saved);
            Assert.Equal("Helm", result.Slot);
            Assert.Equal("Gale Crown", result.ItemName);
            Assert.True(result.Replaced);
            Assert.Equal(1, h.Clipboard.ReadCalls);

            (string profileKey, OpsRequest request, MemoryOrigin origin) = Assert.Single(memory.Applies);
            Assert.Equal("poe2", profileKey);
            Assert.Equal(MemoryOrigin.Ui, origin);
            Assert.Equal("Gear UI save", request.Reason);
            Assert.Equal("gear.set", request.Ops[0]["op"]?.GetValue<string>());
            Assert.Equal(TestItems.Helmet, request.Ops[0]["item_text"]?.GetValue<string>());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }
}
