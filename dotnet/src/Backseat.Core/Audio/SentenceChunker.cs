namespace Backseat.Core.Audio;

/// <summary>
/// Streaming sentence/clause chunker for low-latency TTS. Mirrors
/// <c>SentenceChunker</c> in <c>game_copilot/tts/chunker.py</c>.
/// </summary>
public sealed class SentenceChunker
{
    private static readonly HashSet<string> Abbreviations = new(StringComparer.Ordinal)
    {
        "dr",
        "mr",
        "mrs",
        "ms",
        "prof",
        "sr",
        "jr",
        "vs",
        "etc",
        "st",
        "lvl",
        "approx",
    };

    private static readonly string[] ClauseBreaks = [", ", "; ", "\u2014 ", ": "];

    private const int ListMarkerMaxDigits = 3;

    private readonly int _firstClauseMinChars;
    private string _buf = "";
    private bool _firstEmitted;
    private bool _inFence;
    private bool _atLineStart = true;

    public SentenceChunker(int firstClauseMinChars = 65)
    {
        _firstClauseMinChars = firstClauseMinChars;
    }

    public List<string> Feed(string? delta)
    {
        if (string.IsNullOrEmpty(delta))
        {
            return [];
        }

        _buf += delta;
        var chunks = new List<string>();
        while (true)
        {
            if (FindSentenceBoundary() is { } boundary)
            {
                var (end, consume) = boundary;
                string piece = _buf[..end];
                _atLineStart = _buf.AsSpan(end, consume - end).Contains('\n');
                _buf = _buf[consume..];
                Emit(piece, chunks);
                continue;
            }

            if (!_firstEmitted
                && !_inFence
                && _buf.Length >= _firstClauseMinChars
                && FindClauseBreak() is { } clause)
            {
                var (idx, consume) = clause;
                string piece = _buf[..(idx + 1)];
                _buf = _buf[consume..];
                _atLineStart = false;
                Emit(piece, chunks);
                continue;
            }

            break;
        }

        return chunks;
    }

    public List<string> Flush()
    {
        var chunks = new List<string>();
        Emit(_buf, chunks);
        Reset();
        return chunks;
    }

    public void Reset()
    {
        _buf = "";
        _firstEmitted = false;
        _inFence = false;
        _atLineStart = true;
    }

    private void Emit(string piece, List<string> chunks)
    {
        string stripped = piece.Trim();
        if (stripped.StartsWith("```", StringComparison.Ordinal)
            && CountOccurrences(stripped, "```") == 1)
        {
            _inFence = !_inFence;
            return;
        }

        if (_inFence)
        {
            return;
        }

        string cleaned = SpeechTextCleaner.CleanForSpeech(piece);
        if (SpeechTextCleaner.IsSpeakable(cleaned))
        {
            chunks.Add(cleaned);
            _firstEmitted = true;
        }
    }

    private int? NextNonSpace(int start)
    {
        for (int j = start; j < _buf.Length; j++)
        {
            if (!char.IsWhiteSpace(_buf[j]))
            {
                return j;
            }
        }

        return null;
    }

    private bool IsListMarker(int idx)
    {
        int lineStart = idx == 0 ? 0 : _buf.LastIndexOf('\n', idx - 1) + 1;
        if (lineStart == 0 && !_atLineStart)
        {
            return false;
        }

        string token = _buf[lineStart..idx].Trim();
        if (token.Length == 0 || token.Length > ListMarkerMaxDigits)
        {
            return false;
        }

        foreach (char ch in token)
        {
            if (!char.IsDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsProtectedPeriod(int idx)
    {
        bool prevDigit = idx > 0 && char.IsDigit(_buf[idx - 1]);
        bool nextDigit = idx + 1 < _buf.Length && char.IsDigit(_buf[idx + 1]);
        if (prevDigit && nextDigit)
        {
            return true;
        }

        string prefix = _buf[..(idx + 1)];
        string lowerPrefix = prefix.ToLowerInvariant();
        if (lowerPrefix.EndsWith("e.g.", StringComparison.Ordinal)
            || lowerPrefix.EndsWith("i.e.", StringComparison.Ordinal))
        {
            return true;
        }

        int start = idx;
        while (start > 0 && IsAsciiLetter(_buf[start - 1]))
        {
            start--;
        }

        if (start < idx)
        {
            string word = _buf[start..idx].ToLowerInvariant();
            if (Abbreviations.Contains(word))
            {
                return true;
            }

            if (word == "no")
            {
                int? nxt = NextNonSpace(idx + 1);
                // Undecided until the next word arrives; flush() settles it.
                return nxt is null || char.IsDigit(_buf[nxt.Value]);
            }
        }

        return IsListMarker(idx);
    }

    private (int End, int Consume)? FindSentenceBoundary()
    {
        int length = _buf.Length;
        for (int i = 0; i < length; i++)
        {
            char ch = _buf[i];
            if (ch == '\n')
            {
                return (i, i + 1);
            }

            if ((ch == '.' || ch == '!' || ch == '?')
                && i + 1 < length
                && char.IsWhiteSpace(_buf[i + 1]))
            {
                if (ch == '.' && IsProtectedPeriod(i))
                {
                    continue;
                }

                int end = i + 1;
                int j = i + 1;
                while (j < length && char.IsWhiteSpace(_buf[j]))
                {
                    j++;
                }

                return (end, j);
            }
        }

        return null;
    }

    private (int Index, int Consume)? FindClauseBreak()
    {
        int? bestIdx = null;
        int bestLen = 0;
        foreach (string delim in ClauseBreaks)
        {
            int idx = _buf.IndexOf(delim, StringComparison.Ordinal);
            while (idx == 0)
            {
                idx = _buf.IndexOf(delim, idx + 1, StringComparison.Ordinal);
            }

            if (idx != -1 && (bestIdx is null || idx < bestIdx.Value))
            {
                bestIdx = idx;
                bestLen = delim.Length;
            }
        }

        if (bestIdx is null)
        {
            return null;
        }

        return (bestIdx.Value, bestIdx.Value + bestLen);
    }

    private static bool IsAsciiLetter(char ch) =>
        (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z');

    private static int CountOccurrences(string text, string needle)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) != -1)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}
