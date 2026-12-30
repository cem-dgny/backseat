using System.IO;
using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class SoulMemoryViewModelTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Overview_shows_soul_subtitle_and_memory_file_counts()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;

        Assert.True(vm.IsOverview);
        Assert.False(vm.IsSoulOpen);
        Assert.False(vm.IsMemoryOpen);
        Assert.Equal("Coach personality and guardrails", vm.SoulSubtitle);
        Assert.Equal("No saved notes yet", vm.MemoryFileCountText);

        vm.ApplyMemoryView(MemoryWith(
            files:
            [
                File("MEMORY.md", "index", "MEMORY.md", lines: 2),
                File("boss-notes.md", "topic", "boss-notes", lines: 4),
                File("crafting-goals.md", "topic", "crafting-goals", lines: 6),
            ],
            facts: [Fact("2026-12-19", "Prefers short callouts."), Fact("2026-12-18", "New to PoE2.")]));
        Assert.Equal("3 saved notes", vm.MemoryFileCountText);

        vm.ApplyMemoryView(MemoryWith(files: [], facts: [Fact("2026-12-19", "Legacy fact")]));
        Assert.Equal("1 saved note", vm.MemoryFileCountText);

        vm.ApplyMemoryView(MemoryWith(
            files: [File("MEMORY.md", "index", "MEMORY.md", lines: 0)],
            facts: []));
        Assert.Equal("1 saved note", vm.MemoryFileCountText);

        vm.ApplyMemoryView(MemoryWith(files: [], facts: []));
        Assert.Equal("No saved notes yet", vm.MemoryFileCountText);
        AuditFile audited = Assert.Single(vm.Files.Select(file => new AuditFile(file.RelativePath, file.Kind)));
        Assert.Equal("MEMORY.md", audited.Path);
        Assert.Equal("index", audited.Kind);
        Assert.NotNull(vm.SelectedFile);
        Assert.Equal("MEMORY.md", vm.SelectedFile!.RelativePath);
        Assert.Equal("Key Facts", vm.SelectedFile!.RowLabel);
        Assert.Equal("Key Facts (0 notes)", vm.SelectedFile!.PickerLabel);
    }

    [Fact]
    public void Soul_editor_saves_validates_and_confirms_reset_inline()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        string template = SoulStore.LoadDefaultTemplate();

        Assert.Equal("Saved", vm.SoulStatusText);
        Assert.False(vm.IsSoulDirty);
        Assert.Equal(template, vm.SoulDraftText);

        vm.OpenSoulCommand.Execute(null);
        Assert.True(vm.IsSoulOpen);
        Assert.False(vm.IsOverview);

        vm.SoulDraftText = "# Custom Soul\n\nBe calm.\n";
        Assert.True(vm.IsSoulDirty);
        Assert.Equal("Unsaved changes", vm.SoulStatusText);
        vm.SaveSoulCommand.Execute(null);
        Assert.False(vm.HasSoulError);
        Assert.False(vm.IsSoulDirty);
        Assert.Equal("Saved", vm.SoulStatusText);
        Assert.Equal("# Custom Soul\n\nBe calm.\n", harness.SoulStore!.Read().Content);

        string draftWithEmDash = "Never use \u2014 ever";
        vm.SoulDraftText = draftWithEmDash;
        vm.SaveSoulCommand.Execute(null);
        Assert.True(vm.HasSoulError);
        Assert.Contains("em dashes", vm.SoulError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(draftWithEmDash, vm.SoulDraftText);
        Assert.Equal("# Custom Soul\n\nBe calm.\n", harness.SoulStore!.Read().Content);

        vm.RequestResetSoulCommand.Execute(null);
        Assert.True(vm.IsConfirmingResetSoul);
        vm.CancelResetSoulCommand.Execute(null);
        Assert.False(vm.IsConfirmingResetSoul);
        Assert.Equal("# Custom Soul\n\nBe calm.\n", harness.SoulStore!.Read().Content);

        vm.RequestResetSoulCommand.Execute(null);
        Assert.True(vm.IsConfirmingResetSoul);
        vm.ConfirmResetSoulCommand.Execute(null);
        Assert.False(vm.IsConfirmingResetSoul);
        Assert.Equal(template, harness.SoulStore.Read().Content);
        Assert.Equal(template, vm.SoulDraftText);
        Assert.False(vm.IsSoulDirty);
        Assert.False(vm.HasSoulError);
    }

    [Fact]
    public void Structured_soul_chips_custom_instructions_and_raw_toggle_roundtrip_losslessly()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        string template = SoulStore.LoadDefaultTemplate();

        vm.OpenSoulCommand.Execute(null);
        Assert.False(vm.IsEditingRawSoul);
        Assert.True(vm.IsVisualSoulEditorVisible);
        Assert.Equal("Edit raw text", vm.RawSoulToggleLabel);
        Assert.Equal(SoulTone.CalmDirect, vm.SelectedSoulTone);
        Assert.Equal(SoulReplyLength.ShortVoice, vm.SelectedSoulReplyLength);
        Assert.Equal(SoulSpoilerGuard.LightHints, vm.SelectedSoulSpoilerGuard);
        Assert.Equal("Calm & direct \u00B7 Light hints \u00B7 Global", vm.SoulStyleSummaryText);
        Assert.Equal(4, vm.SoulFocusOptions.Count);
        Assert.False(vm.IsSoulToneCustom);
        Assert.False(vm.IsSoulReplyLengthCustom);
        Assert.False(vm.IsSoulSpoilerGuardCustom);
        Assert.DoesNotContain("SOUL.md", vm.SoulStyleSummaryText, StringComparison.OrdinalIgnoreCase);

        vm.SelectSoulToneCommand.Execute(SoulTone.HypeFriendly);
        Assert.Equal(SoulTone.HypeFriendly, vm.SelectedSoulTone);
        Assert.True(vm.IsSoulToneHypeFriendly);
        Assert.True(vm.IsSoulDirty);
        Assert.Equal("Unsaved changes", vm.SoulStyleSummaryText);
        Assert.Contains("- Tone: Hype & friendly", vm.SoulDraftText, StringComparison.Ordinal);

        vm.SelectSoulReplyLengthCommand.Execute(SoulReplyLength.Balanced);
        vm.SelectSoulSpoilerGuardCommand.Execute(SoulSpoilerGuard.NoSpoilers);
        vm.SoulFocusOptions.Single(o => o.Label == "Builds & Gear").ToggleCommand.Execute(null);
        vm.SoulFocusOptions.Single(o => o.Label == "Boss Mechanics").ToggleCommand.Execute(null);
        vm.SoulCustomInstructions = "Always remind me to cap chaos resistance. ";

        Assert.Equal("Always remind me to cap chaos resistance. ", vm.SoulCustomInstructions);
        Assert.True(vm.HasSoulCustomInstructions);
        Assert.Contains("## Never", vm.SoulDraftText, StringComparison.Ordinal);
        Assert.Contains("- Reply length: Balanced", vm.SoulDraftText, StringComparison.Ordinal);
        Assert.Contains("- Spoiler guard: No spoilers", vm.SoulDraftText, StringComparison.Ordinal);
        Assert.Contains("- Coaching focus: Builds & Gear, Boss Mechanics", vm.SoulDraftText, StringComparison.Ordinal);
        Assert.Contains("## Custom Instructions\nAlways remind me to cap chaos resistance.", vm.SoulDraftText, StringComparison.Ordinal);

        vm.SaveSoulCommand.Execute(null);
        Assert.False(vm.IsSoulDirty);
        Assert.False(vm.HasSoulError);
        Assert.Equal("Always remind me to cap chaos resistance.", vm.SoulCustomInstructions);
        Assert.Equal(
            "Hype & friendly \u00B7 Balanced \u00B7 No spoilers \u00B7 Builds & Gear, Boss Mechanics",
            vm.SoulStyleSummaryText);

        // Switching to raw editor and editing unrecognized wording surfaces Custom hint only for that dimension.
        vm.ToggleRawSoulEditorCommand.Execute(null);
        Assert.True(vm.IsEditingRawSoul);
        Assert.Equal("Back to visual editor", vm.RawSoulToggleLabel);
        vm.SoulDraftText = vm.SoulDraftText.Replace("- Tone: Hype & friendly", "- Tone: Poetic bard", StringComparison.Ordinal);
        vm.ToggleRawSoulEditorCommand.Execute(null);
        Assert.False(vm.IsEditingRawSoul);
        Assert.Equal(SoulTone.Custom, vm.SelectedSoulTone);
        Assert.True(vm.IsSoulToneCustom);
        Assert.Equal(SoulReplyLength.Balanced, vm.SelectedSoulReplyLength);
        Assert.False(vm.IsSoulReplyLengthCustom);

        // Reset restores default template and visual state.
        vm.RequestResetSoulCommand.Execute(null);
        vm.ConfirmResetSoulCommand.Execute(null);
        Assert.Equal(template, vm.SoulDraftText);
        Assert.Equal(SoulTone.CalmDirect, vm.SelectedSoulTone);
        Assert.Equal(SoulReplyLength.ShortVoice, vm.SelectedSoulReplyLength);
        Assert.Equal(SoulSpoilerGuard.LightHints, vm.SelectedSoulSpoilerGuard);
        Assert.All(vm.SoulFocusOptions, o => Assert.False(o.IsSelected));
        Assert.Equal(string.Empty, vm.SoulCustomInstructions);
        Assert.Equal("Calm & direct \u00B7 Light hints \u00B7 Global", vm.SoulStyleSummaryText);
    }

    [Fact]
    public void Soul_without_store_is_read_only_for_backseat()
    {
        using var harness = new SoulMemoryHarness(withSoulStore: false);
        SoulMemoryViewModel vm = harness.Vm;

        Assert.Equal("Read-only for Backseat", vm.SoulStatusText);
        Assert.False(vm.SaveSoulCommand.CanExecute(null));
        vm.OpenSoulCommand.Execute(null);
        vm.SoulDraftText = "Changed";
        Assert.Equal("Read-only for Backseat", vm.SoulStatusText);
        vm.SaveSoulCommand.Execute(null);
        Assert.True(vm.HasSoulError);
        Assert.Equal("Changed", vm.SoulDraftText);
    }

    [Fact]
    public void Memory_facts_add_forget_counter_and_personalize_trigger()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        vm.ApplyMemoryView(MemoryWith(
            files: [File("MEMORY.md", "index", "MEMORY.md", lines: 1)],
            facts: [Fact("2026-12-18", "New to PoE2")]));

        vm.OpenMemoryCommand.Execute(null);
        Assert.True(vm.IsMemoryOpen);
        Assert.NotNull(vm.SelectedFile);
        Assert.Equal("MEMORY.md", vm.SelectedFile!.RelativePath);
        Assert.True(vm.IsMemoryIndexSelected);

        MemoryFactItemViewModel existing = Assert.Single(vm.Facts);
        Assert.Equal("2026-12-18", existing.Date);
        Assert.Equal("New to PoE2", existing.Text);
        Assert.Equal("1 of 40 key facts", vm.MemoryCounterText);

        Assert.True(vm.StartInterviewCommand.CanExecute(null));
        vm.StartInterviewCommand.Execute(null);
        Assert.Equal(1, harness.InterviewCalls);

        vm.NewFactText = "Bad \u2014 fact";
        vm.AddFactCommand.Execute(null);
        Assert.True(vm.HasMemoryError);
        Assert.Contains("em dashes", vm.MemoryError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Bad \u2014 fact", vm.NewFactText);
        Assert.Empty(harness.Memory.AddFactCalls);

        vm.NewFactText = "  Prefers   spoiler-free hints  ";
        vm.AddFactCommand.Execute(null);
        (string Profile, string Fact, string? Date, MemoryOrigin Origin) add =
            Assert.Single(harness.Memory.AddFactCalls);
        Assert.Equal("poe2", add.Profile);
        Assert.Equal("Prefers spoiler-free hints", add.Fact);
        Assert.Equal("2026-12-19", add.Date);
        Assert.Equal(MemoryOrigin.Ui, add.Origin);
        Assert.Equal(string.Empty, vm.NewFactText);
        Assert.False(vm.HasMemoryError);
        Assert.Equal(2, vm.Facts.Count);
        Assert.Equal("Prefers spoiler-free hints", vm.Facts[0].Text);
        Assert.Equal("2026-12-19", vm.Facts[0].Date);
        Assert.Equal("2 of 40 key facts", vm.MemoryCounterText);
        Assert.Equal("1 saved note", vm.MemoryFileCountText);

        vm.NewFactText = "prefers SPOILER-FREE HINTS";
        vm.AddFactCommand.Execute(null);
        Assert.Equal(2, harness.Memory.AddFactCalls.Count);
        Assert.Equal(2, vm.Facts.Count);

        vm.Facts[0].BeginEditCommand.Execute(null);
        Assert.True(vm.Facts[0].IsEditing);
        vm.Facts[0].EditDraftText = "  Prefers   calm hints  ";
        vm.Facts[0].SaveEditCommand.Execute(null);
        Assert.False(vm.Facts[0].IsEditing);
        Assert.Equal("Prefers calm hints", vm.Facts[0].Text);
        (string Profile, string Match, string Fact, string? Date, MemoryOrigin Origin) replaced =
            Assert.Single(harness.Memory.ReplaceFactCalls);
        Assert.Equal("Prefers spoiler-free hints", replaced.Match);
        Assert.Equal("Prefers calm hints", replaced.Fact);

        vm.Facts[0].ForgetCommand.Execute(null);
        (string Profile, string Match, MemoryOrigin Origin) forget =
            Assert.Single(harness.Memory.ForgetFactCalls);
        Assert.Equal("poe2", forget.Profile);
        Assert.Equal("Prefers calm hints", forget.Match);
        Assert.Equal(MemoryOrigin.Ui, forget.Origin);
        Assert.Single(vm.Facts);
        Assert.Equal("New to PoE2", vm.Facts[0].Text);
        Assert.Equal("1 of 40 key facts", vm.MemoryCounterText);

        harness.Memory.MemoryActionError = new MemoryOpError("io_error", "disk full");
        vm.NewFactText = "Keep this draft";
        vm.AddFactCommand.Execute(null);
        Assert.True(vm.HasMemoryError);
        Assert.Equal("disk full", vm.MemoryError);
        Assert.Equal("Keep this draft", vm.NewFactText);
        Assert.Single(vm.Facts);
    }

    [Fact]
    public void Memory_facts_first_add_creates_index_file_count()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        vm.ApplyMemoryView(MemoryWith(files: [], facts: []));
        Assert.Equal("No saved notes yet", vm.MemoryFileCountText);

        vm.OpenMemoryCommand.Execute(null);
        vm.NewFactText = "First durable fact";
        vm.AddFactCommand.Execute(null);

        Assert.Equal("1 saved note", vm.MemoryFileCountText);
        Assert.Single(vm.Facts);
        Assert.Single(vm.Files);
        Assert.Equal("MEMORY.md", vm.Files[0].RelativePath);
        Assert.Equal("Key Facts", vm.Files[0].RowLabel);
        Assert.False(vm.Files[0].IsVirtual);
    }

    [Fact]
    public void Memory_topics_create_edit_validate_and_two_step_delete()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        harness.Memory.FileContents["boss-notes.md"] = "# Boss notes";
        vm.ApplyMemoryView(MemoryWith(
            files:
            [
                File("MEMORY.md", "index", "MEMORY.md", lines: 1),
                File("boss-notes.md", "topic", "boss-notes", lines: 1),
            ],
            facts: [Fact("2026-12-18", "New to PoE2")]));

        vm.OpenMemoryCommand.Execute(null);
        MemoryFileEntryViewModel boss = vm.Files.Single(file => file.RelativePath == "boss-notes.md");
        Assert.Equal("IconFile", boss.IconName);
        Assert.Equal("Boss Notes", boss.RowLabel);
        vm.SelectedFile = boss;
        Assert.True(vm.IsMemoryTopicSelected);
        Assert.Equal("Boss notes", vm.SelectedTopicTitle);
        Assert.Equal("Boss notes", boss.RowLabel);
        Assert.False(vm.IsEditingTopicNote);
        Assert.False(vm.IsViewingRawTopicMarkdown);
        Assert.True(vm.ShowFormattedTopicReadView);
        Assert.Equal("# Boss notes", vm.SelectedTopicDraftText);
        Assert.False(vm.IsTopicDirty);

        vm.BeginEditTopicNoteCommand.Execute(null);
        Assert.True(vm.IsEditingTopicNote);
        Assert.True(vm.ShowTopicUiEditor);
        Assert.False(vm.ShowFormattedTopicReadView);

        vm.SelectedTopicDraftText = "# Boss notes v2";
        Assert.True(vm.IsTopicDirty);
        Assert.Equal("Unsaved changes", vm.MemoryStatusText);
        vm.CancelEditTopicNoteCommand.Execute(null);
        Assert.False(vm.IsEditingTopicNote);
        Assert.Equal("# Boss notes", vm.SelectedTopicDraftText);
        Assert.False(vm.IsTopicDirty);

        vm.BeginEditTopicNoteCommand.Execute(null);
        vm.SelectedTopicDraftText = "# Boss notes v2";
        vm.SaveTopicCommand.Execute(null);
        (string Profile, string Slug, string Content, MemoryOrigin Origin) write =
            Assert.Single(harness.Memory.WriteTopicCalls);
        Assert.Equal("poe2", write.Profile);
        Assert.Equal("boss-notes", write.Slug);
        Assert.Equal("# Boss notes v2", write.Content);
        Assert.Equal(MemoryOrigin.Ui, write.Origin);
        Assert.False(vm.IsTopicDirty);
        Assert.False(vm.IsEditingTopicNote);
        Assert.True(vm.ShowFormattedTopicReadView);
        Assert.Equal("Boss notes v2", vm.SelectedTopicTitle);
        Assert.Equal("Saved", vm.MemoryStatusText);
        Assert.Equal("# Boss notes v2", harness.Memory.FileContents["boss-notes.md"]);

        vm.ToggleRawTopicMarkdownCommand.Execute(null);
        Assert.True(vm.IsViewingRawTopicMarkdown);
        Assert.True(vm.ShowTopicRawEditor);
        vm.SelectedTopicDraftText = "Bad \u2014 content";
        vm.SaveTopicCommand.Execute(null);
        Assert.True(vm.HasMemoryError);
        Assert.Contains("em dashes", vm.MemoryError, StringComparison.OrdinalIgnoreCase);
        Assert.Single(harness.Memory.WriteTopicCalls);
        Assert.Equal("Bad \u2014 content", vm.SelectedTopicDraftText);
        Assert.True(vm.IsViewingRawTopicMarkdown);

        vm.RequestDeleteTopicCommand.Execute(null);
        Assert.True(vm.IsConfirmingDeleteTopic);
        vm.CancelDeleteTopicCommand.Execute(null);
        Assert.False(vm.IsConfirmingDeleteTopic);
        Assert.Empty(harness.Memory.RemoveTopicCalls);

        vm.RequestDeleteTopicCommand.Execute(null);
        vm.ConfirmDeleteTopicCommand.Execute(null);
        (string Profile, string Slug, MemoryOrigin Origin) remove =
            Assert.Single(harness.Memory.RemoveTopicCalls);
        Assert.Equal("poe2", remove.Profile);
        Assert.Equal("boss-notes", remove.Slug);
        Assert.Equal(MemoryOrigin.Ui, remove.Origin);
        Assert.False(vm.IsConfirmingDeleteTopic);
        Assert.DoesNotContain(vm.Files, file => file.RelativePath == "boss-notes.md");
        Assert.Equal("MEMORY.md", vm.SelectedFile!.RelativePath);
        Assert.Equal("1 saved note", vm.MemoryFileCountText);

        vm.BeginCreateTopicCommand.Execute(null);
        Assert.True(vm.IsCreatingTopic);
        vm.NewTopicSlug = "!!!";
        vm.CreateTopicCommand.Execute(null);
        Assert.True(vm.HasMemoryError);
        Assert.Contains("letters or numbers", vm.MemoryError, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.IsCreatingTopic);
        Assert.Equal("!!!", vm.NewTopicSlug);
        Assert.Empty(harness.Memory.WriteTopicCalls.Skip(1));

        vm.NewTopicSlug = "memory";
        vm.CreateTopicCommand.Execute(null);
        Assert.Contains("reserved", vm.MemoryError, StringComparison.OrdinalIgnoreCase);

        vm.NewTopicSlug = "Act 3 Checklist!";
        vm.CreateTopicCommand.Execute(null);
        Assert.False(vm.IsCreatingTopic);
        Assert.Equal(string.Empty, vm.NewTopicSlug);
        Assert.False(vm.HasMemoryError);
        (string Profile, string Slug, string Content, MemoryOrigin Origin) create =
            harness.Memory.WriteTopicCalls[^1];
        Assert.Equal("act-3-checklist", create.Slug);
        Assert.Equal("# Act 3 Checklist!\n\n", create.Content);
        Assert.Equal("act-3-checklist.md", vm.SelectedFile!.RelativePath);
        Assert.True(vm.IsMemoryTopicSelected);
        Assert.Equal("Act 3 Checklist!", vm.SelectedTopicTitle);
        Assert.Equal("Act 3 Checklist!", vm.SelectedFile!.RowLabel);
        Assert.Equal("# Act 3 Checklist!\n\n", vm.SelectedTopicDraftText);
        Assert.True(vm.IsEditingTopicNote);

        vm.BeginCreateTopicCommand.Execute(null);
        vm.NewTopicSlug = "act 3 checklist";
        vm.CreateTopicCommand.Execute(null);
        Assert.Contains("already exists", vm.MemoryError, StringComparison.OrdinalIgnoreCase);
        vm.CancelCreateTopicCommand.Execute(null);
        Assert.False(vm.IsCreatingTopic);
        Assert.Equal(string.Empty, vm.NewTopicSlug);
    }

    [Fact]
    public void Memory_journal_lists_entries_and_appends_milestones()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        harness.Memory.FileContents["journal/2026-12.md"] =
            "- 2026-12-01 Beat Act 1\n- 2026-12-18 Found Lich\n";
        vm.ApplyMemoryView(MemoryWith(
            files:
            [
                File("MEMORY.md", "index", "MEMORY.md", lines: 0),
                File("journal/2026-12.md", "journal", "2026-12", lines: 2),
            ],
            facts: []));

        vm.OpenMemoryCommand.Execute(null);
        MemoryFileEntryViewModel journal = vm.Files.Single(file => file.RelativePath == "journal/2026-12.md");
        Assert.Equal("IconClock", journal.IconName);
        Assert.Equal("Session Log (Dec 2026)", journal.RowLabel);
        vm.SelectedFile = journal;
        Assert.True(vm.IsMemoryJournalSelected);
        Assert.Equal("Session Log \u00b7 December 2026", vm.SelectedJournalTitle);
        Assert.Equal(2, vm.JournalEntries.Count);
        Assert.Equal("2026-12-01", vm.JournalEntries[0].Date);
        Assert.Equal("Beat Act 1", vm.JournalEntries[0].Text);
        Assert.False(vm.ShowJournalEmpty);

        vm.NewJournalEntryText = "Bad \u2014 milestone";
        vm.AddJournalEntryCommand.Execute(null);
        Assert.True(vm.HasMemoryError);
        Assert.Contains("em dashes", vm.MemoryError, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(harness.Memory.AppendJournalCalls);

        vm.NewJournalEntryText = "Beat Count Geonor";
        vm.AddJournalEntryCommand.Execute(null);
        (string Profile, string Entry, string? Date, MemoryOrigin Origin) append =
            Assert.Single(harness.Memory.AppendJournalCalls);
        Assert.Equal("poe2", append.Profile);
        Assert.Equal("Beat Count Geonor", append.Entry);
        Assert.Equal("2026-12-19", append.Date);
        Assert.Equal(MemoryOrigin.Ui, append.Origin);
        Assert.Equal(string.Empty, vm.NewJournalEntryText);
        Assert.Equal(3, vm.JournalEntries.Count);
        Assert.Equal("2026-12-19", vm.JournalEntries[2].Date);
        Assert.Equal("Beat Count Geonor", vm.JournalEntries[2].Text);
    }

    [Fact]
    public void Add_journal_entry_while_viewing_older_month_switches_to_current_month()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        harness.Memory.FileContents["journal/2026-11.md"] =
            "- 2026-11-15 Beat Act 1\n- 2026-11-20 Found Lich\n";
        vm.ApplyMemoryView(MemoryWith(
            files:
            [
                File("MEMORY.md", "index", "MEMORY.md", lines: 0),
                File("journal/2026-11.md", "journal", "2026-11", lines: 2),
            ],
            facts: []));
        vm.OpenMemoryCommand.Execute(null);
        MemoryFileEntryViewModel older = vm.Files.Single(file => file.RelativePath == "journal/2026-11.md");
        vm.SelectedFile = older;
        Assert.Equal(2, vm.JournalEntries.Count);

        vm.NewJournalEntryText = "Beat Count Geonor";
        vm.AddJournalEntryCommand.Execute(null);

        Assert.False(vm.HasMemoryError);
        Assert.Equal("journal/2026-12.md", vm.SelectedFile!.RelativePath);
        Assert.Equal("Session Log \u00b7 December 2026", vm.SelectedJournalTitle);
        Assert.Equal("Milestone logged", vm.MemoryStatusText);
        Assert.Equal("3 saved notes", vm.MemoryFileCountText);
        Assert.Equal(2, older.LineCount);
        Assert.Equal(2, vm.Files.Single(file => file.RelativePath == "journal/2026-11.md").LineCount);
        MemoryFileEntryViewModel current = vm.Files[^1];
        Assert.Equal("journal/2026-12.md", current.RelativePath);
        Assert.Equal(1, current.LineCount);
        MemoryJournalEntryViewModel entry = Assert.Single(vm.JournalEntries);
        Assert.Equal("2026-12-19", entry.Date);
        Assert.Equal("Beat Count Geonor", entry.Text);
        Assert.Equal(
            "- 2026-12-19 Beat Count Geonor\n",
            harness.Memory.FileContents["journal/2026-12.md"]);
        Assert.Equal(
            "- 2026-11-15 Beat Act 1\n- 2026-11-20 Found Lich\n",
            harness.Memory.FileContents["journal/2026-11.md"]);
    }

    [Fact]
    public void Memory_search_filters_results_and_jumps_to_file()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        harness.Memory.SearchHits =
        [
            new MemorySearchHit { RelativePath = "boss-notes.md", LineNumber = 3, Snippet = "Avoid boss spoilers" },
            new MemorySearchHit { RelativePath = "journal/2026-12.md", LineNumber = 1, Snippet = "Avoid Act 1 spoilers" },
        ];
        vm.ApplyMemoryView(MemoryWith(
            files:
            [
                File("MEMORY.md", "index", "MEMORY.md", lines: 1),
                File("boss-notes.md", "topic", "boss-notes", lines: 4),
                File("journal/2026-12.md", "journal", "2026-12", lines: 1),
            ],
            facts: [Fact("2026-12-18", "New to PoE2")]));
        vm.OpenMemoryCommand.Execute(null);

        vm.SearchQuery = "spoilers";
        (string Profile, string Query, int Limit) call = Assert.Single(harness.Memory.SearchCalls);
        Assert.Equal("poe2", call.Profile);
        Assert.Equal("spoilers", call.Query);
        Assert.Equal(20, call.Limit);
        Assert.True(vm.HasSearchQuery);
        Assert.True(vm.HasSearchResults);
        Assert.False(vm.ShowSearchEmpty);
        Assert.Equal(2, vm.SearchResults.Count);
        Assert.Equal("boss-notes.md", vm.SearchResults[0].RelativePath);
        Assert.Equal("Boss Notes", vm.SearchResults[0].MetaText);
        Assert.Equal("Avoid boss spoilers", vm.SearchResults[0].Snippet);
        Assert.Equal("Session Log (Dec 2026)", vm.SearchResults[1].MetaText);

        vm.SearchResults[0].OpenCommand.Execute(null);
        Assert.Equal("boss-notes.md", vm.SelectedFile!.RelativePath);
        Assert.True(vm.IsMemoryTopicSelected);

        vm.ClearSearchCommand.Execute(null);
        Assert.Equal(string.Empty, vm.SearchQuery);
        Assert.False(vm.HasSearchQuery);
        Assert.Empty(vm.SearchResults);
        Assert.False(vm.HasSearchResults);

        harness.Memory.SearchHits = [];
        vm.SearchQuery = "missing";
        Assert.True(vm.ShowSearchEmpty);
        Assert.False(vm.HasSearchResults);

        harness.Memory.SearchError = new MemoryOpError("validation_error", "search failed");
        vm.SearchQuery = "broken";
        Assert.True(vm.HasMemoryError);
        Assert.Equal("search failed", vm.MemoryError);
    }

    [Fact]
    public void Memory_search_date_presets_pass_deterministic_range_to_service()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        harness.Memory.SearchHits =
        [
            new MemorySearchHit
            {
                RelativePath = "journal/2026-12.md",
                LineNumber = 2,
                Snippet = "Beat Act 3 boss",
                SourceLabel = "2026-12-18 Journal",
                EntryDate = new DateOnly(2026, 12, 18),
            },
        ];

        vm.SearchQuery = "boss";
        var allCall = Assert.Single(harness.Memory.SearchFilterCalls);
        Assert.Equal("poe2", allCall.Profile);
        Assert.Equal("boss", allCall.Query);
        Assert.Null(allCall.Filter.FromDate);
        Assert.Null(allCall.Filter.ToDate);
        Assert.Equal(MemorySearchScope.All, allCall.Filter.Scope);
        Assert.Equal(20, allCall.Filter.MaxResults);
        Assert.False(vm.IsCustomDateRangeVisible);

        vm.SelectSearchDatePresetCommand.Execute(MemorySearchDatePreset.Last7Days);
        Assert.True(vm.IsSearchDateLast7Days);
        Assert.False(vm.IsCustomDateRangeVisible);
        var last7Call = harness.Memory.SearchFilterCalls[^1];
        Assert.Equal(new DateOnly(2026, 12, 13), last7Call.Filter.FromDate);
        Assert.Equal(new DateOnly(2026, 12, 19), last7Call.Filter.ToDate);

        vm.SelectSearchDatePresetCommand.Execute("Last30Days");
        Assert.True(vm.IsSearchDateLast30Days);
        var last30Call = harness.Memory.SearchFilterCalls[^1];
        Assert.Equal(new DateOnly(2026, 11, 20), last30Call.Filter.FromDate);
        Assert.Equal(new DateOnly(2026, 12, 19), last30Call.Filter.ToDate);

        vm.SelectSearchDatePresetCommand.Execute(MemorySearchDatePreset.Custom);
        Assert.True(vm.IsSearchDateCustom);
        Assert.True(vm.IsCustomDateRangeVisible);
        var blankCustomCall = harness.Memory.SearchFilterCalls[^1];
        Assert.Null(blankCustomCall.Filter.FromDate);
        Assert.Null(blankCustomCall.Filter.ToDate);
        Assert.False(vm.HasSearchValidationMessage);

        vm.CustomFromDateText = "2026-12-01";
        var openEndCall = harness.Memory.SearchFilterCalls[^1];
        Assert.Equal(new DateOnly(2026, 12, 1), openEndCall.Filter.FromDate);
        Assert.Null(openEndCall.Filter.ToDate);

        vm.CustomToDateText = "2026-12-15";
        var boundedCall = harness.Memory.SearchFilterCalls[^1];
        Assert.Equal(new DateOnly(2026, 12, 1), boundedCall.Filter.FromDate);
        Assert.Equal(new DateOnly(2026, 12, 15), boundedCall.Filter.ToDate);

        vm.ClearCustomDatesCommand.Execute(null);
        Assert.Equal(string.Empty, vm.CustomFromDateText);
        Assert.Equal(string.Empty, vm.CustomToDateText);
        Assert.False(vm.HasCustomDates);
        var clearedCall = harness.Memory.SearchFilterCalls[^1];
        Assert.Null(clearedCall.Filter.FromDate);
        Assert.Null(clearedCall.Filter.ToDate);
    }

    [Fact]
    public void Memory_search_custom_date_validation_handles_partial_invalid_and_reversed_dates()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        harness.Memory.SearchHits =
        [
            new MemorySearchHit
            {
                RelativePath = "boss-notes.md",
                LineNumber = 1,
                Snippet = "Watch the slam",
            },
        ];

        vm.SearchQuery = "slam";
        vm.SearchDatePreset = MemorySearchDatePreset.Custom;
        int callsBeforeInvalid = harness.Memory.SearchFilterCalls.Count;

        vm.CustomFromDateText = "2026-12";
        Assert.True(vm.HasSearchValidationMessage);
        Assert.Contains("YYYY-MM-DD", vm.SearchValidationMessage, StringComparison.Ordinal);
        Assert.Empty(vm.SearchResults);
        Assert.False(vm.ShowSearchEmpty);
        Assert.False(vm.ShowSearchResultsWell);
        Assert.Equal(callsBeforeInvalid, harness.Memory.SearchFilterCalls.Count);

        vm.CustomFromDateText = "2026-02-30";
        Assert.True(vm.HasSearchValidationMessage);
        Assert.Equal(callsBeforeInvalid, harness.Memory.SearchFilterCalls.Count);

        vm.CustomFromDateText = "2026-12-20";
        int callsAfterValidFrom = callsBeforeInvalid + 1;
        Assert.False(vm.HasSearchValidationMessage);
        Assert.Equal(callsAfterValidFrom, harness.Memory.SearchFilterCalls.Count);

        vm.CustomToDateText = "not-a-date";
        Assert.True(vm.HasSearchValidationMessage);
        Assert.Contains("To date", vm.SearchValidationMessage, StringComparison.Ordinal);
        Assert.Equal(callsAfterValidFrom, harness.Memory.SearchFilterCalls.Count);

        vm.CustomToDateText = "2026-12-10";
        Assert.True(vm.HasSearchValidationMessage);
        Assert.Contains("on or before", vm.SearchValidationMessage, StringComparison.Ordinal);
        Assert.Empty(vm.SearchResults);
        Assert.Equal(callsAfterValidFrom, harness.Memory.SearchFilterCalls.Count);

        vm.SearchDatePreset = MemorySearchDatePreset.Last7Days;
        Assert.False(vm.HasSearchValidationMessage);
        Assert.True(vm.HasSearchResults);
        Assert.Equal(callsAfterValidFrom + 1, harness.Memory.SearchFilterCalls.Count);
    }

    [Fact]
    public void Memory_search_scope_filters_pass_exact_scope_and_filter_topics()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        harness.Memory.SearchHits =
        [
            new MemorySearchHit
            {
                RelativePath = "MEMORY.md",
                LineNumber = 1,
                Snippet = "Cap fire resist",
                SourceLabel = "Saved Notes",
                EntryDate = new DateOnly(2026, 12, 18),
            },
            new MemorySearchHit
            {
                RelativePath = "boss-notes.md",
                LineNumber = 2,
                Snippet = "Bring sapphire flask for boss resist check",
                SourceLabel = "Topic: Boss Notes",
            },
            new MemorySearchHit
            {
                RelativePath = "journal/2026-12.md",
                LineNumber = 4,
                Snippet = "Reached 75 fire resist",
                SourceLabel = "2026-12-19 Journal",
                EntryDate = new DateOnly(2026, 12, 19),
            },
        ];

        vm.SearchQuery = "resist";
        Assert.Equal(MemorySearchScope.All, harness.Memory.SearchFilterCalls[^1].Filter.Scope);
        Assert.Equal(3, vm.SearchResults.Count);

        vm.SelectSearchScopeCommand.Execute(MemorySearchScopeOption.Journals);
        Assert.True(vm.IsSearchScopeJournals);
        Assert.Equal(MemorySearchScope.JournalsOnly, harness.Memory.SearchFilterCalls[^1].Filter.Scope);

        vm.SelectSearchScopeCommand.Execute("SavedNotes");
        Assert.True(vm.IsSearchScopeSavedNotes);
        Assert.Equal(MemorySearchScope.NotesOnly, harness.Memory.SearchFilterCalls[^1].Filter.Scope);

        vm.SelectSearchScopeCommand.Execute(MemorySearchScopeOption.Topics);
        Assert.True(vm.IsSearchScopeTopics);
        var topicsCall = harness.Memory.SearchFilterCalls[^1];
        Assert.Equal(MemorySearchScope.NotesOnly, topicsCall.Filter.Scope);
        Assert.Equal(MemoryGuardrails.MaxSearchLimit, topicsCall.Filter.MaxResults);
        MemorySearchResultViewModel topicResult = Assert.Single(vm.SearchResults);
        Assert.Equal("boss-notes.md", topicResult.RelativePath);
        Assert.Equal("Topic", topicResult.SourceLabel);
    }

    [Fact]
    public void MemorySearchResultViewModel_formats_plain_english_labels_dates_and_clean_snippets()
    {
        var journalHit = new MemorySearchResultViewModel(
            new MemorySearchHit
            {
                RelativePath = "journal/2026-12.md",
                LineNumber = 2,
                Snippet = "- [PIN] **Cleared** Act 3 \u2014 __fast run__",
                SourceLabel = "2026-12-19 Journal",
                EntryDate = new DateOnly(2026, 12, 19),
            },
            _ => { });
        Assert.Equal("Journal", journalHit.SourceLabel);
        Assert.Equal("Session Log (Dec 2026)", journalHit.FileLabel);
        Assert.True(journalHit.ShowLocationDetail);
        Assert.True(journalHit.HasEntryDate);
        Assert.Equal("2026-12-19", journalHit.EntryDateText);
        Assert.Equal("Cleared Act 3 - fast run", journalHit.Snippet);
        Assert.DoesNotContain("\u2014", journalHit.Snippet, StringComparison.Ordinal);
        Assert.DoesNotContain(".md", journalHit.SourceLabel, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".md", journalHit.AutomationName, StringComparison.OrdinalIgnoreCase);

        var datedPrefixHit = new MemorySearchResultViewModel(
            new MemorySearchHit
            {
                RelativePath = "journal/2026-12.md",
                LineNumber = 3,
                Snippet = "2026-12-19 Cleared Act 3 boss",
                SourceLabel = "2026-12-19 Journal",
                EntryDate = new DateOnly(2026, 12, 19),
            },
            _ => { });
        Assert.Equal("2026-12-19", datedPrefixHit.EntryDateText);
        Assert.Equal("Cleared Act 3 boss", datedPrefixHit.Snippet);

        var savedNotesHit = new MemorySearchResultViewModel(
            new MemorySearchHit
            {
                RelativePath = "MEMORY.md",
                LineNumber = 1,
                Snippet = "## Prefers spoiler-free hints",
                SourceLabel = "MEMORY.md",
                EntryDate = new DateOnly(2026, 12, 18),
            },
            _ => { });
        Assert.Equal("Saved notes", savedNotesHit.SourceLabel);
        Assert.Equal("Key Facts", savedNotesHit.FileLabel);
        Assert.Equal("Prefers spoiler-free hints", savedNotesHit.Snippet);
        Assert.DoesNotContain("MEMORY.md", savedNotesHit.SourceLabel, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("MEMORY.md", savedNotesHit.AutomationName, StringComparison.OrdinalIgnoreCase);

        var topicHit = new MemorySearchResultViewModel(
            new MemorySearchHit
            {
                RelativePath = "",
                LineNumber = 1,
                Snippet = "Dodge the slam",
                SourceLabel = "Topic: SOUL.md",
            },
            _ => { });
        Assert.Equal("Topic", topicHit.SourceLabel);
        Assert.False(topicHit.HasEntryDate);
        Assert.Equal(string.Empty, topicHit.EntryDateText);
        Assert.DoesNotContain("SOUL.md", topicHit.SourceLabel, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Memory_search_profile_switch_resets_filters_and_targets_new_profile()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        harness.Memory.SearchHits =
        [
            new MemorySearchHit
            {
                RelativePath = "journal/2026-12.md",
                LineNumber = 1,
                Snippet = "Poe2 Act 3 clear",
                EntryDate = new DateOnly(2026, 12, 18),
            },
        ];

        vm.ApplyMemoryView(MemoryWith(
            files: [File("journal/2026-12.md", "journal", "2026-12", lines: 1)],
            facts: []));
        vm.SearchDatePreset = MemorySearchDatePreset.Last7Days;
        vm.SearchScopeOption = MemorySearchScopeOption.Journals;
        vm.SearchQuery = "clear";
        Assert.Single(vm.SearchResults);
        Assert.Equal("poe2", harness.Memory.SearchFilterCalls[^1].Profile);

        vm.ApplyMemoryView(MemoryWith(
            files: [File("MEMORY.md", "index", "MEMORY.md", lines: 1)],
            facts: [Fact("2026-12-19", "Sentinel build")]) with { Profile = "last_epoch" });

        Assert.Equal(string.Empty, vm.SearchQuery);
        Assert.Empty(vm.SearchResults);
        Assert.Equal(MemorySearchDatePreset.AllTime, vm.SearchDatePreset);
        Assert.Equal(MemorySearchScopeOption.All, vm.SearchScopeOption);
        Assert.False(vm.HasSearchValidationMessage);
        Assert.False(vm.ClearSearchCommand.CanExecute(null));
        Assert.False(vm.ClearCustomDatesCommand.CanExecute(null));

        harness.Memory.SearchHits =
        [
            new MemorySearchHit
            {
                RelativePath = "MEMORY.md",
                LineNumber = 1,
                Snippet = "Sentinel build",
                EntryDate = new DateOnly(2026, 12, 19),
            },
        ];
        vm.SearchQuery = "sentinel";
        var newCall = harness.Memory.SearchFilterCalls[^1];
        Assert.Equal("last_epoch", newCall.Profile);
        Assert.Equal("sentinel", newCall.Query);
        Assert.Equal(MemorySearchScope.All, newCall.Filter.Scope);
        Assert.Null(newCall.Filter.FromDate);
        Assert.Single(vm.SearchResults);
    }

    [Fact]
    public void ApplyMemoryView_refreshes_external_changes_without_clobbering_topic_draft()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        harness.Memory.FileContents["boss-notes.md"] = "Original";
        vm.ApplyMemoryView(MemoryWith(
            files:
            [
                File("MEMORY.md", "index", "MEMORY.md", lines: 1),
                File("boss-notes.md", "topic", "boss-notes", lines: 1, updatedAt: "2026-12-18T10:00:00Z"),
            ],
            facts: [Fact("2026-12-18", "New to PoE2")]));
        vm.OpenMemoryCommand.Execute(null);
        vm.SelectedFile = vm.Files.Single(file => file.RelativePath == "boss-notes.md");
        vm.SelectedTopicDraftText = "Unsaved local draft";

        vm.ApplyMemoryView(MemoryWith(
            files:
            [
                File("MEMORY.md", "index", "MEMORY.md", lines: 2),
                File("boss-notes.md", "topic", "boss-notes", lines: 1, updatedAt: "2026-12-19T10:00:00Z"),
            ],
            facts: [Fact("2026-12-19", "External fact"), Fact("2026-12-18", "New to PoE2")],
            rev: 9));
        Assert.True(vm.IsMemoryTopicSelected);
        Assert.Equal("boss-notes.md", vm.SelectedFile!.RelativePath);
        Assert.Equal("Unsaved local draft", vm.SelectedTopicDraftText);
        Assert.Equal(2, vm.Facts.Count);

        vm.SelectedFile = vm.Files.Single(file => file.IsIndex);
        Assert.Equal(2, vm.Facts.Count);
        Assert.Equal("External fact", vm.Facts[0].Text);
        Assert.Equal("2 of 40 key facts", vm.MemoryCounterText);
    }

    [Fact]
    public void ApplyExternalSoulUpdate_syncs_clean_state_and_clears_stale_error()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;
        var changed = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
            {
                changed.Add(e.PropertyName);
            }
        };

        // Save invalid raw content to populate SoulError, then confirm matching external update clears it.
        vm.SoulDraftText = "Bad \u2014 draft";
        vm.SaveSoulCommand.Execute(null);
        Assert.True(vm.HasSoulError);
        vm.ApplyExternalSoulUpdate("Bad \u2014 draft");
        Assert.False(vm.HasSoulError);
        Assert.False(vm.IsSoulDirty);

        SoulUpdateResult update = harness.SoulStore!.ApplyStructuredUpdate(
            new SoulUpdateRequest
            {
                Tone = "dry_tactical",
                ReplyLength = "detailed",
                SpoilerGuard = "no_spoilers",
                AddFocusAreas = ["Boss Mechanics"],
                AddCustomInstruction = "Call out chaos res before red maps.",
            },
            MemoryOrigin.Agent,
            "t1");

        changed.Clear();
        vm.ApplyExternalSoulUpdate(update.Document.Content);

        Assert.False(vm.IsSoulDirty);
        Assert.Equal("Saved", vm.SoulStatusText);
        Assert.False(vm.HasSoulError);
        Assert.Equal(update.Document.Content, vm.SoulDraftText);
        Assert.Equal(SoulTone.DryTactical, vm.SelectedSoulTone);
        Assert.True(vm.IsSoulToneDryTactical);
        Assert.Equal(SoulReplyLength.Detailed, vm.SelectedSoulReplyLength);
        Assert.True(vm.IsSoulReplyLengthDetailed);
        Assert.Equal(SoulSpoilerGuard.NoSpoilers, vm.SelectedSoulSpoilerGuard);
        Assert.True(vm.IsSoulSpoilerGuardNoSpoilers);
        Assert.True(vm.SoulFocusOptions.Single(o => o.Label == "Boss Mechanics").IsSelected);
        Assert.Equal("- Call out chaos res before red maps.", vm.SoulCustomInstructions);
        Assert.Contains(nameof(SoulMemoryViewModel.SoulDraftText), changed);
        Assert.Contains(nameof(SoulMemoryViewModel.SoulStyleSummaryText), changed);
        Assert.Contains(nameof(SoulMemoryViewModel.IsSoulDirty), changed);
        Assert.Contains(nameof(SoulMemoryViewModel.SoulStatusText), changed);
    }

    [Fact]
    public void ApplyExternalSoulUpdate_preserves_dirty_draft_and_clears_dirty_when_matching()
    {
        using var harness = new SoulMemoryHarness();
        SoulMemoryViewModel vm = harness.Vm;

        vm.SelectSoulToneCommand.Execute(SoulTone.HypeFriendly);
        string userDraft = vm.SoulDraftText;
        Assert.True(vm.IsSoulDirty);

        SoulUpdateResult external = harness.SoulStore!.ApplyStructuredUpdate(
            new SoulUpdateRequest { Tone = "dry_tactical" },
            MemoryOrigin.Agent,
            "t2");

        vm.ApplyExternalSoulUpdate(external.Document.Content);

        // User's unsaved draft is preserved verbatim while saved state updates.
        Assert.Equal(userDraft, vm.SoulDraftText);
        Assert.Equal(SoulTone.HypeFriendly, vm.SelectedSoulTone);
        Assert.True(vm.IsSoulDirty);
        Assert.Equal("Unsaved changes", vm.SoulStatusText);

        // When external content matches the user's draft, dirty state clears and status becomes Saved.
        vm.ApplyExternalSoulUpdate(userDraft);
        Assert.Equal(userDraft, vm.SoulDraftText);
        Assert.False(vm.IsSoulDirty);
        Assert.Equal("Saved", vm.SoulStatusText);

        // Dirty raw text editor mode also preserves unsaved typing across external updates.
        vm.ToggleRawSoulEditorCommand.Execute(null);
        Assert.True(vm.IsEditingRawSoul);
        string rawDraft = userDraft + "\n- Keep raw edit\n";
        vm.SoulDraftText = rawDraft;
        Assert.True(vm.IsSoulDirty);
        SoulUpdateResult rawExternal = harness.SoulStore.ApplyStructuredUpdate(
            new SoulUpdateRequest { SpoilerGuard = "no_spoilers" },
            MemoryOrigin.Agent,
            "t3");
        vm.ApplyExternalSoulUpdate(rawExternal.Document.Content);
        Assert.Equal(rawDraft, vm.SoulDraftText);
        Assert.True(vm.IsSoulDirty);
        Assert.Equal("Unsaved changes", vm.SoulStatusText);
    }

    [Fact]
    public void Escape_returns_to_overview_before_closing_history_drawer()
    {
        SoulStore? store = null;
        string root = Path.Combine(Path.GetTempPath(), "backseat-soul-escape-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            store = new SoulStore(Path.Combine(root, "SOUL.md"));
            store.EnsureSeeded();
            using var harness = new CharacterHarness(
                TestData.Snapshot(
                    memory: TestData.Poe2Memory() with
                    {
                        MemoryFiles =
                        [
                            File("MEMORY.md", "index", "MEMORY.md", lines: 0),
                            File("boss-notes.md", "topic", "boss-notes", lines: 0),
                        ],
                    },
                    gearSlots: TestData.GearSlots()),
                soulStore: store);
            CharacterViewModel vm = harness.Vm;
            vm.ToggleHistoryCommand.Execute(null);
            Assert.True(vm.IsHistoryOpen);

            vm.SoulMemory.OpenSoulCommand.Execute(null);
            Assert.True(vm.SoulMemory.IsSoulOpen);
            Assert.True(vm.HandleEscape());
            Assert.True(vm.SoulMemory.IsOverview);
            Assert.True(vm.IsHistoryOpen);

            vm.SoulMemory.OpenMemoryCommand.Execute(null);
            Assert.True(vm.SoulMemory.IsMemoryOpen);
            Assert.True(vm.HandleEscape());
            Assert.True(vm.SoulMemory.IsOverview);
            Assert.True(vm.IsHistoryOpen);

            Assert.True(vm.HandleEscape());
            Assert.False(vm.IsHistoryOpen);
            Assert.False(vm.HandleEscape());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void Playthrough_brief_loads_parses_refreshes_and_updates_on_memory_mutation_and_profile_switch()
    {
        string root = Path.Combine(Path.GetTempPath(), "backseat-soul-brief-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string profiles = Path.Combine(root, "profiles");
            Directory.CreateDirectory(profiles);
            string activeKey = "poe2";
            var cfg = new AppConfig
            {
                ActiveProfileKey = activeKey,
                Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
                {
                    ["poe2"] = new("poe2", "Path of Exile 2")
                    {
                        CharacterFile = Path.Combine(profiles, "poe2_character.json"),
                        GearFile = Path.Combine(profiles, "poe2_gear.md"),
                        HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
                        MemorySchema = "poe2",
                    },
                    ["last_epoch"] = new("last_epoch", "Last Epoch")
                    {
                        CharacterFile = Path.Combine(profiles, "le_character.json"),
                        GearFile = Path.Combine(profiles, "le_gear.md"),
                        HandoffFile = Path.Combine(profiles, "le_handoff.md"),
                        MemorySchema = "generic",
                    },
                },
            };
            using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles, utcNow: () => FixedNow);
            using var vm = new SoulMemoryViewModel(memory, () => activeKey, utcNow: () => FixedNow);

            // Empty state.
            vm.ApplyMemoryView(memory.View("poe2"));
            Assert.True(vm.ShowBriefEmpty);
            Assert.False(vm.HasBriefContent);
            Assert.Equal("Empty", vm.BriefStatusLabel);
            Assert.Equal("Play more or add notes to build your playthrough brief.", vm.BriefEmptyText);

            // Adding a fact updates the brief automatically with zero raw markdown markers.
            vm.NewFactText = "Level 42 Witch in Act 3";
            vm.AddFactCommand.Execute(null);
            Assert.True(vm.HasBriefContent);
            Assert.False(vm.ShowBriefEmpty);
            Assert.Equal("Ready", vm.BriefStatusLabel);
            Assert.Contains(vm.BriefSections, s => s.Title == "Character & Progress");
            Assert.All(vm.BriefSections, s =>
            {
                Assert.DoesNotContain("##", s.Title, StringComparison.Ordinal);
                Assert.All(s.Items, item => Assert.DoesNotContain("\u2014", item, StringComparison.Ordinal));
            });

            // Explicit RefreshBriefCommand picks up external additions.
            memory.AddMemoryFact("poe2", "Goal: cap fire resistance before maps", "2026-12-19");
            vm.RefreshBriefCommand.Execute(null);
            Assert.Contains(vm.BriefSections, s => s.Items.Any(i => i.Contains("cap fire resistance", StringComparison.Ordinal)));

            // Switching profile resets and reloads brief for the new profile.
            activeKey = "last_epoch";
            memory.AddMemoryFact("last_epoch", "Playing Void Knight in Monoliths", "2026-12-19");
            vm.ApplyMemoryView(memory.View("last_epoch"));
            Assert.DoesNotContain(vm.BriefSections, s => s.Items.Any(i => i.Contains("Witch", StringComparison.Ordinal)));
            Assert.Contains(vm.BriefSections, s => s.Items.Any(i => i.Contains("Void Knight", StringComparison.Ordinal)));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Cleanup_memory_handles_clean_state_applies_refinement_and_supports_one_click_undo()
    {
        string root = Path.Combine(Path.GetTempPath(), "backseat-soul-clean-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string profiles = Path.Combine(root, "profiles");
            Directory.CreateDirectory(profiles);
            var cfg = new AppConfig
            {
                ActiveProfileKey = "poe2",
                Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
                {
                    ["poe2"] = new("poe2", "Path of Exile 2")
                    {
                        CharacterFile = Path.Combine(profiles, "poe2_character.json"),
                        GearFile = Path.Combine(profiles, "poe2_gear.md"),
                        HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
                        MemorySchema = "poe2",
                    },
                },
            };
            using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles, utcNow: () => FixedNow);
            int mutatedCount = 0;
            using var vm = new SoulMemoryViewModel(
                memory,
                () => "poe2",
                onMemoryMutated: () => mutatedCount++,
                utcNow: () => FixedNow);

            memory.AddMemoryFact("poe2", "Prefers short voice replies", "2026-12-19");
            vm.ApplyMemoryView(memory.View("poe2"));

            // Already clean path.
            await vm.CleanupMemoryAsync();
            Assert.Equal("Saved notes are already clean.", vm.CleanupSummaryText);
            Assert.True(vm.ShowCleanupInfoBanner);
            Assert.False(vm.ShowCleanupUndoBanner);
            Assert.False(vm.CanUndoLastRefinement);

            // Seed duplicate + outdated level fact.
            memory.AddMemoryFact("poe2", "Level 12 Witch", "2026-12-15");
            memory.AddMemoryFact("poe2", "Level 38 Witch", "2026-12-19");
            string memoryPath = Path.Combine(profiles, "memory", "poe2", "MEMORY.md");
            System.IO.File.AppendAllText(memoryPath, "- 2026-12-19 Prefers short voice replies.\n");
            vm.ApplyMemoryView(memory.View("poe2"));

            await vm.CleanupMemoryAsync();
            Assert.True(vm.ShowCleanupUndoBanner);
            Assert.False(vm.ShowCleanupInfoBanner);
            Assert.True(vm.CanUndoLastRefinement);
            Assert.Contains("Cleaned up saved notes:", vm.CleanupSummaryText, StringComparison.Ordinal);
            Assert.Contains("merged 1 duplicate", vm.CleanupSummaryText, StringComparison.Ordinal);
            Assert.Contains("retired 1 outdated note", vm.CleanupSummaryText, StringComparison.Ordinal);
            Assert.DoesNotContain(".md", vm.CleanupSummaryText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\u2014", vm.CleanupSummaryText, StringComparison.Ordinal);
            Assert.DoesNotContain(vm.Facts, f => f.Text == "Level 12 Witch");
            Assert.Contains(vm.Facts, f => f.Text == "Level 38 Witch");
            Assert.True(mutatedCount >= 1);

            // 1-click Undo restores original notes and hides Undo banner.
            vm.UndoCleanupCommand.Execute(null);
            Assert.False(vm.CanUndoLastRefinement);
            Assert.False(vm.ShowCleanupUndoBanner);
            Assert.Equal("Restored saved notes.", vm.CleanupSummaryText);
            Assert.Contains(vm.Facts, f => f.Text == "Level 12 Witch");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Cleanup_memory_guards_against_double_click_profile_switch_and_dispose()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int previewCalls = 0;
        int refineCalls = 0;
        var sampleReport = new MemoryRefinementReport(
            2, 1, 1, 0, 0,
            [new RefinementChange(RefinementChangeKinds.DuplicateRemoved, Fact("2026-12-19", "a"), Fact("2026-12-19", "a"), "dup")],
            Applied: false);
        using var memory = new BlockingRefinementMemoryService(
            () =>
            {
                Interlocked.Increment(ref previewCalls);
                entered.TrySetResult(true);
                gate.Task.GetAwaiter().GetResult();
                return sampleReport;
            },
            () =>
            {
                Interlocked.Increment(ref refineCalls);
                return sampleReport with { Applied = true };
            });
        string activeKey = "poe2";
        using var vm = new SoulMemoryViewModel(memory, () => activeKey, utcNow: () => FixedNow);
        vm.ApplyMemoryView(MemoryWith([], []));

        Task first = vm.CleanupMemoryAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(vm.IsRefining);
        Assert.False(vm.CleanupMemoryCommand.CanExecute(null));

        // Second concurrent call is ignored.
        await vm.CleanupMemoryAsync();
        Assert.Equal(1, previewCalls);

        // Switching profile mid-flight prevents stale outcome from overwriting the new profile banner.
        activeKey = "last_epoch";
        vm.ApplyMemoryView(MemoryWith([], []) with { Profile = "last_epoch" });
        gate.SetResult(true);
        await first.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(vm.IsRefining);
        Assert.False(vm.HasCleanupFeedback);
        Assert.False(vm.CanUndoLastRefinement);
        Assert.Equal(1, previewCalls);
        Assert.Equal(1, refineCalls);

        // Disposed VM rejects new cleanup calls.
        vm.Dispose();
        Assert.False(vm.CleanupMemoryCommand.CanExecute(null));
        await vm.CleanupMemoryAsync();
        Assert.Equal(1, previewCalls);
        Assert.Equal(1, refineCalls);
    }

    private sealed class BlockingRefinementMemoryService : IMemoryService
    {
        private readonly Func<MemoryRefinementReport> _onPreview;
        private readonly Func<MemoryRefinementReport> _onRefine;

        public BlockingRefinementMemoryService(
            Func<MemoryRefinementReport> onPreview,
            Func<MemoryRefinementReport> onRefine)
        {
            _onPreview = onPreview;
            _onRefine = onRefine;
        }

        public MemoryRefinementReport PreviewRefinement(string profileKey, int? maxActiveFacts = null, DateOnly? today = null) =>
            _onPreview();

        public MemoryRefinementReport RefineMemory(string profileKey, int? maxActiveFacts = null, DateOnly? today = null, string? reason = null) =>
            _onRefine();

        public MemoryView View(string profileKey) => new() { Profile = profileKey };
        public IReadOnlyList<GearSlotInfo> GearSlots(string profileKey) => [];
        public ApplyResult Apply(string profileKey, OpsRequest request, MemoryOrigin origin, string? sessionId = null) => new();
        public ApplyResult Undo(string profileKey, int? rev = null, MemoryOrigin origin = MemoryOrigin.Undo) => new();
        public IReadOnlyList<MemoryHistoryEntry> History(string profileKey, int limit = 20) => [];
        public HandoffInfo? GetHandoff(string profileKey) => null;
        public ApplyResult WriteHandoff(string profileKey, Handoff handoff, MemoryOrigin origin = MemoryOrigin.Compaction) => new();
        public ApplyResult? ClearHandoff(string profileKey, MemoryOrigin origin) => null;
        public IReadOnlyList<string> RenderPromptParts(string profileKey, string liveCharacter = "") => [];
        public string RenderUpdateContext(string profileKey, IReadOnlySet<ChangeKind> kinds) => "";
        public void BeginTurn(TurnContext ctx) { }
        public void EndTurn(string turnId) { }
        public void BindSession(string sessionId, string profileKey) { }
        public string? SessionProfile(string sessionId) => null;
        public MemoryEvent? Reconcile(string profileKey) => null;
        public void AddListener(Action<MemoryEvent> listener) { }
        public void Close() { }
        public void Dispose() { }
    }

    [Fact]
    public async Task Cleanup_undo_invalidates_on_subsequent_edits_and_external_rev_advance()
    {
        string root = Path.Combine(Path.GetTempPath(), "backseat-soul-inv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string profiles = Path.Combine(root, "profiles");
            Directory.CreateDirectory(profiles);
            var cfg = new AppConfig
            {
                ActiveProfileKey = "poe2",
                Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
                {
                    ["poe2"] = new("poe2", "Path of Exile 2")
                    {
                        CharacterFile = Path.Combine(profiles, "poe2_character.json"),
                        GearFile = Path.Combine(profiles, "poe2_gear.md"),
                        HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
                        MemorySchema = "poe2",
                    },
                },
            };
            using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles, utcNow: () => FixedNow);
            using var vm = new SoulMemoryViewModel(memory, () => "poe2", utcNow: () => FixedNow);

            void SeedDuplicate()
            {
                memory.AddMemoryFact("poe2", "Prefers short hints", "2026-12-19");
                string path = Path.Combine(profiles, "memory", "poe2", "MEMORY.md");
                System.IO.File.AppendAllText(path, "- 2026-12-19 Prefers short hints.\n");
                vm.ApplyMemoryView(memory.View("poe2"));
            }

            // 1. AddFact invalidates undo.
            SeedDuplicate();
            await vm.CleanupMemoryAsync();
            Assert.True(vm.CanUndoLastRefinement);
            vm.NewFactText = "Likes cold spells";
            vm.AddFactCommand.Execute(null);
            Assert.False(vm.CanUndoLastRefinement);
            Assert.False(vm.ShowCleanupUndoBanner);

            // 2. ForgetFact invalidates undo.
            string path2 = Path.Combine(profiles, "memory", "poe2", "MEMORY.md");
            System.IO.File.AppendAllText(path2, "- 2026-12-19 Likes cold spells.\n");
            vm.ApplyMemoryView(memory.View("poe2"));
            await vm.CleanupMemoryAsync();
            Assert.True(vm.CanUndoLastRefinement);
            MemoryFactItemViewModel item = vm.Facts.First(f => f.Text.Contains("Likes cold spells", StringComparison.Ordinal));
            item.ForgetCommand.Execute(null);
            Assert.False(vm.CanUndoLastRefinement);
            Assert.False(vm.ShowCleanupUndoBanner);

            // 3. External ApplyMemoryView rev advance invalidates undo.
            System.IO.File.AppendAllText(path2, "- 2026-12-19 Prefers short hints.\n");
            vm.ApplyMemoryView(memory.View("poe2"));
            await vm.CleanupMemoryAsync();
            Assert.True(vm.CanUndoLastRefinement);
            memory.AddMemoryFact("poe2", "External note from agent", "2026-12-19");
            vm.ApplyMemoryView(memory.View("poe2"));
            Assert.False(vm.CanUndoLastRefinement);
            Assert.False(vm.ShowCleanupUndoBanner);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Cleanup_undo_requires_manual_ui_refine_rev_and_handles_history_conflict()
    {
        // Unverified reason must never enable undo or invoke Undo(null).
        var wrongReason = new CustomRefinementMemoryService(
            history:
            [
                new MemoryHistoryEntry
                {
                    Rev = 9,
                    Reason = "auto-session-refine",
                    Undoable = true,
                    Undone = false,
                },
            ]);
        using (var vm = new SoulMemoryViewModel(wrongReason, () => "poe2", utcNow: () => FixedNow))
        {
            vm.ApplyMemoryView(MemoryWith([], []));
            await vm.CleanupMemoryAsync();
            Assert.False(vm.CanUndoLastRefinement);
            vm.UndoCleanup();
            Assert.Equal(0, wrongReason.UndoCallCount);
        }

        // Verified reason enables undo, and HistoryConflict clears state cleanly.
        var conflictMemory = new CustomRefinementMemoryService(
            history:
            [
                new MemoryHistoryEntry
                {
                    Rev = 12,
                    Reason = "manual-ui-refine",
                    Undoable = true,
                    Undone = false,
                },
            ],
            undoError: new MemoryOpError(MemoryErrorCodes.HistoryConflict, "stale rev"));
        using (var vm = new SoulMemoryViewModel(conflictMemory, () => "poe2", utcNow: () => FixedNow))
        {
            vm.ApplyMemoryView(MemoryWith([], []));
            await vm.CleanupMemoryAsync();
            Assert.True(vm.CanUndoLastRefinement);
            vm.UndoCleanupCommand.Execute(null);
            Assert.Equal(1, conflictMemory.UndoCallCount);
            Assert.False(vm.CanUndoLastRefinement);
            Assert.False(vm.ShowCleanupUndoBanner);
            Assert.Contains("newer changes", vm.MemoryError, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ParseBriefSections_strips_pin_prefixes_and_inline_markdown_emphasis()
    {
        const string raw =
            "## Character & Progress\n"
            + "- [PIN] **Level 46** Witch in Act 3\n"
            + "- [pinned] __Chaos DoT__ build\n"
            + "- PIN: Cap **fire** and __cold__ res\n"
            + "- **[PIN] Always keep sapphire flask**\n";

        IReadOnlyList<BriefSectionViewModel> sections = SoulMemoryViewModel.ParseBriefSections(raw);
        BriefSectionViewModel section = Assert.Single(sections);
        Assert.Equal("Character & Progress", section.Title);
        Assert.Equal(
            [
                "Level 46 Witch in Act 3",
                "Chaos DoT build",
                "Cap fire and cold res",
                "Always keep sapphire flask",
            ],
            section.Items);
    }

    [Fact]
    public void CompanionViewModel_disposes_owned_soul_memory_and_keeps_external_alive()
    {
        using var ownedCompanion = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            new FakeProfileDocumentService());
        SoulMemoryViewModel owned = ownedCompanion.SoulMemory;
        ownedCompanion.Dispose();
        Assert.False(owned.CleanupMemoryCommand.CanExecute(null));

        using var memory = new CustomRefinementMemoryService([]);
        using var external = new SoulMemoryViewModel(memory, () => "poe2");
        Assert.True(external.CleanupMemoryCommand.CanExecute(null));
        using (var borrowingCompanion = new CompanionViewModel(
                   new ImmediateUiDispatcher(),
                   new FakeProfileDocumentService(),
                   memory: memory,
                   soulMemory: external))
        {
            Assert.Same(external, borrowingCompanion.SoulMemory);
        }

        Assert.True(external.CleanupMemoryCommand.CanExecute(null));
    }

    private sealed class CustomRefinementMemoryService : IMemoryService
    {
        private readonly IReadOnlyList<MemoryHistoryEntry> _history;
        private readonly Exception? _undoError;

        public CustomRefinementMemoryService(
            IReadOnlyList<MemoryHistoryEntry> history,
            Exception? undoError = null)
        {
            _history = history;
            _undoError = undoError;
        }

        public int UndoCallCount { get; private set; }

        public MemoryRefinementReport PreviewRefinement(string profileKey, int? maxActiveFacts = null, DateOnly? today = null) =>
            new(2, 1, 1, 0, 0, [new RefinementChange(RefinementChangeKinds.DuplicateRemoved, Fact("2026-12-19", "a"), Fact("2026-12-19", "a"), "dup")], Applied: false);

        public MemoryRefinementReport RefineMemory(string profileKey, int? maxActiveFacts = null, DateOnly? today = null, string? reason = null) =>
            new(2, 1, 1, 0, 0, [new RefinementChange(RefinementChangeKinds.DuplicateRemoved, Fact("2026-12-19", "a"), Fact("2026-12-19", "a"), "dup")], Applied: true);

        public IReadOnlyList<MemoryHistoryEntry> History(string profileKey, int limit = 20) => _history;

        public ApplyResult Undo(string profileKey, int? rev = null, MemoryOrigin origin = MemoryOrigin.Undo)
        {
            UndoCallCount++;
            Assert.NotNull(rev);
            if (_undoError is not null)
            {
                throw _undoError;
            }

            return new ApplyResult { Rev = (rev ?? 0) + 1, Summary = "Undone" };
        }

        public MemoryView View(string profileKey) => new() { Profile = profileKey, Rev = 12 };
        public IReadOnlyList<GearSlotInfo> GearSlots(string profileKey) => [];
        public ApplyResult Apply(string profileKey, OpsRequest request, MemoryOrigin origin, string? sessionId = null) => new();
        public HandoffInfo? GetHandoff(string profileKey) => null;
        public ApplyResult WriteHandoff(string profileKey, Handoff handoff, MemoryOrigin origin = MemoryOrigin.Compaction) => new();
        public ApplyResult? ClearHandoff(string profileKey, MemoryOrigin origin) => null;
        public IReadOnlyList<string> RenderPromptParts(string profileKey, string liveCharacter = "") => [];
        public string RenderUpdateContext(string profileKey, IReadOnlySet<ChangeKind> kinds) => "";
        public void BeginTurn(TurnContext ctx) { }
        public void EndTurn(string turnId) { }
        public void BindSession(string sessionId, string profileKey) { }
        public string? SessionProfile(string sessionId) => null;
        public MemoryEvent? Reconcile(string profileKey) => null;
        public void AddListener(Action<MemoryEvent> listener) { }
        public void Close() { }
        public void Dispose() { }
    }

    [Fact]
    public void Split_scope_global_personality_edit_does_not_alter_per_game_coaching()
    {
        using var harness = new SplitCoachingHarness();
        SoulMemoryViewModel vm = harness.Vm;
        Assert.True(vm.HasCoachingFocusOptions);
        Assert.Equal(4, vm.CoachingFocusOptions.Count);
        Assert.Equal("Path of Exile 2", vm.ActiveGameDisplayName);

        vm.SelectedCoachingSpoilerGuard = SoulSpoilerGuard.NoSpoilers;
        vm.CoachingFocusOptions.Single(option => option.Label == "Boss Mechanics").ToggleCommand.Execute(null);
        vm.CoachingCustomInstructions = "Call out boss tell timings.";
        vm.SaveGameCoachingCommand.Execute(null);
        Assert.False(vm.IsGameCoachingDirty);
        Assert.False(vm.HasGameCoachingError);

        vm.SelectedGlobalSoulTone = SoulTone.HypeFriendly;
        vm.SelectedGlobalSoulReplyLength = SoulReplyLength.Detailed;
        vm.SaveGlobalSoulCommand.Execute(null);
        Assert.False(vm.IsGlobalSoulDirty);
        Assert.False(vm.HasGlobalSoulError);

        string soulText = System.IO.File.ReadAllText(harness.SoulStore.SoulPath);
        Assert.Contains("- Tone: Hype & friendly", soulText, StringComparison.Ordinal);
        Assert.Contains("- Reply length: Detailed", soulText, StringComparison.Ordinal);
        Assert.DoesNotContain("- Spoiler guard:", soulText, StringComparison.Ordinal);
        Assert.DoesNotContain("- Coaching focus:", soulText, StringComparison.Ordinal);
        Assert.DoesNotContain("## Custom Instructions", soulText, StringComparison.Ordinal);

        string coachingText = System.IO.File.ReadAllText(harness.SoulStore.CoachingStore.GetPath("poe2"));
        Assert.Contains("- Spoiler guard: No spoilers", coachingText, StringComparison.Ordinal);
        Assert.Contains("- Coaching focus: Boss Mechanics", coachingText, StringComparison.Ordinal);
        Assert.Contains("## Custom Instructions\nCall out boss tell timings.", coachingText, StringComparison.Ordinal);
        Assert.Equal(SoulSpoilerGuard.NoSpoilers, vm.SelectedCoachingSpoilerGuard);
        Assert.True(vm.CoachingFocusOptions.Single(option => option.Label == "Boss Mechanics").IsSelected);
        Assert.Equal("Call out boss tell timings.", vm.CoachingCustomInstructions);
    }

    [Fact]
    public void Split_scope_per_game_settings_save_per_profile_and_swap_on_profile_switch()
    {
        using var harness = new SplitCoachingHarness();
        SoulMemoryViewModel vm = harness.Vm;

        vm.SelectedGlobalSoulTone = SoulTone.HypeFriendly;
        vm.SaveGlobalSoulCommand.Execute(null);
        vm.SelectedCoachingSpoilerGuard = SoulSpoilerGuard.NoSpoilers;
        vm.CoachingFocusOptions.Single(option => option.Label == "Builds & Gear").ToggleCommand.Execute(null);
        vm.CoachingFocusOptions.Single(option => option.Label == "Boss Mechanics").ToggleCommand.Execute(null);
        vm.CoachingCustomInstructions = "PoE2 only reminder.";
        vm.SaveGameCoachingCommand.Execute(null);

        harness.SwitchProfile("hades");
        Assert.Equal("Hades II", vm.ActiveGameDisplayName);
        Assert.False(vm.HasCoachingFocusOptions);
        Assert.Empty(vm.CoachingFocusOptions);
        Assert.Equal(SoulSpoilerGuard.LightHints, vm.SelectedCoachingSpoilerGuard);
        Assert.Equal("", vm.CoachingCustomInstructions);
        Assert.Equal(SoulTone.HypeFriendly, vm.SelectedGlobalSoulTone);
        Assert.False(vm.IsGameCoachingDirty);
        Assert.DoesNotContain("chaos resistance", vm.CoachingCustomInstructionsPlaceholder, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Path of Exile 2", vm.CoachingCustomInstructionsPlaceholder, StringComparison.OrdinalIgnoreCase);

        vm.SelectedCoachingSpoilerGuard = SoulSpoilerGuard.FullInfo;
        vm.CoachingCustomInstructions = "Hades only reminder.";
        vm.SaveGameCoachingCommand.Execute(null);
        Assert.False(vm.IsGameCoachingDirty);

        string poe2Text = System.IO.File.ReadAllText(harness.SoulStore.CoachingStore.GetPath("poe2"));
        string hadesText = System.IO.File.ReadAllText(harness.SoulStore.CoachingStore.GetPath("hades"));
        Assert.Contains("- Spoiler guard: No spoilers", poe2Text, StringComparison.Ordinal);
        Assert.Contains("- Coaching focus: Builds & Gear, Boss Mechanics", poe2Text, StringComparison.Ordinal);
        Assert.Contains("PoE2 only reminder.", poe2Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Hades only reminder.", poe2Text, StringComparison.Ordinal);
        Assert.Contains("- Spoiler guard: Full info", hadesText, StringComparison.Ordinal);
        Assert.Contains("Hades only reminder.", hadesText, StringComparison.Ordinal);
        Assert.DoesNotContain("PoE2 only reminder.", hadesText, StringComparison.Ordinal);
        Assert.DoesNotContain("- Coaching focus:", hadesText, StringComparison.Ordinal);

        harness.SwitchProfile("poe2");
        Assert.Equal("Path of Exile 2", vm.ActiveGameDisplayName);
        Assert.True(vm.HasCoachingFocusOptions);
        Assert.Equal(4, vm.CoachingFocusOptions.Count);
        Assert.Equal(SoulSpoilerGuard.NoSpoilers, vm.SelectedCoachingSpoilerGuard);
        Assert.True(vm.CoachingFocusOptions.Single(option => option.Label == "Builds & Gear").IsSelected);
        Assert.True(vm.CoachingFocusOptions.Single(option => option.Label == "Boss Mechanics").IsSelected);
        Assert.False(vm.CoachingFocusOptions.Single(option => option.Label == "Story & Quests").IsSelected);
        Assert.Equal("PoE2 only reminder.", vm.CoachingCustomInstructions);
        Assert.Equal(SoulTone.HypeFriendly, vm.SelectedGlobalSoulTone);
        Assert.Contains("chaos resistance", vm.CoachingCustomInstructionsPlaceholder, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Split_scope_focus_availability_and_placeholder_are_game_aware()
    {
        using var harness = new SplitCoachingHarness();
        SoulMemoryViewModel vm = harness.Vm;

        Assert.True(vm.HasCoachingFocusOptions);
        Assert.Equal(4, vm.CoachingFocusOptions.Count);
        Assert.Contains("chaos resistance", vm.CoachingCustomInstructionsPlaceholder, StringComparison.OrdinalIgnoreCase);

        harness.SwitchProfile("general");
        Assert.Equal("General Gaming", vm.ActiveGameDisplayName);
        Assert.False(vm.HasCoachingFocusOptions);
        Assert.Empty(vm.CoachingFocusOptions);
        Assert.DoesNotContain("chaos resistance", vm.CoachingCustomInstructionsPlaceholder, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Path of Exile 2", vm.CoachingCustomInstructionsPlaceholder, StringComparison.OrdinalIgnoreCase);

        harness.SwitchProfile("hades");
        Assert.Equal("Hades II", vm.ActiveGameDisplayName);
        Assert.False(vm.HasCoachingFocusOptions);
        Assert.Empty(vm.CoachingFocusOptions);
        Assert.DoesNotContain("chaos resistance", vm.CoachingCustomInstructionsPlaceholder, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Hades II", vm.CoachingCustomInstructionsPlaceholder, StringComparison.Ordinal);
    }

    [Fact]
    public void Split_scope_reset_global_soul_and_reset_game_settings_are_isolated()
    {
        using var harness = new SplitCoachingHarness();
        SoulMemoryViewModel vm = harness.Vm;

        vm.SelectedGlobalSoulTone = SoulTone.HypeFriendly;
        vm.SelectedGlobalSoulReplyLength = SoulReplyLength.Detailed;
        vm.SaveGlobalSoulCommand.Execute(null);
        vm.SelectedCoachingSpoilerGuard = SoulSpoilerGuard.NoSpoilers;
        vm.CoachingFocusOptions.Single(option => option.Label == "Builds & Gear").ToggleCommand.Execute(null);
        vm.CoachingCustomInstructions = "PoE2 only reminder.";
        vm.SaveGameCoachingCommand.Execute(null);
        string coachingPath = harness.SoulStore.CoachingStore.GetPath("poe2");
        string coachingBeforeReset = System.IO.File.ReadAllText(coachingPath);

        vm.RequestResetGlobalSoulCommand.Execute(null);
        Assert.True(vm.IsConfirmingResetGlobalSoul);
        vm.ConfirmResetGlobalSoulCommand.Execute(null);
        Assert.False(vm.IsConfirmingResetGlobalSoul);
        Assert.Equal(SoulTone.CalmDirect, vm.SelectedGlobalSoulTone);
        Assert.Equal(SoulReplyLength.ShortVoice, vm.SelectedGlobalSoulReplyLength);
        Assert.Equal(SoulStore.LoadDefaultTemplate(), System.IO.File.ReadAllText(harness.SoulStore.SoulPath));
        Assert.Equal(SoulSpoilerGuard.NoSpoilers, vm.SelectedCoachingSpoilerGuard);
        Assert.True(vm.CoachingFocusOptions.Single(option => option.Label == "Builds & Gear").IsSelected);
        Assert.Equal("PoE2 only reminder.", vm.CoachingCustomInstructions);
        Assert.Equal(coachingBeforeReset, System.IO.File.ReadAllText(coachingPath));

        vm.SelectedGlobalSoulTone = SoulTone.HypeFriendly;
        vm.SaveGlobalSoulCommand.Execute(null);
        vm.RequestResetGameCoachingCommand.Execute(null);
        Assert.True(vm.IsConfirmingResetGameCoaching);
        vm.ConfirmResetGameCoachingCommand.Execute(null);
        Assert.False(vm.IsConfirmingResetGameCoaching);
        Assert.Equal(SoulSpoilerGuard.LightHints, vm.SelectedCoachingSpoilerGuard);
        Assert.All(vm.CoachingFocusOptions, option => Assert.False(option.IsSelected));
        Assert.Equal("", vm.CoachingCustomInstructions);
        Assert.Equal(GameCoachingCodec.DefaultTemplate, System.IO.File.ReadAllText(coachingPath));
        Assert.Equal(SoulTone.HypeFriendly, vm.SelectedGlobalSoulTone);
        Assert.Contains("- Tone: Hype & friendly", System.IO.File.ReadAllText(harness.SoulStore.SoulPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Split_scope_legacy_soul_fallback_populates_per_game_values_and_filters_focus()
    {
        string root = Path.Combine(Path.GetTempPath(), "backseat-soul-legacy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string soulPath = Path.Combine(root, "SOUL.md");
            var store = new SoulStore(soulPath);
            string legacy = SoulStyleCodec.Apply(
                SoulStore.LoadDefaultTemplate(),
                new SoulStyleState(
                    SoulTone.DryTactical,
                    SoulReplyLength.Detailed,
                    SoulSpoilerGuard.NoSpoilers,
                    ["Builds & Gear"],
                    "Legacy standing rule"));
            store.Save(legacy);
            string activeKey = "poe2";
            using var vm = new SoulMemoryViewModel(
                new FakeMemoryService(),
                () => activeKey,
                store,
                utcNow: () => FixedNow,
                getProfileDisplayName: () => activeKey == "poe2" ? "Path of Exile 2" : "Hades II");

            Assert.Equal(SoulTone.DryTactical, vm.SelectedGlobalSoulTone);
            Assert.Equal(SoulReplyLength.Detailed, vm.SelectedGlobalSoulReplyLength);
            Assert.Equal(SoulSpoilerGuard.NoSpoilers, vm.SelectedCoachingSpoilerGuard);
            Assert.True(vm.CoachingFocusOptions.Single(option => option.Label == "Builds & Gear").IsSelected);
            Assert.Equal("Legacy standing rule", vm.CoachingCustomInstructions);
            Assert.False(System.IO.File.Exists(store.CoachingStore.GetPath("poe2")));

            activeKey = "hades";
            vm.RefreshActiveProfile();
            Assert.False(vm.HasCoachingFocusOptions);
            Assert.Equal(SoulSpoilerGuard.NoSpoilers, vm.SelectedCoachingSpoilerGuard);
            Assert.Equal("Legacy standing rule", vm.CoachingCustomInstructions);
            Assert.DoesNotContain("chaos resistance", vm.CoachingCustomInstructionsPlaceholder, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(legacy, System.IO.File.ReadAllText(soulPath));
            Assert.False(System.IO.File.Exists(store.CoachingStore.GetPath("hades")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class SplitCoachingHarness : IDisposable
    {
        private readonly string _root;

        public SplitCoachingHarness()
        {
            _root = Path.Combine(Path.GetTempPath(), "backseat-soul-split-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            SoulStore = new SoulStore(Path.Combine(_root, "SOUL.md"));
            SoulStore.EnsureSeeded();
            Vm = new SoulMemoryViewModel(
                new FakeMemoryService(),
                () => ActiveKey,
                SoulStore,
                utcNow: () => FixedNow,
                getProfileDisplayName: () => ActiveKey switch
                {
                    "poe2" => "Path of Exile 2",
                    "general" => "General Gaming",
                    "hades" => "Hades II",
                    _ => ActiveKey,
                });
        }

        public string ActiveKey { get; private set; } = "poe2";

        public SoulStore SoulStore { get; }

        public SoulMemoryViewModel Vm { get; }

        public void SwitchProfile(string profileKey)
        {
            ActiveKey = profileKey;
            Vm.RefreshActiveProfile();
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
    }

    private static MemoryView MemoryWith(
        IReadOnlyList<MemoryFileEntry> files,
        IReadOnlyList<MemoryFactLine> facts,
        int rev = 4)
    {
        return TestData.Poe2Memory() with
        {
            Rev = rev,
            MemoryFiles = files,
            MemoryFacts = facts,
        };
    }

    private static MemoryFileEntry File(
        string relativePath,
        string kind,
        string displayName,
        int lines,
        long sizeBytes = 64,
        string updatedAt = "2026-12-19T09:00:00Z")
    {
        return new MemoryFileEntry
        {
            RelativePath = relativePath,
            Kind = kind,
            DisplayName = displayName,
            LineCount = lines,
            SizeBytes = sizeBytes,
            UpdatedAt = updatedAt,
        };
    }

    private static MemoryFactLine Fact(string date, string text)
    {
        return new MemoryFactLine { Date = date, Text = text };
    }

    private sealed record AuditFile(string Path, string Kind);

    private sealed class SoulMemoryHarness : IDisposable
    {
        private readonly string _root;

        public SoulMemoryHarness(bool withSoulStore = true)
        {
            _root = Path.Combine(Path.GetTempPath(), "backseat-soul-vm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            if (withSoulStore)
            {
                SoulStore = new SoulStore(Path.Combine(_root, "SOUL.md"));
                SoulStore.EnsureSeeded();
            }

            Memory = new FakeMemoryService();
            Vm = new SoulMemoryViewModel(
                Memory,
                () => "poe2",
                SoulStore,
                onStartInterview: () => InterviewCalls++,
                utcNow: () => FixedNow);
        }

        public SoulStore? SoulStore { get; }

        public FakeMemoryService Memory { get; }

        public SoulMemoryViewModel Vm { get; }

        public int InterviewCalls { get; private set; }

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
    }
}
