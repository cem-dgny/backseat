using System.Text.RegularExpressions;

namespace Backseat.Core.Audio;

/// <summary>
/// Line-preserving speech text cleanup. Mirrors
/// <c>game_copilot/tts/chunker.py</c> (<c>clean_for_speech</c>, <c>is_speakable</c>).
/// </summary>
public static class SpeechTextCleaner
{
    private static readonly Regex MemoryTagRegex = new(
        @"<backseat-mem>[\s\S]*?(?:</backseat-mem>|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex LinkRegex = new(
        @"\[([^\]]*)\]\(([^)]*)\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FenceLineRegex = new(
        @"^[ \t]*```[^\n]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private static readonly Regex HeadingRegex = new(
        @"^[ \t]*#{1,6}[ \t]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private static readonly Regex BulletRegex = new(
        @"^[ \t]*(?:[-*\u2022])[ \t]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private static readonly Regex UrlRegex = new(
        @"https?://\S+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ParenthesizedUrlRegex = new(
        @"\(\s*https?://[^\s)]+\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SpaceRunRegex = new(
        @"[ \t]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex NumericRangeRegex = new(
        @"(?<=\d)[ \t]*\u2013+[ \t]*(?=\d)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DashPauseRegex = new(
        @"[ \t]*[\u2013\u2014]+[ \t]*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DuplicateCommaRegex = new(
        @",[ \t]*,+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SpaceBeforeCommaRegex = new(
        @"[ \t]+,",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CommaAfterTerminalRegex = new(
        @"([.!?;:]),[ \t]*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CommaBeforeTerminalRegex = new(
        @",[ \t]*([.!?;:])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LeadingCommaLineRegex = new(
        @"(?m)^[ \t]*,+[ \t]*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TableSeparatorRegex = new(
        @"^\|?\s*:?-{2,}:?\s*(?:\|\s*:?-{2,}:?\s*)*\|?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsSpeakable(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (char ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                return true;
            }
        }

        return false;
    }

    public static string CleanForSpeech(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        string working = MemoryTagRegex.Replace(text, "");
        working = LinkRegex.Replace(working, "$1");
        working = FenceLineRegex.Replace(working, "");
        working = working.Replace("```", "", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal);
        working = HeadingRegex.Replace(working, "");
        working = BulletRegex.Replace(working, "");
        working = working
            .Replace("**", "", StringComparison.Ordinal)
            .Replace("__", "", StringComparison.Ordinal)
            .Replace("*", "", StringComparison.Ordinal);
        working = ParenthesizedUrlRegex.Replace(working, "");
        working = UrlRegex.Replace(working, "");
        working = NumericRangeRegex.Replace(working, " to ");
        working = DashPauseRegex.Replace(working, ", ");
        working = SpaceRunRegex.Replace(working, " ");
        working = DuplicateCommaRegex.Replace(working, ",");
        working = SpaceBeforeCommaRegex.Replace(working, ",");
        working = CommaAfterTerminalRegex.Replace(working, "$1 ");
        working = CommaBeforeTerminalRegex.Replace(working, "$1");
        working = LeadingCommaLineRegex.Replace(working, "");
        working = SpaceRunRegex.Replace(working, " ");

        var lines = new List<string>();
        foreach (string rawLine in working.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Contains('|'))
            {
                string? row = SpeakTableRow(line);
                if (row is null)
                {
                    continue;
                }

                line = row;
            }

            lines.Add(line);
        }

        return string.Join('\n', lines).Trim();
    }

    private static string? SpeakTableRow(string line)
    {
        if (TableSeparatorRegex.IsMatch(line))
        {
            return null;
        }

        string[] cells = line.Trim('|').Split('|');
        var kept = new List<string>(cells.Length);
        foreach (string cell in cells)
        {
            string trimmed = cell.Trim();
            if (trimmed.Length > 0)
            {
                kept.Add(trimmed);
            }
        }

        return string.Join(", ", kept);
    }
}
