using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class BuildStageTrackingViewModelTests
{
    private const string GuideMarkdown = """
        ## Act 1
        - **Spell**: Fireball

        ## Act 2
        - **Gear**: Cap

        ## Act 3
        - **Maps**: Waystone
        """;

    private static readonly string[] StagePropertyNames =
    [
        nameof(CompanionViewModel.ActiveBuildStage),
        nameof(CompanionViewModel.HasActiveBuildStage),
        nameof(CompanionViewModel.ActiveStageBadgeText),
        nameof(CompanionViewModel.ActiveStageMatchReason),
        nameof(CompanionViewModel.HasActiveStageMatchReason),
        nameof(CompanionViewModel.ActiveStageHighlights),
        nameof(CompanionViewModel.HasActiveStageHighlights),
        nameof(CompanionViewModel.NextStageText),
        nameof(CompanionViewModel.HasNextStage),
        nameof(CompanionViewModel.ShowFallbackHighlights),
        nameof(CompanionViewModel.ShowNoBuildHighlights),
        nameof(CompanionViewModel.HasBuildHighlights),
    ];

    private static (CompanionViewModel Vm, FakeProfileDocumentService Profiles, FakeStageMatcher Matcher) CreateHarness(
        Func<string, Task<ProfileDocument>>? onGet = null,
        bool withMatcher = true)
    {
        var profiles = new FakeProfileDocumentService { OnGet = onGet };
        var matcher = new FakeStageMatcher();
        var vm = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            profiles,
            stageMatcher: withMatcher ? matcher : null);
        return (vm, profiles, matcher);
    }

    private static ProfileDocument Document(string key, string content) => new()
    {
        Key = key,
        DisplayName = key == "poe2" ? "Path of Exile 2" : "General Gaming",
        PromptFile = $"C:/repo/profiles/{key}.md",
        Content = content,
    };

    private static ClientLogState Live(int? areaLevel, bool connected = true, string zone = "Traitor's Passage") => new()
    {
        Connected = connected,
        Zone = zone,
        AreaLevel = areaLevel,
        Path = "C:/Games/Path of Exile 2/Client.txt",
    };

    private static ActiveBuildStageInfo Stage(
        string id = "act2",
        string title = "Act 2",
        string bucket = "act2",
        string reason = "Act 2 · Area 21",
        string[]? highlights = null,
        string next = "Act 3") => new()
    {
        StageId = id,
        StageTitle = title,
        Bucket = bucket,
        MatchReason = reason,
        Highlights = highlights ?? ["Essence Drain (lvl 6+): Swift Affliction, Chain", "Gear: Cap"],
        NextMilestone = next,
    };

    [Fact]
    public async Task Matched_stage_sets_badge_highlights_next_line_and_hides_fallback()
    {
        (CompanionViewModel vm, FakeProfileDocumentService profiles, FakeStageMatcher matcher) = CreateHarness(
            _ => Task.FromResult(Document("poe2", GuideMarkdown)));
        ActiveBuildStageInfo stage = Stage();
        matcher.OnMatch = (markdown, live) =>
            markdown is not null && live?.AreaLevel == 21 ? stage : null;

        vm.ApplySnapshot(LiveTestData.Ready() with { ClientLog = Live(21) });
        await vm.BuildNotesLoadTask;

        Assert.Equal(["poe2"], profiles.RequestedKeys);
        Assert.Same(stage, vm.ActiveBuildStage);
        Assert.True(vm.HasActiveBuildStage);
        Assert.Equal("Current · Act 2", vm.ActiveStageBadgeText);
        Assert.Equal("Act 2 · Area 21", vm.ActiveStageMatchReason);
        Assert.True(vm.HasActiveStageMatchReason);
        Assert.Equal(stage.Highlights, vm.ActiveStageHighlights);
        Assert.True(vm.HasActiveStageHighlights);
        Assert.Equal("Up next: Act 3", vm.NextStageText);
        Assert.True(vm.HasNextStage);
        Assert.True(vm.HasBuildHighlights);
        Assert.False(vm.ShowFallbackHighlights);
        Assert.False(vm.ShowNoBuildHighlights);
        Assert.NotNull(matcher.Requests[^1].Markdown);
        Assert.Equal(21, matcher.Requests[^1].Live?.AreaLevel);
    }

    [Fact]
    public async Task Unmatched_or_disconnected_state_restores_existing_fallback_highlights()
    {
        (CompanionViewModel vm, _, FakeStageMatcher matcher) = CreateHarness(
            _ => Task.FromResult(Document("poe2", GuideMarkdown)));
        matcher.OnMatch = (_, _) => null;

        vm.ApplySnapshot(LiveTestData.Ready() with { ClientLog = Live(21) });
        await vm.BuildNotesLoadTask;

        Assert.Null(vm.ActiveBuildStage);
        Assert.False(vm.HasActiveBuildStage);
        Assert.Equal(string.Empty, vm.ActiveStageBadgeText);
        Assert.Equal(string.Empty, vm.ActiveStageMatchReason);
        Assert.False(vm.HasActiveStageMatchReason);
        Assert.Empty(vm.ActiveStageHighlights);
        Assert.False(vm.HasActiveStageHighlights);
        Assert.Equal(string.Empty, vm.NextStageText);
        Assert.False(vm.HasNextStage);
        Assert.True(vm.HasBuildHighlights);
        Assert.True(vm.ShowFallbackHighlights);
        Assert.False(vm.ShowNoBuildHighlights);
        BuildHighlightViewModel fallback = Assert.Single(vm.BuildHighlights);
        Assert.Equal("Act 1", fallback.Heading);
        Assert.Equal(["Spell: Fireball"], fallback.Bullets);

        (CompanionViewModel noMatcher, _, _) = CreateHarness(
            _ => Task.FromResult(Document("poe2", GuideMarkdown)),
            withMatcher: false);
        noMatcher.ApplySnapshot(LiveTestData.Ready() with { ClientLog = Live(21) });
        await noMatcher.BuildNotesLoadTask;

        Assert.Null(noMatcher.ActiveBuildStage);
        Assert.True(noMatcher.ShowFallbackHighlights);
        Assert.Equal("Act 1", Assert.Single(noMatcher.BuildHighlights).Heading);
    }

    [Fact]
    public async Task Disconnected_client_log_never_matches_even_when_matcher_ignores_it()
    {
        (CompanionViewModel vm, _, FakeStageMatcher matcher) = CreateHarness(
            _ => Task.FromResult(Document("poe2", GuideMarkdown)));
        matcher.OnMatch = (markdown, live) =>
            markdown is not null && live is { Connected: true } ? Stage() : null;

        vm.ApplySnapshot(LiveTestData.Ready() with { ClientLog = Live(21, connected: false) });
        await vm.BuildNotesLoadTask;

        Assert.Null(vm.ActiveBuildStage);
        Assert.False(vm.HasActiveBuildStage);
        Assert.True(vm.ShowFallbackHighlights);
    }

    [Fact]
    public async Task UpdateClientLog_recomputes_stage_without_reloading_prompt_file()
    {
        (CompanionViewModel vm, FakeProfileDocumentService profiles, FakeStageMatcher matcher) = CreateHarness(
            _ => Task.FromResult(Document("poe2", GuideMarkdown)));
        matcher.OnMatch = (markdown, live) =>
        {
            if (markdown is null || live is not { Connected: true })
            {
                return null;
            }

            return live.AreaLevel switch
            {
                4 => Stage("act1", "Act 1", "act1", "Act 1 · Area 4", ["Spell: Fireball"], "Act 2"),
                21 => Stage(),
                _ => null,
            };
        };

        vm.ApplySnapshot(LiveTestData.Ready() with { ClientLog = Live(4, zone: "Clearfell") });
        await vm.BuildNotesLoadTask;

        Assert.Single(profiles.RequestedKeys);
        Assert.Equal("Act 1", vm.ActiveBuildStage?.StageTitle);
        Assert.Equal("Current · Act 1", vm.ActiveStageBadgeText);
        Assert.Equal("Up next: Act 2", vm.NextStageText);

        vm.UpdateClientLog(Live(21));

        Assert.Single(profiles.RequestedKeys);
        Assert.Equal("Act 2", vm.ActiveBuildStage?.StageTitle);
        Assert.Equal("Current · Act 2", vm.ActiveStageBadgeText);
        Assert.Equal("Act 2 · Area 21", vm.ActiveStageMatchReason);
        Assert.Equal("Up next: Act 3", vm.NextStageText);
        Assert.Equal(21, vm.AreaLevel);
        Assert.Equal("Traitor's Passage", vm.Zone);
        Assert.Equal(21, matcher.Requests[^1].Live?.AreaLevel);
        Assert.NotNull(matcher.Requests[^1].Markdown);
    }

    [Fact]
    public async Task Profile_switch_clears_previous_stage_while_loading_then_applies_new_match()
    {
        var generalGate = new TaskCompletionSource<ProfileDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        const string poeMarkdown = "## Act 1\n- **Spell**: Fireball";
        const string generalMarkdown = "## Act 2\n- **Gear**: Cap";

        (CompanionViewModel vm, _, FakeStageMatcher matcher) = CreateHarness(key =>
            key == "poe2"
                ? Task.FromResult(Document("poe2", poeMarkdown))
                : generalGate.Task);
        matcher.OnMatch = (markdown, live) =>
        {
            if (markdown is null || live is not { Connected: true })
            {
                return null;
            }

            if (markdown.Contains("## Act 2", StringComparison.Ordinal))
            {
                return Stage();
            }

            if (markdown.Contains("## Act 1", StringComparison.Ordinal))
            {
                return Stage("act1", "Act 1", "act1", "Act 1 · Area 4", ["Spell: Fireball"], "Act 2");
            }

            return null;
        };

        UiSnapshot poeSnapshot = LiveTestData.Ready() with
        {
            Profiles =
            [
                new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2", PromptFile = "C:/repo/profiles/poe2.md" },
                new ProfileSummary { Key = "general", DisplayName = "General Gaming", PromptFile = "C:/repo/profiles/general.md" },
            ],
            ClientLog = Live(21),
        };
        vm.ApplySnapshot(poeSnapshot);
        await vm.BuildNotesLoadTask;
        Assert.Equal("Act 1", vm.ActiveBuildStage?.StageTitle);

        vm.ApplySnapshot(poeSnapshot with { ActiveProfile = "general" });

        Assert.True(vm.IsBuildLoading);
        Assert.Null(vm.ActiveBuildStage);
        Assert.False(vm.HasActiveBuildStage);
        Assert.Equal(string.Empty, vm.ActiveStageBadgeText);
        Assert.Empty(vm.ActiveStageHighlights);
        Assert.Equal(string.Empty, vm.NextStageText);
        Assert.False(vm.ShowFallbackHighlights);

        generalGate.SetResult(Document("general", generalMarkdown));
        await vm.BuildNotesLoadTask;

        Assert.False(vm.IsBuildLoading);
        Assert.Equal("Act 2", vm.ActiveBuildStage?.StageTitle);
        Assert.Equal("Current · Act 2", vm.ActiveStageBadgeText);
        Assert.Equal("Up next: Act 3", vm.NextStageText);
        Assert.False(vm.ShowFallbackHighlights);
    }

    [Fact]
    public async Task Duplicate_matcher_results_do_not_thrash_stage_property_notifications()
    {
        (CompanionViewModel vm, _, FakeStageMatcher matcher) = CreateHarness(
            _ => Task.FromResult(Document("poe2", GuideMarkdown)));
        matcher.OnMatch = (markdown, live) =>
            markdown is not null && live?.AreaLevel == 21 ? Stage() : null;

        vm.ApplySnapshot(LiveTestData.Ready() with { ClientLog = Live(21) });
        await vm.BuildNotesLoadTask;

        var changes = new List<string>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                changes.Add(args.PropertyName);
            }
        };

        matcher.OnMatch = (markdown, live) =>
            markdown is not null && live?.AreaLevel == 21 ? Stage() : null;
        vm.UpdateClientLog(Live(21));

        Assert.DoesNotContain(changes, name => StagePropertyNames.Contains(name));
        Assert.Equal("Current · Act 2", vm.ActiveStageBadgeText);
    }

    [Fact]
    public async Task Empty_next_milestone_and_highlights_hide_optional_lines()
    {
        (CompanionViewModel vm, _, FakeStageMatcher matcher) = CreateHarness(
            _ => Task.FromResult(Document("poe2", GuideMarkdown)));
        matcher.OnMatch = (markdown, _) =>
            markdown is null ? null : Stage(highlights: [], next: string.Empty);

        vm.ApplySnapshot(LiveTestData.Ready() with { ClientLog = Live(21) });
        await vm.BuildNotesLoadTask;

        Assert.True(vm.HasActiveBuildStage);
        Assert.Equal("Current · Act 2", vm.ActiveStageBadgeText);
        Assert.Empty(vm.ActiveStageHighlights);
        Assert.False(vm.HasActiveStageHighlights);
        Assert.Equal(string.Empty, vm.NextStageText);
        Assert.False(vm.HasNextStage);
        Assert.False(vm.ShowFallbackHighlights);
    }

    private sealed class FakeStageMatcher : IBuildStageMatcher
    {
        public Func<string?, ClientLogState?, ActiveBuildStageInfo?>? OnMatch { get; set; }

        public List<(string? Markdown, ClientLogState? Live)> Requests { get; } = [];

        public ActiveBuildStageInfo? Match(string? markdown, ClientLogState? live)
        {
            Requests.Add((markdown, live));
            return OnMatch?.Invoke(markdown, live);
        }
    }
}
