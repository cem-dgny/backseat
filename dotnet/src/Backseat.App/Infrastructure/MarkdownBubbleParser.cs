using System.Text;
using System.Text.RegularExpressions;

namespace Backseat.App.Infrastructure;

public abstract record MarkdownInline;

public sealed record MarkdownTextInline(string Text) : MarkdownInline;

public sealed record MarkdownCodeInline(string Code) : MarkdownInline;

public sealed record MarkdownBoldInline(IReadOnlyList<MarkdownInline> Children) : MarkdownInline;

public sealed record MarkdownItalicInline(IReadOnlyList<MarkdownInline> Children) : MarkdownInline;

public sealed record MarkdownLineBreakInline : MarkdownInline;

public abstract record MarkdownBlock;

public sealed record MarkdownParagraph(IReadOnlyList<MarkdownInline> Inlines, bool IsHeading = false) : MarkdownBlock;

public sealed record MarkdownListItem(string Marker, IReadOnlyList<MarkdownInline> Inlines);

public sealed record MarkdownList(IReadOnlyList<MarkdownListItem> Items, bool Ordered, int StartNumber) : MarkdownBlock;

public sealed record MarkdownCodeBlock(string Code, string Language) : MarkdownBlock;

public sealed record MarkdownTable(
    IReadOnlyList<IReadOnlyList<MarkdownInline>> Header,
    IReadOnlyList<IReadOnlyList<MarkdownInline>> Rows) : MarkdownBlock
{
    public IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> CellRows { get; init; } = [];
}

public sealed record MarkdownRule : MarkdownBlock;

public static class MarkdownBubbleParser
{
    private const int MaxTableColumns = 8;

    private static readonly Regex TableDelimiterRegex = new(
        @"^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)+\|?\s*$",
        RegexOptions.Compiled);

    private static readonly Regex UnorderedItemRegex = new(
        @"^\s{0,3}[-*+]\s+(.*)$",
        RegexOptions.Compiled);

    private static readonly Regex OrderedItemRegex = new(
        @"^\s{0,3}(\d+)[.)]\s+(.*)$",
        RegexOptions.Compiled);

