using System.IO;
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
