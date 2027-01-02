using System.Text;

namespace Backseat.App.Infrastructure;

internal static class MarkdownUrlCleaner
{
    public static bool HasHttpScheme(string value)
    {
        string trimmed = value.Trim();
        return trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    public static string CleanHttpHost(string value)
    {
        string trimmed = value.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrWhiteSpace(uri.Host))
        {
            return string.Empty;
        }

        string host = uri.Host;
        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    }

    public static bool TryFindLinkDestinationEnd(string text, int openParen, out int closeParen)
    {
        closeParen = -1;
        int depth = 1;
        int index = openParen + 1;
        while (index < text.Length)
        {
            char current = text[index];
            if (current == '\\' && index + 1 < text.Length)
            {
                index += 2;
                continue;
            }

            if (current == '(')
            {
                depth++;
            }
            else if (current == ')' && --depth == 0)
            {
                closeParen = index;
                return true;
            }

            index++;
        }

        return false;
    }

    public static bool TryConsumeBareUrl(
        string text,
        int index,
        StringBuilder literal,
        out int nextIndex)
    {
        nextIndex = index;
        if (!MatchesHttpScheme(text, index)
            || (index > 0 && (char.IsLetterOrDigit(text[index - 1]) || text[index - 1] == '_')))
        {
            return false;
        }

        int end = index;
        int parenDepth = 0;
        while (end < text.Length)
        {
            char current = text[end];
            if (char.IsWhiteSpace(current) || current is ']' or '>' or '"' or '\'')
            {
                break;
            }

            if (current == '(')
            {
                parenDepth++;
            }
            else if (current == ')')
            {
                if (parenDepth == 0)
                {
                    break;
                }

                parenDepth--;
            }

            end++;
        }

        int tokenEnd = end;
        while (tokenEnd > index && text[tokenEnd - 1] is '.' or ',' or ';' or ':' or '!' or '?')
        {
            tokenEnd--;
        }

        int afterToken = tokenEnd;
        while (afterToken < text.Length && (text[afterToken] == ' ' || text[afterToken] == '\t'))
        {
            afterToken++;
        }

        int wrapperOpen = FindOpenParen(literal);
        if (wrapperOpen >= 0 && afterToken < text.Length && text[afterToken] == ')')
        {
            literal.Length = wrapperOpen;
            while (literal.Length > 0 && char.IsWhiteSpace(literal[^1]))
            {
                literal.Length--;
            }

            nextIndex = afterToken + 1;
            return true;
        }

        literal.Append(CleanHttpHost(text.Substring(index, tokenEnd - index)));
        nextIndex = tokenEnd;
        return true;
    }

    private static bool MatchesHttpScheme(string text, int index)
    {
        return MatchesScheme(text, index, "https://") || MatchesScheme(text, index, "http://");
    }

    private static bool MatchesScheme(string text, int index, string scheme)
    {
        return index + scheme.Length <= text.Length
            && string.Compare(text, index, scheme, 0, scheme.Length, StringComparison.OrdinalIgnoreCase) == 0;
    }

    private static int FindOpenParen(StringBuilder literal)
    {
        int index = literal.Length - 1;
        while (index >= 0 && char.IsWhiteSpace(literal[index]))
        {
            index--;
        }

        return index >= 0 && literal[index] == '(' ? index : -1;
    }
}
