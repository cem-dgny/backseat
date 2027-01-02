using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using System.IO;
using Xunit;
namespace Backseat.App.Tests.Ui;
public sealed class CompanionProfileSelectorTests
{
    [Fact]
    public void Defaults_collapsed_and_tracks_connection_character_and_profile()
    {
        using var harness = new SelectorHarness();
        harness.Vm.ApplyProfile(
            "poe2",
            "Path of Exile 2",
            isPoe2: true,
            new MemoryView
            {
                Profile = "poe2",
                Character = new CharacterInfoView { Summary = "Level 30 stealth archer" },
            });
        Assert.False(harness.Vm.IsExpanded);
        Assert.False(harness.Vm.IsDetailsVisible);
        Assert.True(harness.Vm.ShowHeaderLabels);
        Assert.Equal("Path of Exile 2", harness.Vm.ProfileDisplayName);
        Assert.Equal("Level 30 stealth archer", harness.Vm.CharacterSummary);
        Assert.True(harness.Vm.ShowGameConnection);
        Assert.False(harness.Vm.IsGameConnected);
        Assert.Equal("Game not connected", harness.Vm.ConnectionStatusText);
        harness.Vm.ApplyClientLog(new ClientLogState
        {
            Connected = true,
            Character = "Herrocem",
            CharacterClass = "Sorceress",
            Level = 32,
        });
        Assert.True(harness.Vm.IsGameConnected);
        Assert.Equal("Game connected", harness.Vm.ConnectionStatusText);
        Assert.Equal("Sorceress \u00b7 Lv 32", harness.Vm.CharacterSummary);
        harness.Vm.ToggleExpandedCommand.Execute(null);
        Assert.True(harness.Vm.IsExpanded);
        Assert.True(harness.Vm.IsDetailsVisible);
        harness.Vm.ApplyProfile(
            "general",
            "General Gaming",
            isPoe2: false,
            new MemoryView
            {
                Profile = "general",
                SchemaKey = "generic",
                Character = new CharacterInfoView { Summary = "Level 30 stealth archer" },
            });
        Assert.False(harness.Vm.ShowGameConnection);
        Assert.False(harness.Vm.IsPoe2Profile);
        Assert.Equal("Strategy notes", harness.Vm.Guide.SectionTitle);
        Assert.Equal("Level 30 stealth archer", harness.Vm.CharacterSummary);
    }
    [Fact]
    public async Task Guide_state_shows_name_author_and_replace_chooser_activates_saved_guide()
    {
        using var harness = new SelectorHarness();
        harness.AddGuide(
            "g1",
            "Spark Comet Stormweaver",
            active: true,
            source: "profiles/poe2.md",
            content: "## Act 2\n- **Author:** animeprincess\n- **Spell**: Spark");
        harness.AddGuide("g2", "Leveling notes", active: false, source: "Leveling notes.md", content: "## Act 1\n- Note");
        await harness.LoadAsync();
        Assert.True(harness.Vm.Guide.HasGuide);
        Assert.Equal("Spark Comet Stormweaver", harness.Vm.Guide.GuideName);
        Assert.Equal("by animeprincess", harness.Vm.Guide.GuideByline);
        Assert.Equal("Build guide", harness.Vm.Guide.SectionTitle);
        Assert.Equal("Spark Comet Stormweaver", harness.Vm.Guide.AnswerSourceGuideName);
        harness.Vm.Guide.ToggleMenuCommand.Execute(null);
        Assert.True(harness.Vm.Guide.IsMenuOpen);
        harness.Vm.Guide.OpenReplaceCommand.Execute(null);
        Assert.False(harness.Vm.Guide.IsMenuOpen);
        Assert.True(harness.Vm.Guide.IsChooserOpen);
        Assert.Equal("Replace with a saved guide", harness.Vm.Guide.ChooserTitle);
        GuideChoiceViewModel choice = Assert.Single(harness.Vm.Guide.GuideChoices);
        Assert.Equal("Leveling notes", choice.Name);
        Assert.False(harness.Vm.Guide.ShowChooserEmpty);
        choice.SelectCommand.Execute(null);
        Assert.Single(harness.Guides.ActivateCalls);
        Assert.Equal("g2", harness.Guides.ActivateCalls[0]);
        Assert.False(harness.Vm.Guide.IsChooserOpen);
        Assert.Equal("Leveling notes", harness.Vm.Guide.GuideName);
    }
    [Fact]
    public async Task Remove_requires_confirmation_then_clears_guide_state()
    {
        using var harness = new SelectorHarness();
        harness.AddGuide(
            "g1",
            "Spark Comet Stormweaver",
            active: true,
            source: "profiles/poe2.md",
            content: "## Act 2\n- **Author:** animeprincess");
        await harness.LoadAsync();
        int sourceEvents = 0;
        harness.Vm.Guide.AnswerSourceChanged += () => sourceEvents++;
        harness.Vm.Guide.ToggleMenuCommand.Execute(null);
        harness.Vm.Guide.RemoveCommand.Execute(null);
        Assert.True(harness.GuidesVm.IsRemoveConfirming);
        Assert.True(harness.Vm.Guide.IsRemoveConfirming);
        Assert.Equal("Confirm removal", harness.Vm.Guide.RemoveLabel);
        Assert.Equal("Confirm removal of the build guide", harness.Vm.Guide.RemoveAutomationName);
        Assert.Empty(harness.Guides.DeleteCalls);
        harness.Vm.Guide.RemoveCommand.Execute(null);
        Assert.Single(harness.Guides.DeleteCalls);
        Assert.False(harness.Vm.Guide.HasGuide);
        Assert.False(harness.Vm.Guide.IsRemoveConfirming);
        Assert.False(harness.Vm.Guide.IsMenuOpen);
        Assert.True(harness.Vm.Guide.ShowEmpty);
        Assert.True(harness.Vm.Guide.ShowAttachLink);
        Assert.Equal(string.Empty, harness.Vm.Guide.GuideName);
        Assert.Equal(string.Empty, harness.Vm.Guide.GuideByline);
        Assert.Equal(string.Empty, harness.Vm.Guide.AnswerSourceGuideName);
        Assert.True(sourceEvents > 0);
    }
    [Fact]
    public async Task Attach_and_replace_import_open_panel_and_close_after_save_or_cancel()
    {
        using var harness = new SelectorHarness();
        await harness.LoadAsync();
        Assert.False(harness.Vm.Guide.HasGuide);
        Assert.True(harness.Vm.Guide.ShowEmpty);
        Assert.True(harness.Vm.Guide.ShowAttachLink);
        harness.Vm.ToggleExpandedCommand.Execute(null);
        harness.Vm.Guide.OpenAttachCommand.Execute(null);
        Assert.True(harness.Vm.Guide.IsChooserOpen);
        Assert.True(harness.Vm.Guide.ShowChooserEmpty);
        Assert.False(harness.Vm.Guide.ShowAttachLink);
        Assert.Equal("Attach a saved guide", harness.Vm.Guide.ChooserTitle);
        harness.Vm.Guide.ImportCommand.Execute(null);
        Assert.False(harness.Vm.Guide.IsChooserOpen);
        Assert.True(harness.GuidesVm.IsGuidePanelOpen);
        Assert.True(harness.GuidesVm.IsAddPanel);
        Assert.True(harness.Vm.Guide.IsImportOpen);
        harness.GuidesVm.GuidePanelName = "Spark Comet Stormweaver";
        harness.GuidesVm.GuidePanelNotes = "## Act 2\n- **Author:** animeprincess\n- **Spell**: Spark";
        await harness.GuidesVm.SubmitGuideAsync();
        Assert.False(harness.Vm.Guide.IsImportOpen);
        Assert.True(harness.Vm.Guide.HasGuide);
        Assert.Equal("Spark Comet Stormweaver", harness.Vm.Guide.GuideName);
        Assert.Equal("by animeprincess", harness.Vm.Guide.GuideByline);
        Assert.Single(harness.Guides.CreateCalls);
        harness.Vm.Guide.ToggleMenuCommand.Execute(null);
        harness.Vm.Guide.OpenReplaceCommand.Execute(null);
        harness.Vm.Guide.ImportCommand.Execute(null);
        Assert.True(harness.GuidesVm.IsGuidePanelOpen);
        Assert.True(harness.GuidesVm.IsReplacePanel);
        Assert.True(harness.Vm.Guide.IsImportOpen);
        harness.GuidesVm.CancelGuidePanelCommand.Execute(null);
        Assert.False(harness.Vm.Guide.IsImportOpen);
        Assert.False(harness.GuidesVm.IsGuidePanelOpen);
    }
    [Theory]
    [InlineData(@"C:\Users\player\Desktop\Spark Guide.md", "Spark Guide")]
    [InlineData("profiles/poe2.md", "poe2")]
    [InlineData("https://mobalytics.gg/poe2/builds/spark", "")]
    [InlineData("Spark Comet Stormweaver", "Spark Comet Stormweaver")]
    [InlineData("  ", "Saved guide")]
    public void Sanitize_label_hides_markdown_paths_and_urls(string raw, string expected)
    {
        string fallback = expected == "Saved guide" ? "Saved guide" : string.Empty;
        string sanitized = CompanionProfileGuideViewModel.SanitizeUserVisibleLabel(raw, fallback);
        Assert.Equal(expected, sanitized);
        Assert.DoesNotContain(".md", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http", sanitized, StringComparison.OrdinalIgnoreCase);
    }
    [Fact]
    public void Author_byline_parses_clean_markdown_and_rejects_urls_and_paths()
    {
        Assert.Equal("by animeprincess", CompanionProfileGuideViewModel.ParseAuthorByline("## Act 2\n- **Author:** animeprincess"));
        Assert.Equal("by NecroKing", CompanionProfileGuideViewModel.ParseAuthorByline("Author: NecroKing"));
        Assert.Equal(string.Empty, CompanionProfileGuideViewModel.ParseAuthorByline("## Act 1\n- **Author:** https://example.com/builder"));
        Assert.Equal(string.Empty, CompanionProfileGuideViewModel.ParseAuthorByline("Author: Spark Guide.md"));
        Assert.Equal(string.Empty, CompanionProfileGuideViewModel.ParseAuthorByline("## Act 1\n- **Spell**: Spark"));
    }

    [Fact]
    public void Consulted_stage_comes_from_guide_sections_not_live_context()
    {
        const string markdown = "## Act 2\n- Spark\n\n## Act 5\n- Firestorm\n\n## Endgame\n- Maps\n";

        Assert.Equal("Act 5", CompanionProfileSelectorViewModel.ResolveConsultedStage(
            markdown,
            "What changes in Act 5?",
            "Add Firestorm at level 41."));
        Assert.Equal("Endgame", CompanionProfileSelectorViewModel.ResolveConsultedStage(
            markdown,
            "What should I do in endgame?",
            "Follow the map plan."));
        Assert.Equal("Act 5", CompanionProfileSelectorViewModel.ResolveConsultedStage(
            markdown,
            "What changes later?",
            "In Act 5 you add Firestorm."));
        Assert.Equal(string.Empty, CompanionProfileSelectorViewModel.ResolveConsultedStage(
            markdown,
            "What changes in Act 4?",
            "Use a cold wand."));
        Assert.Equal(string.Empty, CompanionProfileSelectorViewModel.ResolveConsultedStage(
            markdown,
            "What changes at level 41?",
            "Add Firestorm."));
        Assert.Equal(string.Empty, CompanionProfileSelectorViewModel.ResolveConsultedStage(
            "Plain notes without stage headings",
            "What changes in Act 5?",
            "Add Firestorm."));
    }

    [Fact]
    public async Task Guide_list_failure_surfaces_error_and_keeps_attach_and_import_usable()
    {
        using var harness = new SelectorHarness();
        harness.Guides.ListHandler = _ => throw new IOException("index corrupt");
        await harness.LoadAsync();

        Assert.True(harness.Vm.Guide.IsLoaded);
        Assert.False(harness.GuidesVm.GuidesSupported);
        Assert.True(harness.Vm.Guide.HasLoadError);
        Assert.Equal("Could not load saved build guides: index corrupt", harness.Vm.Guide.ErrorText);
        Assert.True(harness.Vm.Guide.ShowEmpty);
        Assert.True(harness.Vm.Guide.ShowAttachLink);
        Assert.True(harness.Vm.Guide.CanImport);
        Assert.True(harness.Vm.Guide.RetryCommand.CanExecute(null));

        harness.Vm.ToggleExpandedCommand.Execute(null);
        harness.Vm.Guide.OpenAttachCommand.Execute(null);
        Assert.True(harness.Vm.Guide.IsChooserOpen);
        harness.Vm.Guide.ImportCommand.Execute(null);
        Assert.True(harness.Vm.Guide.IsImportOpen);
        Assert.True(harness.GuidesVm.IsAddPanel);
        Assert.False(harness.Vm.Guide.IsChooserOpen);
    }
    [Fact]
    public async Task Compact_rail_opens_profile_menu_and_escape_closes_each_selector_layer()
    {
        using var harness = new SelectorHarness();
        harness.AddGuide(
            "g1",
            "Spark Comet Stormweaver",
            active: true,
            source: "profiles/poe2.md",
            content: "## Act 2\n- **Author:** animeprincess");
        await harness.LoadAsync();
        harness.Vm.ApplyProfile("poe2", "Path of Exile 2", isPoe2: true, memory: null);
        int switchRequests = 0;
        harness.Vm.SwitchProfileRequested += () => switchRequests++;
        harness.Vm.ToggleExpandedCommand.Execute(null);
        Assert.True(harness.Vm.IsExpanded);
        harness.Vm.SetRailCompact(true);
        Assert.False(harness.Vm.IsExpanded);
        Assert.False(harness.Vm.IsDetailsVisible);
        Assert.False(harness.Vm.ShowHeaderLabels);
        harness.Vm.ToggleExpandedCommand.Execute(null);
        Assert.Equal(1, switchRequests);
        Assert.False(harness.Vm.IsExpanded);
        harness.Vm.SetRailCompact(false);
        harness.Vm.ToggleExpandedCommand.Execute(null);
        Assert.True(harness.Vm.IsExpanded);
        harness.Vm.SetProfileMenuOpen(true);
        Assert.Null(harness.Vm.HeaderToolTip);
        Assert.False(harness.Vm.IsHeaderToolTipEnabled);
        harness.Vm.SetProfileMenuOpen(false);
        Assert.Equal("Path of Exile 2", harness.Vm.HeaderToolTip);
        Assert.True(harness.Vm.IsHeaderToolTipEnabled);
        harness.Vm.Guide.ToggleMenuCommand.Execute(null);
        Assert.True(harness.Vm.Guide.IsMenuOpen);
        Assert.True(harness.Vm.HandleEscape());
        Assert.False(harness.Vm.Guide.IsMenuOpen);
        Assert.True(harness.Vm.IsExpanded);
        harness.Vm.Guide.ToggleMenuCommand.Execute(null);
        harness.Vm.Guide.OpenReplaceCommand.Execute(null);
        Assert.True(harness.Vm.Guide.IsChooserOpen);
        Assert.True(harness.Vm.HandleEscape());
        Assert.False(harness.Vm.Guide.IsChooserOpen);
        harness.Vm.Guide.ImportCommand.Execute(null);
        Assert.True(harness.Vm.Guide.IsImportOpen);
        Assert.True(harness.Vm.HandleEscape());
        Assert.False(harness.Vm.Guide.IsImportOpen);
        Assert.True(harness.Vm.IsExpanded);
        harness.Vm.Guide.ToggleMenuCommand.Execute(null);
        harness.Vm.Guide.RemoveCommand.Execute(null);
        Assert.True(harness.Vm.Guide.IsRemoveConfirming);
        Assert.True(harness.Vm.HandleEscape());
        Assert.False(harness.Vm.Guide.IsRemoveConfirming);
        Assert.False(harness.Vm.Guide.IsMenuOpen);
        Assert.True(harness.Vm.HandleEscape());
        Assert.False(harness.Vm.IsExpanded);
        Assert.False(harness.Vm.HandleEscape());
    }
    [Fact]
    public void Reveal_expands_and_raises_event()
    {
        using var harness = new SelectorHarness();
        harness.Vm.ApplyProfile("poe2", "Path of Exile 2", isPoe2: true, memory: null);
        int reveals = 0;
        harness.Vm.RevealRequested += () => reveals++;
        harness.Vm.Reveal();
        Assert.True(harness.Vm.IsExpanded);
        Assert.Equal(1, reveals);
    }
    private sealed class SelectorHarness : IDisposable
    {
        private readonly ImmediateUiDispatcher _dispatcher = new();
        public SelectorHarness()
        {
            Toasts = new ToastService(_dispatcher, timerFactory: (_, _) => new NoopTimer());
            Profiles.OnGet = key => Task.FromResult(new ProfileDocument
            {
                Key = key,
                DisplayName = key == "general" ? "General Gaming" : "Path of Exile 2",
                PromptFile = $"profiles/{key}.md",
                Content = Guides.Content,
            });
            GuidesVm = new GuidesViewModel(_dispatcher, Toasts, Profiles, Guides, () => []);
            GuidesVm.SetActiveProfile("poe2", "Path of Exile 2");
            Vm = new CompanionProfileSelectorViewModel(_dispatcher, GuidesVm);
        }
        public ToastService Toasts { get; }
        public FakeProfileDocumentService Profiles { get; } = new();
        public SelectorTestGuideService Guides { get; } = new();
        public GuidesViewModel GuidesVm { get; }
        public CompanionProfileSelectorViewModel Vm { get; }
        public void AddGuide(string id, string name, bool active, string source = "", string content = "")
        {
            Guides.Guides.Add(new GuideSummary
            {
                Id = id,
                Name = name,
                Source = source,
                IsActive = active,
                SizeBytes = content.Length,
            });
            if (active)
            {
                Guides.ActiveGuideId = id;
                Guides.Content = content;
            }
        }
        public async Task LoadAsync()
        {
            await GuidesVm.EnsureLoadedAsync();
            Vm.ApplyProfile("poe2", "Path of Exile 2", isPoe2: true, memory: null);
        }
        public void Dispose()
        {
            Vm.Dispose();
            Toasts.Dispose();
        }
    }
    private sealed class NoopTimer : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
internal sealed class SelectorTestGuideService : IGuideService
{
    public List<GuideSummary> Guides { get; } = [];
    public string? ActiveGuideId { get; set; }
    public string Content { get; set; } = string.Empty;
    public List<string> ActivateCalls { get; } = [];
    public List<string> DeleteCalls { get; } = [];
    public List<(string ProfileKey, GuideWritePayload Payload)> CreateCalls { get; } = [];
    public List<(string ProfileKey, string GuideId, GuideWritePayload Payload)> UpdateCalls { get; } = [];
    public IReadOnlyList<GuideSummary> List(string profileKey) =>
        ListHandler is not null
            ? ListHandler(profileKey)
            : Guides.Select(guide => guide with { IsActive = guide.Id == ActiveGuideId }).ToArray();

    public Func<string, IReadOnlyList<GuideSummary>>? ListHandler { get; set; }
    public Task<GuideMutation> CreateAsync(string profileKey, GuideWritePayload payload)
    {
        CreateCalls.Add((profileKey, payload));
        string id = $"guide-{Guides.Count + 1}";
        string name = string.IsNullOrWhiteSpace(payload.Name) ? "Spark Comet Stormweaver" : payload.Name.Trim();
        Guides.Add(new GuideSummary
        {
            Id = id,
            Name = name,
            Source = "Imported file",
            IsActive = true,
            SizeBytes = (payload.Content ?? string.Empty).Length,
        });
        ActiveGuideId = id;
        Content = payload.Content ?? string.Empty;
        return Task.FromResult(BuildMutation());
    }
    public Task<GuideMutation> UpdateAsync(string profileKey, string guideId, GuideWritePayload payload)
    {
        UpdateCalls.Add((profileKey, guideId, payload));
        int index = Guides.FindIndex(guide => guide.Id == guideId);
        string content = payload.Content ?? Content;
        if (index >= 0)
        {
            Guides[index] = Guides[index] with
            {
                Name = string.IsNullOrWhiteSpace(payload.Name) ? Guides[index].Name : payload.Name.Trim(),
                SizeBytes = content.Length,
            };
        }
        ActiveGuideId = guideId;
        Content = content;
        return Task.FromResult(BuildMutation());
    }
    public Task<GuideMutation> ActivateAsync(string profileKey, string guideId)
    {
        ActivateCalls.Add(guideId);
        ActiveGuideId = guideId;
        GuideSummary? guide = Guides.FirstOrDefault(item => item.Id == guideId);
        if (guide is not null)
        {
            Content = guide.Name == "Leveling notes"
                ? "## Act 1\n- **Author:** levelingpro\n- Note"
                : $"## Act 2\n- **Author:** animeprincess\n- **Guide**: {guide.Name}";
        }
        return Task.FromResult(BuildMutation());
    }
    public Task<GuideMutation> DeleteAsync(string profileKey, string guideId)
    {
        DeleteCalls.Add(guideId);
        Guides.RemoveAll(guide => guide.Id == guideId);
        if (string.Equals(ActiveGuideId, guideId, StringComparison.Ordinal))
        {
            ActiveGuideId = null;
            Content = string.Empty;
        }
        return Task.FromResult(BuildMutation() with { DeletedId = guideId });
    }
    private GuideMutation BuildMutation()
    {
        GuideSummary? active = Guides.FirstOrDefault(guide => guide.Id == ActiveGuideId);
        return new GuideMutation
        {
            Guides = List(string.Empty),
            ActiveGuideId = ActiveGuideId,
            Guide = active,
            Content = Content,
            PromptChanged = true,
        };
    }
}
