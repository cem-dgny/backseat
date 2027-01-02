using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class StagingEvictionUiTests
{
    private const string Notice = "10-item limit reached; dropped oldest item (Item 1).";

    [Fact]
    public void StagingViewModel_shows_notice_and_clears_on_remove_clear_drain_and_expiry()
    {
        double now = 10;
        var staging = new StagingViewModel(() => now);
        StagingState AtCap(string notice = Notice, double ttlRemainingS = 60) => new()
        {
            TtlSeconds = 90,
            MaxStagedClips = 10,
            EvictionNotice = notice,
            Clips = Enumerable.Range(1, 10)
                .Select(index => new StagedItemInfo
                {
                    Id = $"clip-{index}",
                    Kind = "clipboard",
                    Label = $"Item {index}",
                    TtlRemainingS = ttlRemainingS,
                })
                .ToArray(),
        };

        staging.ApplyStaging(AtCap());
        Assert.True(staging.HasEvictionNotice);
        Assert.Equal(Notice, staging.EvictionNotice);

        Assert.True(staging.RemoveLocal("clip-1"));
        Assert.False(staging.HasEvictionNotice);
        Assert.Equal("", staging.EvictionNotice);

        staging.ApplyStaging(AtCap());
        Assert.Equal(Notice, staging.EvictionNotice);
        staging.ApplyStaging(new StagingState { TtlSeconds = 90, MaxStagedClips = 10 });
        Assert.False(staging.HasEvictionNotice);
        Assert.Equal("", staging.EvictionNotice);

        staging.ApplyStaging(AtCap());
        staging.ClearLocal();
        Assert.False(staging.HasEvictionNotice);
        Assert.Equal("", staging.EvictionNotice);

        now = 20;
        staging.ApplyStaging(AtCap(ttlRemainingS: 5));
        Assert.Equal(Notice, staging.EvictionNotice);
        now = 26;
        staging.Tick();
        Assert.Empty(staging.Items);
        Assert.False(staging.HasEvictionNotice);
        Assert.Equal("", staging.EvictionNotice);
    }

    [Fact]
    public void LiveViewModel_applies_and_clears_eviction_notice_on_clear_and_drain()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        StagingState evicted = new()
        {
            TtlSeconds = 90,
            MaxStagedClips = 10,
            EvictionNotice = Notice,
            Clips = Enumerable.Range(1, 10)
                .Select(index => new StagedItemInfo
                {
                    Id = $"clip-{index}",
                    Kind = "clipboard",
                    Label = $"Item {index}",
                    TtlRemainingS = 60,
                })
                .ToArray(),
        };

        vm.ApplyStaging(evicted);
        Assert.Equal(Notice, vm.Staging.EvictionNotice);
        Assert.True(vm.Staging.HasEvictionNotice);

        vm.ApplyStaging(evicted with { Clips = [], EvictionNotice = "" });
        Assert.Empty(vm.Staging.Items);
        Assert.False(vm.Staging.HasEvictionNotice);
        Assert.Equal("", vm.Staging.EvictionNotice);

        vm.ApplySnapshot(LiveTestData.Ready() with { Staging = evicted });
        Assert.Equal(Notice, vm.Staging.EvictionNotice);
        vm.ClearStaging();
        Assert.Empty(vm.Staging.Items);
        Assert.False(vm.Staging.HasEvictionNotice);
        Assert.Equal("", vm.Staging.EvictionNotice);
    }
}
