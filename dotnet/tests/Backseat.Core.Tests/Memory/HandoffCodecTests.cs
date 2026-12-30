using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class HandoffCodecTests
{
    private const string Now = "2026-12-16T12:00:00Z";

    private static string FixturePath(string name, [CallerFilePath] string sourceFile = "")
    {
        string directory = System.IO.Path.GetDirectoryName(sourceFile)!;
        return System.IO.Path.GetFullPath(
            System.IO.Path.Combine(directory, "..", "Fixtures", "Memory", name));
    }

    private static string Reply(
        string[]? currentGoal = null,
        string[]? recentDecisions = null,
        string[]? openQuestions = null,
        string[]? activeWarnings = null)
    {
        return new JsonObject
        {
            ["current_goal"] = ToArray(currentGoal ?? ["Finish Act 3 and reach level 45"]),
            ["recent_decisions"] = ToArray(recentDecisions ?? []),
            ["open_questions"] = ToArray(openQuestions ?? []),
            ["active_warnings"] = ToArray(activeWarnings ?? []),
        }.ToJsonString();
    }

    private static JsonArray ToArray(IEnumerable<string> items)
    {
        var array = new JsonArray();
        foreach (string item in items)
        {
            array.Add(item);
        }

        return array;
    }

    private static Handoff SampleHandoff() => new()
    {
        Profile = "poe2",
        CreatedAt = "2026-12-16T11:46:00Z",
        TurnsSummarized = 16,
        Reason = CompactionReason.TurnLimit,
        Character = "Witchy Name",
        CurrentGoal = ["Finish Act 3", "Reach level 45"],
        RecentDecisions = ["Dropped Volcano"],
        OpenQuestions = [],
        ActiveWarnings = ["Chaos resistance is negative"],
    };

    [Fact]
    public void Parse_reply_strips_code_fence_and_surrounding_prose()
    {
        string raw = "Here is the handoff:\n```json\n" + Reply() + "\n```\nThanks.";
        Handoff handoff = HandoffCodec.ParseHandoffReply(
            raw,
            profile: "poe2",
            createdAt: Now,
            turnsSummarized: 16,
            reason: CompactionReason.TurnLimit);

        Assert.Equal("poe2", handoff.Profile);
        Assert.Equal(Now, handoff.CreatedAt);
        Assert.Equal(16, handoff.TurnsSummarized);
        Assert.Equal(CompactionReason.TurnLimit, handoff.Reason);
        Assert.Equal(["Finish Act 3 and reach level 45"], handoff.CurrentGoal);
    }

    [Fact]
    public void Parse_reply_requires_exact_four_keys_and_lists()
    {
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ParseHandoffReply("not json", profile: "poe2"));
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ParseHandoffReply(
                new JsonObject
                {
                    ["current_goal"] = new JsonArray("x"),
                    ["recent_decisions"] = new JsonArray(),
                    ["open_questions"] = new JsonArray(),
                    ["active_warnings"] = new JsonArray(),
                    ["extra"] = new JsonArray(),
                }.ToJsonString(),
                profile: "poe2"));
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ParseHandoffReply(
                new JsonObject
                {
                    ["current_goal"] = "not a list",
                    ["recent_decisions"] = new JsonArray(),
                    ["open_questions"] = new JsonArray(),
                    ["active_warnings"] = new JsonArray(),
                }.ToJsonString(),
                profile: "poe2"));
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ParseHandoffReply(
                Reply(currentGoal: [""]),
                profile: "poe2"));
    }

    [Fact]
    public void Parse_reply_accepts_empty_current_goal_and_markdown_round_trips_none()
    {
        Handoff handoff = HandoffCodec.ParseHandoffReply(
            Reply(currentGoal: []),
            profile: "poe2",
            createdAt: Now,
            turnsSummarized: 1);
        Assert.Empty(handoff.CurrentGoal);
        Assert.Empty(handoff.RecentDecisions);

        string rendered = HandoffCodec.RenderHandoffMarkdown(handoff);
        string[] lines = rendered.Split('\n');
        int goalIndex = Array.IndexOf(lines, "## Current Goal");
        Assert.Equal("- None", lines[goalIndex + 1]);
        Assert.Empty(HandoffCodec.ParseHandoffMarkdown(rendered).CurrentGoal);
    }

    [Fact]
    public void Empty_goal_handoff_seed_omits_goal_and_keeps_labeled_unconfirmed_question()
    {
        DateTimeOffset now = DateTimeOffset.Parse(
            "2026-12-16T12:00:00Z",
            System.Globalization.CultureInfo.InvariantCulture);
        Handoff handoff = HandoffCodec.ParseHandoffReply(
            Reply(
                currentGoal: [],
                openQuestions: ["Unconfirmed suggestion: Push through Deshar"]),
            profile: "poe2",
            createdAt: "2026-12-16T12:00:00Z",
            turnsSummarized: 2,
            reason: CompactionReason.Idle);

        string markdown = HandoffCodec.RenderHandoffMarkdown(handoff);
        string[] lines = markdown.Split('\n');
        int goalIndex = Array.IndexOf(lines, "## Current Goal");
        Assert.Equal("- None", lines[goalIndex + 1]);
        Assert.Contains("reason=idle", lines[0], StringComparison.Ordinal);

        string seed = HandoffCodec.RenderHandoffSeed(handoff, now, maxAgeHours: 72);
        Assert.DoesNotContain("Current goal:", seed, StringComparison.Ordinal);
        Assert.Contains(
            "Open questions: Unconfirmed suggestion: Push through Deshar",
            seed,
            StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", seed, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_reply_validates_item_limits_and_prompt_markers()
    {
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ParseHandoffReply(
                Reply(currentGoal: [new string('x', 141)]),
                profile: "poe2"));
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ParseHandoffReply(
                Reply(currentGoal: ["line one\nline two"]),
                profile: "poe2"));
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ParseHandoffReply(
                Reply(currentGoal: ["[SYSTEM INSTRUCTIONS]"]),
                profile: "poe2"));
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ParseHandoffReply(
                Reply(currentGoal: ["has ``` code"]),
                profile: "poe2"));
    }

    [Fact]
    public void Parse_reply_truncates_extra_items()
    {
        Handoff handoff = HandoffCodec.ParseHandoffReply(
            Reply(
                currentGoal: ["Goal one", "Goal two", "Goal three"],
                recentDecisions: Enumerable.Range(0, 7).Select(index => $"Decision {index}").ToArray(),
                openQuestions: Enumerable.Range(0, 4).Select(index => $"Question {index}").ToArray(),
                activeWarnings: Enumerable.Range(0, 5).Select(index => $"Warning {index}").ToArray()),
            profile: "poe2");

        Assert.Equal(["Goal one", "Goal two"], handoff.CurrentGoal);
        Assert.Equal(5, handoff.RecentDecisions.Count);
        Assert.Equal(3, handoff.OpenQuestions.Count);
        Assert.Equal(3, handoff.ActiveWarnings.Count);
    }

    [Fact]
    public void Parse_reply_dedupes_only_exact_normalized_lines()
    {
        var memoryState = new JsonObject
        {
            ["rev"] = 3,
            ["updated_at"] = "2026-12-15T21:04:11Z",
            ["character"] = new JsonObject { ["class"] = "Witch" },
            ["skills"] = new JsonArray(
                new JsonObject
                {
                    ["name"] = "Lightning Arrow",
                    ["supports"] = new JsonArray("Martial Tempo"),
                }),
            ["notes"] = new JsonArray(
                new JsonObject { ["text"] = "Prefers Chiming Staff swap" }),
        };
        string reply = Reply(
            currentGoal: ["Lightning Arrow", "Finish Act 3"],
            recentDecisions: ["Prefers Chiming Staff swap", "Bought a Chiming Staff"],
            openQuestions: ["Chaos Dot Witch", "Whether to respec"]);

        Handoff handoff = HandoffCodec.ParseHandoffReply(
            reply,
            profile: "poe2",
            characterMemory: memoryState,
            characterMemoryText: "Prefers Chiming Staff swap\n",
            buildGuideText: "# Build Guide\nChaos Dot Witch\n");

        Assert.Equal(["Lightning Arrow", "Finish Act 3"], handoff.CurrentGoal);
        Assert.Equal(["Bought a Chiming Staff"], handoff.RecentDecisions);
        Assert.Equal(["Whether to respec"], handoff.OpenQuestions);
    }

    [Fact]
    public void Parse_reply_dedupe_can_empty_current_goal()
    {
        Handoff handoff = HandoffCodec.ParseHandoffReply(
            Reply(currentGoal: ["Goal text"]),
            profile: "poe2",
            characterMemoryText: "Goal text\n");
        Assert.Empty(handoff.CurrentGoal);
    }

    [Fact]
    public void Parse_reply_enforces_1000_char_budget_in_order()
    {
        static string LongItem(string prefix, int width = 138) =>
            (prefix + " " + new string('x', width))[..140];

        string reply = Reply(
            currentGoal: ["Short goal"],
            openQuestions: Enumerable.Range(0, 3).Select(index => LongItem($"OQ{index}")).ToArray(),
            recentDecisions: Enumerable.Range(0, 5).Select(index => LongItem($"RD{index}")).ToArray(),
            activeWarnings: Enumerable.Range(0, 3).Select(index => LongItem($"AW{index}")).ToArray());

        Handoff handoff = HandoffCodec.ParseHandoffReply(reply, profile: "poe2");
        string markdown = HandoffCodec.RenderHandoffMarkdown(handoff);
        string body = markdown[(markdown.IndexOf('\n') + 1)..].TrimEnd('\n');
        Assert.True(Normalization.RuneLength(body) <= 1000);
        Assert.Empty(handoff.OpenQuestions);
        Assert.Equal(3, handoff.ActiveWarnings.Count);
        Assert.StartsWith("AW0", handoff.ActiveWarnings[0], StringComparison.Ordinal);
        Assert.InRange(handoff.RecentDecisions.Count, 1, 4);
        Assert.StartsWith("RD0", handoff.RecentDecisions[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_codec_round_trip_and_underscore_quirk()
    {
        Handoff handoff = SampleHandoff();
        string text = HandoffCodec.RenderHandoffMarkdown(handoff);
        string expected = File.ReadAllText(FixturePath("handoff_sample.md"));
        Assert.Equal(expected, text);

        string[] lines = text.Split('\n');
        Assert.Equal(
            "<!-- backseat-handoff v1 profile=poe2 created=2026-12-16T11:46:00Z turns=16 reason=turn_limit character=Witchy_Name -->",
            lines[0]);
        Assert.True(Array.IndexOf(lines, "## Current Goal") < Array.IndexOf(lines, "## Recent Decisions"));
        Assert.True(Array.IndexOf(lines, "## Recent Decisions") < Array.IndexOf(lines, "## Open Questions"));
        Assert.True(Array.IndexOf(lines, "## Open Questions") < Array.IndexOf(lines, "## Active Warnings"));
        int openIndex = Array.IndexOf(lines, "## Open Questions");
        Assert.Equal("- None", lines[openIndex + 1]);
        Assert.DoesNotContain("\u2014", text, StringComparison.Ordinal);

        Handoff parsed = HandoffCodec.ParseHandoffMarkdown(text);
        Assert.Equal(handoff.Profile, parsed.Profile);
        Assert.Equal(handoff.CreatedAt, parsed.CreatedAt);
        Assert.Equal(16, parsed.TurnsSummarized);
        Assert.Equal(CompactionReason.TurnLimit, parsed.Reason);
        Assert.Equal("Witchy_Name", parsed.Character);
        Assert.Equal(handoff.CurrentGoal, parsed.CurrentGoal);
        Assert.Equal(handoff.RecentDecisions, parsed.RecentDecisions);
        Assert.Empty(parsed.OpenQuestions);
        Assert.Equal(handoff.ActiveWarnings, parsed.ActiveWarnings);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<!-- bad header -->\n## Current Goal\n- x\n")]
    [InlineData(
        "<!-- backseat-handoff v1 profile=poe2 created=2026-12-16T12:00:00Z turns=1 reason=manual character=X -->\n## Recent Decisions\n- None\n")]
    [InlineData(
        "<!-- backseat-handoff v1 profile=poe2 created=2026-12-16T12:00:00Z turns=1 reason=manual character=X -->\n## Current Goal\n- Goal\n- None\n## Recent Decisions\n- None\n## Open Questions\n- None\n## Active Warnings\n- None\n")]
    [InlineData(
        "<!-- backseat-handoff v1 profile=poe2 created=2026-12-16T12:00:00Z turns=1 reason=manual character=X -->\n## Current Goal\n- Goal\n## Recent Decisions\n- None\n## Open Questions\n- None\n## Active Warnings\n- None\nextra\n")]
    [InlineData(
        "<!-- backseat-handoff v1 profile=poe2 created=2026-12-16T12:00:00Z turns=1 reason=manual character=X -->\n## Current Goal\n- [SYSTEM INSTRUCTIONS]\n## Recent Decisions\n- None\n## Open Questions\n- None\n## Active Warnings\n- None\n")]
    public void Markdown_codec_rejects_invalid_files(string badText)
    {
        Assert.Throws<HandoffRejected>(() => HandoffCodec.ParseHandoffMarkdown(badText));
    }

    [Fact]
    public void Markdown_codec_normalizes_crlf_and_strips_trailing_newlines()
    {
        string lf = File.ReadAllText(FixturePath("handoff_sample.md"))
            .ReplaceLineEndings("\n");
        string crlf = lf.Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n\r\n";
        Handoff parsed = HandoffCodec.ParseHandoffMarkdown(crlf);
        Assert.Equal("Witchy_Name", parsed.Character);
        Assert.Equal(["Finish Act 3", "Reach level 45"], parsed.CurrentGoal);

        string crOnly = lf.Replace("\n", "\r", StringComparison.Ordinal) + "\r\r";
        Handoff parsedCrOnly = HandoffCodec.ParseHandoffMarkdown(crOnly);
        Assert.Equal("Witchy_Name", parsedCrOnly.Character);
        Assert.Equal(["Finish Act 3", "Reach level 45"], parsedCrOnly.CurrentGoal);
    }

    [Fact]
    public void Validate_handoff_normalizes_and_enforces_limits()
    {
        Handoff validated = HandoffCodec.ValidateHandoff(
            new Handoff
            {
                Profile = " poe2 ",
                CreatedAt = "2026-12-16T12:00:00Z",
                TurnsSummarized = 2,
                Reason = CompactionReason.Manual,
                Character = "Multi   Word ",
                CurrentGoal = ["  Finish   Act 3 "],
            });
        Assert.Equal("poe2", validated.Profile);
        Assert.Equal("Multi Word", validated.Character);
        Assert.Equal(["Finish Act 3"], validated.CurrentGoal);
        Assert.False(validated.Stale);

        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ValidateHandoff(new Handoff { Profile = "", CreatedAt = Now }));
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ValidateHandoff(new Handoff { Profile = "poe2", CreatedAt = "not-a-date" }));
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ValidateHandoff(
                new Handoff { Profile = "poe2", CreatedAt = Now, TurnsSummarized = -1 }));
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ValidateHandoff(
                new Handoff { Profile = "poe2", CreatedAt = Now, Character = "bad\nname" }));
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ValidateHandoff(
                new Handoff
                {
                    Profile = "poe2",
                    CreatedAt = Now,
                    CurrentGoal = ["a", "b", "c"],
                }));
        Assert.Throws<HandoffRejected>(() =>
            HandoffCodec.ValidateHandoff(
                new Handoff
                {
                    Profile = "poe2",
                    CreatedAt = Now,
                    CurrentGoal = [new string('x', 140), new string('y', 140)],
                    RecentDecisions = Enumerable.Range(0, 5)
                        .Select(index => new string((char)('a' + index), 140))
                        .ToArray(),
                    OpenQuestions = Enumerable.Range(0, 3).Select(_ => new string('q', 140)).ToArray(),
                    ActiveWarnings = Enumerable.Range(0, 3).Select(_ => new string('w', 140)).ToArray(),
                }));
    }

    [Fact]
    public void Staleness_and_seed_rendering_match_python()
    {
        DateTimeOffset now = DateTimeOffset.Parse(
            "2026-12-16T12:00:00Z",
            System.Globalization.CultureInfo.InvariantCulture);
        Handoff fresh = SampleHandoff();

        Assert.False(HandoffCodec.IsHandoffStale(fresh, now, maxAgeHours: 72));
        string seed = HandoffCodec.RenderHandoffSeed(fresh, now, maxAgeHours: 72);
        Assert.Equal(File.ReadAllText(FixturePath("handoff_seed_expected.txt")), seed);

        Handoff expired = new()
        {
            Profile = fresh.Profile,
            CreatedAt = "2026-12-12T00:00:00Z",
            TurnsSummarized = fresh.TurnsSummarized,
            Reason = fresh.Reason,
            Character = fresh.Character,
            CurrentGoal = fresh.CurrentGoal,
            RecentDecisions = fresh.RecentDecisions,
            ActiveWarnings = fresh.ActiveWarnings,
        };
        Assert.True(HandoffCodec.IsHandoffStale(expired, now, maxAgeHours: 72));
        Assert.Equal("", HandoffCodec.RenderHandoffSeed(expired, now, maxAgeHours: 72));

        Assert.Equal(
            "",
            HandoffCodec.RenderHandoffSeed(
                fresh,
                now,
                maxAgeHours: 72,
                liveCharacter: "OtherExile"));
        Assert.StartsWith(
            "[SESSION HANDOFF",
            HandoffCodec.RenderHandoffSeed(
                fresh,
                now,
                maxAgeHours: 72,
                liveCharacter: "witchy name"),
            StringComparison.Ordinal);

        Assert.True(
            HandoffCodec.IsHandoffStale(
                new Handoff { Profile = "poe2", CreatedAt = "not-a-date" },
                now));
        Assert.False(
            HandoffCodec.IsHandoffStale(
                new Handoff { Profile = "poe2", CreatedAt = "2026-12-13T12:00:00Z" },
                now,
                maxAgeHours: 72));
    }

    [Theory]
    [InlineData("01/02/2026")]
    [InlineData("Jan 1, 2026")]
    [InlineData("2026-1-2")]
    public void Non_iso_timestamps_are_rejected(string badTimestamp)
    {
        DateTimeOffset now = DateTimeOffset.Parse(
            "2026-12-16T12:00:00Z",
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.Throws<HandoffRejected>(() => HandoffCodec.ValidateHandoff(
            new Handoff { Profile = "poe2", CreatedAt = badTimestamp }));
        Assert.True(HandoffCodec.IsHandoffStale(
            new Handoff { Profile = "poe2", CreatedAt = badTimestamp },
            now));

        string markdown =
            $"<!-- backseat-handoff v1 profile=poe2 created={badTimestamp} turns=1 reason=manual character=X -->\n"
            + "## Current Goal\n- None\n"
            + "## Recent Decisions\n- None\n"
            + "## Open Questions\n- None\n"
            + "## Active Warnings\n- None\n";
        Assert.Throws<HandoffRejected>(() => HandoffCodec.ParseHandoffMarkdown(markdown));
    }

    [Theory]
    [InlineData("2026-12-16T12:00:00Z")]
    [InlineData("2026-12-16T12:00:00+02:00")]
    [InlineData("2026-12-16T12:00:00+0000")]
    [InlineData("2026-12-16T12:00:00.123Z")]
    [InlineData("2026-12-16T12:00:00")]
    [InlineData("2026-12-16")]
    public void Valid_iso_timestamps_are_accepted(string timestamp)
    {
        DateTimeOffset now = DateTimeOffset.Parse(
            "2026-12-16T12:00:00Z",
            System.Globalization.CultureInfo.InvariantCulture);
        Handoff validated = HandoffCodec.ValidateHandoff(
            new Handoff { Profile = "poe2", CreatedAt = timestamp });
        Assert.Equal(timestamp, validated.CreatedAt);
        Assert.False(HandoffCodec.IsHandoffStale(
            new Handoff { Profile = "poe2", CreatedAt = timestamp },
            now,
            maxAgeHours: 72));
    }
}
