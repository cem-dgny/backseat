using Backseat.Core.Contracts;
using Backseat.Core.Sessions;
using Xunit;

namespace Backseat.Core.Tests.Sessions;

public sealed class ChatSessionMarkdownExporterTests
{
    private static ChatSessionTurnRecord Turn(
        string question,
        string answer,
        string status = "done",
        IReadOnlyList<ChatSessionAttachmentRecord>? attachments = null,
        string model = "gemini-4-neon-low",
        string createdAt = "2026-12-18T09:46:02.0000000+00:00")
    {
        return new ChatSessionTurnRecord
        {
            TurnId = "turn-a1b2c3d4e5",
            Question = question,
            Answer = answer,
            Mode = "vision",
            Status = status,
            Model = model,
            CreatedAt = createdAt,
            TtftMs = 412,
            TotalMs = 1830,
            Attachments = attachments ?? [],
        };
    }

    [Fact]
    public void Export_matches_exact_markdown_format()
    {
        var session = new ChatSessionRecord
        {
            Meta = new ChatSessionMetaRecord
            {
                Id = "20261218-094512-a1b2c3d4",
                Profile = "poe2",
                CreatedAt = "2026-12-18T09:45:12.1234567+00:00",
                UpdatedAt = "2026-12-18T09:46:02.0000000+00:00",
                Title = "Where should I go next?",
                Model = "gemini-4-neon-low",
                Closed = false,
            },
            Entries =
            [
                new ChatSessionTurnEntry(Turn(
                    "Where should I go next?",
                    "Go **north**.\n\nThen rest.",
                    attachments:
                    [
                        new ChatSessionAttachmentRecord
                        {
                            Kind = "image",
                            Label = "Screenshot 1",
                            Detail = "1600x900 (240 KB)",
                        },
                    ])),
                new ChatSessionCompactionEntry(new ChatSessionCompactionRecord
                {
                    Id = "cmp-a1b2c3d4e5",
                    Summary = "Goal: Reach maps \u00b7 Decisions: Buy wand",
                    CreatedAt = "2026-12-18T10:15:00.0000000+00:00",
                    TurnsCompacted = 1,
                }),
                new ChatSessionTurnEntry(Turn("And then?", "Open the map.", status: "error")),
            ],
        };

        string expected = string.Join(
            "\n",
            [
                "# Where should I go next?",
                "",
                "Profile: poe2",
                "Date: 2026-12-18 09:45 UTC",
                "Model: gemini-4-neon-low",
                "",
                "## Turn 1",
                "",
                "### Question",
                "",
                "Where should I go next?",
                "",
                "Attachments:",
                "- Screenshot 1: 1600x900 (240 KB)",
                "",
                "### Answer",
                "",
                "Go **north**.",
                "",
                "Then rest.",
                "",
                "---",
                "",
                "> Chat compacted (1 turns): Goal: Reach maps \u00b7 Decisions: Buy wand",
                "",
                "---",
                "",
                "## Turn 2",
                "",
                "### Question",
                "",
                "And then?",
                "",
                "### Answer (error)",
                "",
                "Open the map.",
                "",
                "---",
            ]) + "\n";

        string actual = ChatSessionMarkdownExporter.Export(session);

        Assert.Equal(expected, actual);
        Assert.DoesNotContain('\u2014', actual);
        Assert.DoesNotContain("\r", actual);
        Assert.EndsWith("---\n", actual, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_uses_fallbacks_for_missing_metadata_and_empty_content()
    {
        var session = new ChatSessionRecord
        {
            Meta = new ChatSessionMetaRecord(),
            Entries =
            [
                new ChatSessionTurnEntry(Turn(
                    "",
                    "",
                    attachments:
                    [
                        new ChatSessionAttachmentRecord { Label = "", Detail = "" },
                        new ChatSessionAttachmentRecord { Label = "Label only", Detail = "" },
                        new ChatSessionAttachmentRecord { Label = "", Detail = "1600x900" },
                    ])),
                new ChatSessionCompactionEntry(new ChatSessionCompactionRecord
                {
                    Id = "cmp-1",
                    Summary = "",
                    TurnsCompacted = 0,
                }),
            ],
        };

        string markdown = ChatSessionMarkdownExporter.Export(session);

        Assert.StartsWith("# Untitled session\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\nProfile: unknown\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\nDate: unknown\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\nModel: unknown\n", markdown, StringComparison.Ordinal);
        Assert.Contains("_No question text_", markdown, StringComparison.Ordinal);
        Assert.Contains("_No answer text_", markdown, StringComparison.Ordinal);
        Assert.Contains("- Attachment\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- Label only\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- 1600x900\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("- :", markdown, StringComparison.Ordinal);
        Assert.Contains("> Chat compacted (0 turns): Session compacted", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain('\u2014', markdown);
        Assert.EndsWith("---\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_collapses_metadata_newlines_and_falls_back_for_bad_date()
    {
        var session = new ChatSessionRecord
        {
            Meta = new ChatSessionMetaRecord
            {
                Title = "Line one\nLine two",
                Profile = "poe2\r\nbeta",
                Model = "model\nname",
                CreatedAt = "not-a-date",
            },
            Entries = [],
        };

        string markdown = ChatSessionMarkdownExporter.Export(session);

        Assert.StartsWith("# Line one Line two\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\nProfile: poe2 beta\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\nDate: not-a-date\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\nModel: model name\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain('\u2014', markdown);
        Assert.EndsWith("\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("\n\n", markdown.Split("Model: model name")[1]);
    }

    [Fact]
    public void FormatTurn_renders_question_attachments_and_answer()
    {
        ChatSessionTurnRecord turn = Turn(
            "What is this?",
            "A **rare** item.",
            attachments:
            [
                new ChatSessionAttachmentRecord
                {
                    Kind = "image",
                    Label = "Screenshot 1",
                    Detail = "1280x720",
                },
            ]);

        string expected = string.Join(
            "\n",
            [
                "**Question**",
                "",
                "What is this?",
                "",
                "Attachments:",
                "- Screenshot 1: 1280x720",
                "",
                "**Answer**",
                "",
                "A **rare** item.",
            ]) + "\n";

        string actual = ChatSessionMarkdownExporter.FormatTurn(turn);

        Assert.Equal(expected, actual);
        Assert.DoesNotContain('\u2014', actual);
        Assert.DoesNotContain("\r", actual);
    }

    [Fact]
    public void Export_treats_error_status_case_insensitively()
    {
        var session = new ChatSessionRecord
        {
            Meta = new ChatSessionMetaRecord { Title = "Errors", Profile = "poe2" },
            Entries =
            [
                new ChatSessionTurnEntry(Turn("Q?", "A.", status: "ERROR")),
            ],
        };

        string markdown = ChatSessionMarkdownExporter.Export(session);

        Assert.Contains("### Answer (error)\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("### Answer\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatTurn_handles_error_empty_and_no_attachments()
    {
        string error = ChatSessionMarkdownExporter.FormatTurn(Turn("", "", status: "error"));

        string expected = string.Join(
            "\n",
            [
                "**Question**",
                "",
                "_No question text_",
                "",
                "**Answer (error)**",
                "",
                "_No answer text_",
            ]) + "\n";

        Assert.Equal(expected, error);
        Assert.DoesNotContain("Attachments:", error, StringComparison.Ordinal);
        Assert.DoesNotContain('\u2014', error);
    }

    [Fact]
    public void FormatTurn_handles_uppercase_error_status_and_detail_only_attachments()
    {
        string markdown = ChatSessionMarkdownExporter.FormatTurn(Turn(
            "Q?",
            "A.",
            status: "ERROR",
            attachments:
            [
                new ChatSessionAttachmentRecord { Label = "", Detail = "1280x720" },
                new ChatSessionAttachmentRecord { Label = " ", Detail = "Clipboard text" },
                new ChatSessionAttachmentRecord { Label = "Label only", Detail = " " },
            ]));

        Assert.Contains("Attachments:\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- 1280x720\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- Clipboard text\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- Label only\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("- :", markdown, StringComparison.Ordinal);
        Assert.Contains("**Answer (error)**\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain('\u2014', markdown);
    }
}