    private static readonly HashSet<char> EscapableCharacters =
    [
        '\\', '`', '*', '_', '[', ']', '(', ')', '|', '#', '-',
    ];

    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return [];
        }

        string raw = markdown;
        try
        {
            string normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n');
            string[] lines = normalized.Split('\n');
            return ParseBlocks(lines);
        }
        catch (Exception)
        {
            return [new MarkdownParagraph([new MarkdownTextInline(raw)])];
        }
    }

    private static IReadOnlyList<MarkdownBlock> ParseBlocks(string[] lines)
    {
        var blocks = new List<MarkdownBlock>();
        int index = 0;
        while (index < lines.Length)
        {
            string line = lines[index];
            if (string.IsNullOrWhiteSpace(line))
            {
                index++;
                continue;
            }

            if (TryGetFenceOpen(line, out char fenceChar, out int fenceLength, out string language))
            {
                index++;
                var codeLines = new List<string>();
                while (index < lines.Length)
                {
                    if (IsFenceClose(lines[index], fenceChar, fenceLength))
                    {
                        index++;
                        break;
                    }

                    codeLines.Add(lines[index]);
                    index++;
                }

                string code = codeLines.Count > 0 ? string.Join("\n", codeLines) : string.Empty;
                blocks.Add(new MarkdownCodeBlock(code, language));
                continue;
            }

            if (IsHorizontalRule(line))
            {
                blocks.Add(new MarkdownRule());
                index++;
                continue;
            }

            if (TryParseHeading(line, out string headingText))
            {
                blocks.Add(new MarkdownParagraph(ParseInlines(headingText), IsHeading: true));
                index++;
                continue;
            }

            if (IsTableStart(lines, index))
            {
                index = ParseTable(lines, index, blocks);
                continue;
            }

            if (UnorderedItemRegex.IsMatch(line))
            {
                index = ParseList(lines, index, blocks, ordered: false);
                continue;
            }

            if (OrderedItemRegex.IsMatch(line))
            {
                index = ParseList(lines, index, blocks, ordered: true);
                continue;
            }

            var paragraphLines = new List<string> { line };
            index++;
            while (index < lines.Length)
            {
                string next = lines[index];
                if (string.IsNullOrWhiteSpace(next))
                {
                    break;
                }

                if (StartsBlock(lines, index))
                {
                    break;
                }

                paragraphLines.Add(next);
                index++;
            }

            string paragraphText = string.Join("\n", paragraphLines);
            blocks.Add(new MarkdownParagraph(ParseInlines(paragraphText)));
        }

        return blocks;
    }

    private static bool StartsBlock(string[] lines, int index)
    {
        string line = lines[index];
        return TryGetFenceOpen(line, out _, out _, out _)
            || IsHorizontalRule(line)
            || TryParseHeading(line, out _)
            || IsTableStart(lines, index)
            || UnorderedItemRegex.IsMatch(line)
            || OrderedItemRegex.IsMatch(line);
    }

    private static bool TryGetFenceOpen(
        string line,
        out char fenceChar,
        out int fenceLength,
        out string language)
    {
        fenceChar = '\0';
        fenceLength = 0;
        language = string.Empty;

        string trimmed = line.TrimStart();
        if (trimmed.Length < 3)
        {
            return false;
        }

        char candidate = trimmed[0];
        if (candidate is not ('`' or '~'))
        {
            return false;
        }

        int length = 0;
        while (length < trimmed.Length && trimmed[length] == candidate)
        {
            length++;
        }

        if (length < 3)
        {
            return false;
        }

        string info = trimmed[length..].Trim();
        if (candidate == '`' && info.Contains('`', StringComparison.Ordinal))
        {
            return false;
        }

        fenceChar = candidate;
        fenceLength = length;
        if (info.Length > 0)
        {
            int spaceIndex = info.IndexOfAny([' ', '\t']);
            string token = spaceIndex >= 0 ? info[..spaceIndex] : info;
            language = token.Length > 32 ? token[..32] : token;
        }

        return true;
    }

    private static bool IsFenceClose(string line, char fenceChar, int fenceLength)
    {
        string trimmed = line.Trim();
        if (trimmed.Length < fenceLength)
        {
            return false;
        }

        for (int i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] != fenceChar)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsHorizontalRule(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.Length < 3)
        {
            return false;
        }

        char marker = '\0';
        int count = 0;
        foreach (char c in trimmed)
        {
            if (c == ' ')
            {
                continue;
            }

            if (c is not ('-' or '*' or '_'))
            {
                return false;
            }

            if (marker == '\0')
            {
                marker = c;
            }
            else if (marker != c)
            {
                return false;
            }

            count++;
        }

        return count >= 3;
    }

    private static bool TryParseHeading(string line, out string text)
    {
        text = string.Empty;
        string trimmed = line.TrimStart();
        int hashes = 0;
        while (hashes < trimmed.Length && trimmed[hashes] == '#')
        {
            hashes++;
        }

        if (hashes is < 1 or > 6 || hashes >= trimmed.Length || trimmed[hashes] != ' ')
        {
            return false;
        }

        text = trimmed[hashes..].TrimStart().TrimEnd();
        return true;
    }

    private static bool IsTableStart(string[] lines, int index)
    {
        if (index + 1 >= lines.Length)
        {
            return false;
        }

        string headerLine = lines[index];
        if (!headerLine.Contains('|', StringComparison.Ordinal))
        {
            return false;
        }

        if (!TableDelimiterRegex.IsMatch(lines[index + 1]))
        {
            return false;
        }

        IReadOnlyList<string> headerCells = SplitTableRow(headerLine);
        return headerCells.Count > 0;
    }

    private static int ParseTable(string[] lines, int index, List<MarkdownBlock> blocks)
    {
        string headerLine = lines[index];
        List<string> headerCells = SplitTableRow(headerLine);
        int headerCount = Math.Min(headerCells.Count, MaxTableColumns);
        var header = new List<IReadOnlyList<MarkdownInline>>(headerCount);
        for (int column = 0; column < headerCount; column++)
        {
            header.Add(ParseInlines(headerCells[column]));
        }

        index += 2;
        var cellRows = new List<IReadOnlyList<IReadOnlyList<MarkdownInline>>>();
        while (index < lines.Length)
        {
            string line = lines[index];
            if (string.IsNullOrWhiteSpace(line))
            {
                break;
            }

            if (!line.Contains('|', StringComparison.Ordinal) || StartsBlock(lines, index))
            {
                break;
            }

            List<string> rowCells = SplitTableRow(line);
            var row = new List<IReadOnlyList<MarkdownInline>>(headerCount);
            for (int column = 0; column < headerCount; column++)
            {
                string cell = column < rowCells.Count ? rowCells[column] : string.Empty;
                row.Add(ParseInlines(cell));
            }

            cellRows.Add(row);
            index++;
        }

        var flattenedRows = new List<IReadOnlyList<MarkdownInline>>(cellRows.Count);
        foreach (IReadOnlyList<IReadOnlyList<MarkdownInline>> row in cellRows)
        {
            var flattened = new List<MarkdownInline>();
            foreach (IReadOnlyList<MarkdownInline> cell in row)
            {
                flattened.AddRange(cell);
            }

            flattenedRows.Add(flattened);
        }

        blocks.Add(new MarkdownTable(header, flattenedRows) { CellRows = cellRows });
        return index;
    }

    private static List<string> SplitTableRow(string line)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        string trimmed = line.Trim();
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == '\\' && i + 1 < trimmed.Length && trimmed[i + 1] == '|')
            {
                current.Append('|');
                i++;
                continue;
            }

            if (c == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        cells.Add(current.ToString().Trim());

        if (trimmed.StartsWith('|') && cells.Count > 0 && cells[0].Length == 0)
        {
            cells.RemoveAt(0);
        }

        if (trimmed.EndsWith('|') && cells.Count > 0 && cells[^1].Length == 0)
        {
            cells.RemoveAt(cells.Count - 1);
        }

        return cells;
    }

    private static int ParseList(string[] lines, int index, List<MarkdownBlock> blocks, bool ordered)
    {
        var items = new List<MarkdownListItem>();
        int startNumber = 1;
        bool first = true;

        while (index < lines.Length)
        {
            string line = lines[index];
            string marker;
            string text;
            if (ordered)
            {
                Match match = OrderedItemRegex.Match(line);
                if (!match.Success)
                {
                    break;
                }

                int number = int.TryParse(match.Groups[1].Value, out int parsed) ? parsed : 1;
                if (first)
                {
                    startNumber = number;
                }

                marker = number.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".";
                text = match.Groups[2].Value.Trim();
            }
            else
            {
                Match match = UnorderedItemRegex.Match(line);
                if (!match.Success)
                {
                    break;
                }

                marker = "\u2022";
                text = match.Groups[1].Value.Trim();
            }

            first = false;
            index++;

            var parts = new List<string> { text };
            while (index < lines.Length)
            {
                string next = lines[index];
                if (string.IsNullOrWhiteSpace(next))
                {
                    break;
                }

                int indent = CountLeadingSpaces(next);
                if (indent < 2)
                {
                    break;
                }

                string content = next.Trim();
                Match nestedUnordered = UnorderedItemRegex.Match(next);
                Match nestedOrdered = OrderedItemRegex.Match(next);
                string flattened;
                if (nestedOrdered.Success)
                {
                    flattened = nestedOrdered.Groups[2].Value.Trim();
                }
                else if (nestedUnordered.Success)
                {
                    flattened = nestedUnordered.Groups[1].Value.Trim();
                }
                else if (TryGetFenceOpen(content, out _, out _, out _)
                    || IsHorizontalRule(content)
                    || TryParseHeading(content, out _))
                {
                    break;
                }
                else
                {
                    flattened = content;
                }

                if (flattened.Length > 0)
                {
                    parts.Add(flattened);
                }

                index++;
            }

            items.Add(new MarkdownListItem(marker, ParseInlines(string.Join(" ", parts))));
        }

        blocks.Add(new MarkdownList(items, ordered, startNumber));
        return index;
    }

    private static int CountLeadingSpaces(string line)
    {
        int count = 0;
        while (count < line.Length && line[count] == ' ')
        {
            count++;
        }

        return count;
    }

    private static IReadOnlyList<MarkdownInline> ParseInlines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        try
        {
            return ParseInlinesCore(text, depth: 0);
        }
        catch (Exception)
        {
            return [new MarkdownTextInline(text)];
        }
    }

    private static IReadOnlyList<MarkdownInline> ParseInlinesCore(string text, int depth)
    {
        var result = new List<MarkdownInline>();
        var literal = new StringBuilder();
        var scan = new InlineScanState(text);

        void FlushLiteral()
        {
            if (literal.Length == 0)
            {
                return;
            }

            result.Add(new MarkdownTextInline(literal.ToString()));
            literal.Clear();
        }

        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length && EscapableCharacters.Contains(text[i + 1]))
            {
                literal.Append(text[i + 1]);
                i += 2;
                continue;
            }

            if (c == '`')
            {
                int openLength = CountRun(text, i, '`');
                int close = scan.FindBacktickRun(i + openLength, openLength);
                if (close >= 0)
                {
                    string content = text.Substring(i + openLength, close - (i + openLength));
                    if (content.Length >= 2 && content[0] == ' ' && content[^1] == ' ' && content.Any(ch => ch != ' '))
                    {
                        content = content[1..^1];
                    }

                    FlushLiteral();
                    result.Add(new MarkdownCodeInline(content));
                    i = close + openLength;
                    continue;
                }

                literal.Append(text, i, openLength);
                i += openLength;
                continue;
            }

            if (c == '\n')
            {
                FlushLiteral();
                result.Add(new MarkdownLineBreakInline());
                i++;
                continue;
            }

            if ((c == '*' && i + 1 < text.Length && text[i + 1] == '*')
                || (c == '_' && i + 1 < text.Length && text[i + 1] == '_'))
            {
                char delimiter = c;
                bool canSearchPair = delimiter == '*' ? !scan.NoMoreDoubleStar : !scan.NoMoreDoubleUnderscore;
                int close = canSearchPair ? FindUnescapedPair(text, i + 2, delimiter) : -1;
                if (canSearchPair && close < 0)
                {
                    if (delimiter == '*')
                    {
                        scan.NoMoreDoubleStar = true;
                    }
                    else
                    {
                        scan.NoMoreDoubleUnderscore = true;
                    }
                }

                if (close >= 0)
                {
                    string content = text.Substring(i + 2, close - (i + 2));
                    if (!string.IsNullOrWhiteSpace(content) && depth < 12)
                    {
                        FlushLiteral();
                        result.Add(new MarkdownBoldInline(ParseInlinesCore(content, depth + 1)));
                        i = close + 2;
                        continue;
                    }
                }

                literal.Append(delimiter, 2);
                i += 2;
                continue;
            }

            if (c is '*' or '_')
            {
                bool openerAllowed = c != '_'
                    || i == 0
                    || !char.IsLetterOrDigit(text[i - 1]);
                bool canSearchItalic = c == '*' ? !scan.NoMoreItalicStar : !scan.NoMoreItalicUnderscore;
                if (openerAllowed && canSearchItalic)
                {
                    int close = FindItalicClose(text, i, c);
                    if (close < 0)
                    {
                        if (c == '*')
                        {
                            scan.NoMoreItalicStar = true;
                        }
                        else
                        {
                            scan.NoMoreItalicUnderscore = true;
                        }
                    }
                    else if (close > i + 1)
                    {
                        string content = text.Substring(i + 1, close - (i + 1));
                        if (!string.IsNullOrWhiteSpace(content) && depth < 12)
                        {
                            FlushLiteral();
                            result.Add(new MarkdownItalicInline(ParseInlinesCore(content, depth + 1)));
                            i = close + 1;
                            continue;
                        }
                    }
                }

                literal.Append(c);
                i++;
                continue;
            }

            if (c == '[')
            {
                if (scan.TryParseLink(i, out string linkText, out int nextIndex))
                {
                    literal.Append(linkText);
                    i = nextIndex;
                    continue;
                }

                literal.Append(c);
                i++;
                continue;
            }

            literal.Append(c);
            i++;
        }

        FlushLiteral();
        return result;
    }

    private static int CountRun(string text, int start, char ch)
    {
        int index = start;
        while (index < text.Length && text[index] == ch)
        {
            index++;
        }

        return index - start;
    }

    private static int FindUnescapedPair(string text, int start, char delimiter)
    {
        int index = start;
        while (index + 1 < text.Length)
        {
            if (text[index] == '\\')
            {
                index += 2;
                continue;
            }

            if (text[index] == delimiter && text[index + 1] == delimiter)
            {
                return index;
            }

            index++;
        }

        return -1;
    }

    private static int FindItalicClose(string text, int openIndex, char delimiter)
    {
        int index = openIndex + 1;
        while (index < text.Length)
        {
            char current = text[index];
            if (current == '\\')
            {
                index += 2;
                continue;
            }

            if (current == delimiter)
            {
                if (delimiter == '_' && index + 1 < text.Length && char.IsLetterOrDigit(text[index + 1]))
                {
                    index++;
                    continue;
                }

                if (delimiter == '*' && index + 1 < text.Length && text[index + 1] == '*')
                {
                    index += 2;
                    continue;
                }

                if (index > openIndex + 1)
                {
                    return index;
                }
            }

            index++;
        }

        return -1;
    }

    private sealed class InlineScanState
    {
        private readonly string _text;
        private readonly int[] _nextCloseBracket;
        private readonly int[] _nextCloseParen;
        private readonly Dictionary<int, List<int>> _backtickRunsByLength = [];

        public InlineScanState(string text)
        {
            _text = text;
            int length = text.Length;
            _nextCloseBracket = new int[length + 1];
            _nextCloseParen = new int[length + 1];

            bool[] escaped = new bool[length];
            int backslashRun = 0;
            for (int index = 0; index < length; index++)
            {
                if (text[index] == '\\')
                {
                    backslashRun++;
                }
                else
                {
                    if ((backslashRun & 1) == 1)
                    {
                        escaped[index] = true;
                    }

                    backslashRun = 0;
                }
            }

            int nextBracket = -1;
            int nextParen = -1;
            _nextCloseBracket[length] = -1;
            _nextCloseParen[length] = -1;
            for (int index = length - 1; index >= 0; index--)
            {
                if (!escaped[index])
                {
                    if (text[index] == ']')
                    {
                        nextBracket = index;
                    }
                    else if (text[index] == ')')
                    {
                        nextParen = index;
                    }
                }

                _nextCloseBracket[index] = nextBracket;
                _nextCloseParen[index] = nextParen;
            }

            for (int index = 0; index < length;)
            {
                char current = text[index];
                if (current == '\\' && index + 1 < length)
                {
                    index += 2;
                    continue;
                }

                if (current == '`')
                {
                    int start = index;
                    int run = 0;
                    while (index + run < length && text[index + run] == '`')
                    {
                        run++;
                    }

                    if (!_backtickRunsByLength.TryGetValue(run, out List<int>? starts))
                    {
                        starts = [];
                        _backtickRunsByLength[run] = starts;
                    }

                    starts.Add(start);
                    index += run;
                    continue;
                }

                index++;
            }
        }

        public bool NoMoreDoubleStar { get; set; }

        public bool NoMoreDoubleUnderscore { get; set; }

        public bool NoMoreItalicStar { get; set; }

        public bool NoMoreItalicUnderscore { get; set; }

        public int FindBacktickRun(int start, int length)
        {
            if (!_backtickRunsByLength.TryGetValue(length, out List<int>? starts) || starts.Count == 0)
            {
                return -1;
            }

            int index = starts.BinarySearch(start);
            if (index < 0)
            {
                index = ~index;
            }

            return index < starts.Count ? starts[index] : -1;
        }

        public bool TryParseLink(int openBracket, out string output, out int nextIndex)
        {
            output = string.Empty;
            nextIndex = openBracket;

            int closeBracket = _nextCloseBracket[openBracket + 1];
            if (closeBracket < 0 || closeBracket + 1 >= _text.Length || _text[closeBracket + 1] != '(')
            {
                return false;
            }

            int closeParen = _nextCloseParen[closeBracket + 2];
            if (closeParen < 0)
            {
                return false;
            }

            string label = _text.Substring(openBracket + 1, closeBracket - (openBracket + 1));
            string url = _text.Substring(closeBracket + 2, closeParen - (closeBracket + 2));
            bool same = string.Equals(label, url, StringComparison.Ordinal);
            output = same ? url : $"{label} ({url})";
            nextIndex = closeParen + 1;
            return true;
        }
    }
}
