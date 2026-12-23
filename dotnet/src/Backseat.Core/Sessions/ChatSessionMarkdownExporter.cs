using System.Globalization;
using System.Text;
using Backseat.Core.Contracts;

namespace Backseat.Core.Sessions;

public static class ChatSessionMarkdownExporter
{
    public static string Export(ChatSessionRecord session)
    {
        ArgumentNullException.ThrowIfNull(session);

        ChatSessionMetaRecord meta = session.Meta;
        var builder = new StringBuilder();
        builder.Append("# ").Append(SingleLine(meta.Title, "Untitled session")).Append('\n');
        builder.Append('\n');
        builder.Append("Profile: ").Append(SingleLine(meta.Profile, "unknown")).Append('\n');
        builder.Append("Date: ").Append(FormatDate(meta.CreatedAt)).Append('\n');
        builder.Append("Model: ").Append(SingleLine(meta.Model, "unknown")).Append('\n');
        builder.Append('\n');

        int turnNumber = 0;
        foreach (ChatSessionEntry entry in session.Entries)
        {
            switch (entry)
            {
                case ChatSessionTurnEntry turnEntry:
                {
                    ChatSessionTurnRecord turn = turnEntry.Turn;
                    turnNumber++;
                    builder.Append("## Turn ").Append(turnNumber).Append('\n');
                    builder.Append('\n');
                    builder.Append("### Question\n");
                    builder.Append('\n');
                    builder.Append(string.IsNullOrWhiteSpace(turn.Question) ? "_No question text_" : turn.Question);
                    builder.Append('\n');
                    builder.Append('\n');
                    AppendAttachments(builder, turn.Attachments);
                    bool isError = string.Equals(turn.Status, "error", StringComparison.OrdinalIgnoreCase);
                    builder.Append(isError ? "### Answer (error)" : "### Answer").Append('\n');
                    builder.Append('\n');
                    builder.Append(string.IsNullOrWhiteSpace(turn.Answer) ? "_No answer text_" : turn.Answer);
                    builder.Append('\n');
                    builder.Append('\n');
                    builder.Append("---\n");
                    builder.Append('\n');
                    break;
                }

                case ChatSessionCompactionEntry compactionEntry:
                {
                    ChatSessionCompactionRecord compaction = compactionEntry.Compaction;
                    string summary = string.IsNullOrWhiteSpace(compaction.Summary)
                        ? "Session compacted"
                        : compaction.Summary;
                    builder.Append("> Chat compacted (")
                        .Append(compaction.TurnsCompacted.ToString(CultureInfo.InvariantCulture))
                        .Append(" turns): ")
                        .Append(summary)
                        .Append('\n');
                    builder.Append('\n');
                    builder.Append("---\n");
                    builder.Append('\n');
                    break;
                }
            }
        }

        string text = builder.ToString().TrimEnd('\n');
        return text + "\n";
    }

    public static string FormatTurn(ChatSessionTurnRecord turn)
    {
        ArgumentNullException.ThrowIfNull(turn);

        var builder = new StringBuilder();
        builder.Append("**Question**\n");
        builder.Append('\n');
        builder.Append(string.IsNullOrWhiteSpace(turn.Question) ? "_No question text_" : turn.Question);
        builder.Append('\n');
        builder.Append('\n');
        AppendAttachments(builder, turn.Attachments);
        bool isError = string.Equals(turn.Status, "error", StringComparison.OrdinalIgnoreCase);
        builder.Append(isError ? "**Answer (error)**\n" : "**Answer**\n");
        builder.Append('\n');
        builder.Append(string.IsNullOrWhiteSpace(turn.Answer) ? "_No answer text_" : turn.Answer);

        return builder.ToString() + "\n";
    }

    private static void AppendAttachments(
        StringBuilder builder,
        IReadOnlyList<ChatSessionAttachmentRecord>? attachments)
    {
        if (attachments is null || attachments.Count == 0)
        {
            return;
        }

        builder.Append("Attachments:\n");
        foreach (ChatSessionAttachmentRecord attachment in attachments)
        {
            builder.Append("- ").Append(FormatAttachment(attachment)).Append('\n');
        }

        builder.Append('\n');
    }

    private static string FormatAttachment(ChatSessionAttachmentRecord attachment)
    {
        string label = attachment.Label ?? "";
        string detail = attachment.Detail ?? "";
        if (string.IsNullOrWhiteSpace(label) && string.IsNullOrWhiteSpace(detail))
        {
            return "Attachment";
        }

        if (string.IsNullOrWhiteSpace(label))
        {
            return detail;
        }

        return string.IsNullOrWhiteSpace(detail) ? label : $"{label}: {detail}";
    }

    private static string SingleLine(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var builder = new StringBuilder(value.Length);
        bool pendingSpace = false;
        foreach (char ch in value.Trim())
        {
            if (ch is '\r' or '\n')
            {
                pendingSpace = true;
                continue;
            }

            if (pendingSpace && builder.Length > 0)
            {
                builder.Append(' ');
            }

            pendingSpace = false;
            builder.Append(ch);
        }

        return builder.Length == 0 ? fallback : builder.ToString();
    }

    private static string FormatDate(string? createdAt)
    {
        DateTimeOffset? parsed = ChatSessionPath.ParseTimestamp(createdAt);
        if (parsed is not null)
        {
            return parsed.Value.ToUniversalTime()
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC";
        }

        return string.IsNullOrWhiteSpace(createdAt) ? "unknown" : createdAt;
    }
}
