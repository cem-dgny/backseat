using System.Text;

namespace Backseat.Core.Memory;

/// <summary>
/// Pure, deterministic, zero-I/O streaming state machine that strips
/// <c>&lt;backseat-mem&gt;...&lt;/backseat-mem&gt;</c> side-channel blocks from
/// LLM token deltas while capturing their raw JSON payloads.
/// </summary>
public sealed class MemorySideChannelFilter
{
    public const string OpenTag = "<backseat-mem>";
    public const string CloseTag = "</backseat-mem>";
    public const int MaxPayloadBytes = 65_536;

    private const int MinDroppedPartialTagLength = 4;

    private enum State
    {
        Normal,
        FenceProbe,
        PendingFence,
        MatchingOpen,
        Capturing,
        OversizeDiscard,
        AfterClose,
    }

    private readonly StringBuilder _pendingWhitespace = new();
    private readonly StringBuilder _pendingFence = new();
    private readonly StringBuilder _tagPrefix = new();
    private readonly StringBuilder _capture = new();
    private readonly StringBuilder _closePrefix = new();
    private readonly StringBuilder _afterCloseBuffer = new();
    private readonly List<string> _capturedPayloads = new();

    private State _state = State.Normal;
    private bool _atLineStartBase = true;
    private bool _justStrippedTag;

    private int _fenceBackticks;
    private bool _fenceInInfo;

    private long _captureBytes;
    private bool _pendingHighSurrogate;

    private int _afterClosePhase;
    private int _afterCloseBackticks;

    /// <summary>Raw JSON payloads captured in stream order.</summary>
    public IReadOnlyList<string> CapturedPayloads => _capturedPayloads;

    /// <summary>True when a side-channel block started but never closed before EOF.</summary>
    public bool HadUnclosedTag { get; private set; }

    /// <summary>True when a side-channel payload exceeded <see cref="MaxPayloadBytes"/>.</summary>
    public bool HadOversizedPayload { get; private set; }

    /// <summary>
    /// Consumes one streamed LLM delta and returns only clean visible/spoken text
    /// ready for immediate UI rendering and TTS.
    /// </summary>
    public string Feed(string delta)
    {
        if (string.IsNullOrEmpty(delta))
        {
            return "";
        }

        var output = new StringBuilder(delta.Length);
        foreach (char c in delta)
        {
            ProcessChar(c, output);
        }

        return output.ToString();
    }

    /// <summary>
    /// Finalizes the stream at EOF and returns any remaining safe visible text.
    /// Never leaks a partial tag or an unclosed side-channel body.
    /// </summary>
    public string Flush()
    {
        var output = new StringBuilder();

        switch (_state)
        {
            case State.Normal:
                if (_justStrippedTag)
                {
                    _pendingWhitespace.Clear();
                    _pendingFence.Clear();
                }
                else
                {
                    FlushPendingWhitespace(output);
                    FlushPendingFence(output);
                }

                break;

            case State.FenceProbe:
            case State.PendingFence:
                FlushPendingWhitespace(output);
                FlushPendingFence(output);
                break;

            case State.MatchingOpen:
                if (_tagPrefix.Length >= MinDroppedPartialTagLength)
                {
                    _pendingWhitespace.Clear();
                    _pendingFence.Clear();
                    _tagPrefix.Clear();
                }
                else
                {
                    FlushPendingWhitespace(output);
                    FlushPendingFence(output);
                    AppendVisible(output, _tagPrefix.ToString());
                    _tagPrefix.Clear();
                }

                break;

            case State.Capturing:
                HadUnclosedTag = true;
                TryCaptureUnclosedPayload();
                ResetCaptureState();
                break;

            case State.OversizeDiscard:
                HadUnclosedTag = true;
                ResetCaptureState();
                break;

            case State.AfterClose:
                if (_afterClosePhase == 2)
                {
                    // Complete closing fence without a trailing newline.
                    _afterCloseBuffer.Clear();
                }
                else if (_afterClosePhase == 1)
                {
                    // One or two stray backticks after the block are visible text.
                    FlushAfterCloseBuffer(output);
                }
                else
                {
                    _afterCloseBuffer.Clear();
                }

                _afterClosePhase = 0;
                _afterCloseBackticks = 0;
                break;
        }

        _state = State.Normal;
        _tagPrefix.Clear();
        _pendingWhitespace.Clear();
        _pendingFence.Clear();
        _afterCloseBuffer.Clear();
        _afterClosePhase = 0;
        _afterCloseBackticks = 0;
        _justStrippedTag = false;
        return output.ToString();
    }

    private void ProcessChar(char c, StringBuilder output)
    {
        bool reprocess = true;
        while (reprocess)
        {
            reprocess = false;
            switch (_state)
            {
                case State.Normal:
                    HandleNormal(c, output);
                    break;

                case State.FenceProbe:
                    if (!HandleFenceProbe(c, output))
                    {
                        reprocess = true;
                    }

                    break;

                case State.PendingFence:
                    if (!HandlePendingFence(c, output))
                    {
                        reprocess = true;
                    }

                    break;

                case State.MatchingOpen:
                    if (!HandleMatchingOpen(c, output))
                    {
                        reprocess = true;
                    }

                    break;

                case State.Capturing:
                    if (!HandleCapturing(c, output))
                    {
                        reprocess = true;
                    }

                    break;

                case State.OversizeDiscard:
                    if (!HandleOversizeDiscard(c))
                    {
                        reprocess = true;
                    }

                    break;

                case State.AfterClose:
                    if (!HandleAfterClose(c, output))
                    {
                        reprocess = true;
                    }

                    break;
            }
        }
    }

    private void HandleNormal(char c, StringBuilder output)
    {
        if (IsWhitespace(c))
        {
            _pendingWhitespace.Append(c);
            return;
        }

        if (c == '<')
        {
            _tagPrefix.Clear();
            _tagPrefix.Append('<');
            _state = State.MatchingOpen;
            return;
        }

        if (c == '`' && IsAtFenceLineStart())
        {
            _pendingFence.Clear();
            _pendingFence.Append('`');
            _fenceBackticks = 1;
            _fenceInInfo = false;
            _state = State.FenceProbe;
            return;
        }

        FlushPendingWhitespace(output);
        AppendVisible(output, c);
    }

    private bool HandleFenceProbe(char c, StringBuilder output)
    {
        if (!_fenceInInfo)
        {
            if (c == '`')
            {
                _pendingFence.Append('`');
                _fenceBackticks++;
                if (_fenceBackticks == 3)
                {
                    _fenceInInfo = true;
                }

                return true;
            }

            FlushPendingWhitespace(output);
            FlushPendingFence(output);
            _state = State.Normal;
            return false;
        }

        _pendingFence.Append(c);
        if (c == '\n')
        {
            _state = State.PendingFence;
        }

        return true;
    }

    private bool HandlePendingFence(char c, StringBuilder output)
    {
        if (IsWhitespace(c))
        {
            _pendingFence.Append(c);
            return true;
        }

        if (c == '<')
        {
            _tagPrefix.Clear();
            _tagPrefix.Append('<');
            _state = State.MatchingOpen;
            return true;
        }

        FlushPendingWhitespace(output);
        FlushPendingFence(output);
        _state = State.Normal;
        return false;
    }

    private bool HandleMatchingOpen(char c, StringBuilder output)
    {
        char expected = OpenTag[_tagPrefix.Length];
        if (CharsEqualIgnoreCase(c, expected))
        {
            _tagPrefix.Append(c);
            if (_tagPrefix.Length == OpenTag.Length)
            {
                _pendingWhitespace.Clear();
                _pendingFence.Clear();
                _tagPrefix.Clear();
                ResetCaptureState();
                _state = State.Capturing;
                _justStrippedTag = true;
            }

            return true;
        }

        FlushPendingWhitespace(output);
        FlushPendingFence(output);
        AppendVisible(output, _tagPrefix.ToString());
        _tagPrefix.Clear();
        _state = State.Normal;
        return false;
    }

    private bool HandleCapturing(char c, StringBuilder output)
    {
        if (_closePrefix.Length == 0)
        {
            if (c == '<')
            {
                _closePrefix.Append('<');
                return true;
            }

            if (!AppendCapture(c))
            {
                EnterOversizeDiscard();
            }

            return true;
        }

        char expected = CloseTag[_closePrefix.Length];
        if (CharsEqualIgnoreCase(c, expected))
        {
            _closePrefix.Append(c);
            if (_closePrefix.Length == CloseTag.Length)
            {
                CompleteCapture();
            }

            return true;
        }

        for (int i = 0; i < _closePrefix.Length; i++)
        {
            if (!AppendCapture(_closePrefix[i]))
            {
                _closePrefix.Clear();
                EnterOversizeDiscard();
                return false;
            }
        }

        _closePrefix.Clear();
        return false;
    }

    private bool HandleOversizeDiscard(char c)
    {
        if (_closePrefix.Length == 0)
        {
            if (c == '<')
            {
                _closePrefix.Append('<');
            }

            return true;
        }

        char expected = CloseTag[_closePrefix.Length];
        if (CharsEqualIgnoreCase(c, expected))
        {
            _closePrefix.Append(c);
            if (_closePrefix.Length == CloseTag.Length)
            {
                _closePrefix.Clear();
                EnterAfterClose();
            }

            return true;
        }

        _closePrefix.Clear();
        if (c == '<')
        {
            _closePrefix.Append('<');
        }

        return true;
    }

    private bool HandleAfterClose(char c, StringBuilder output)
    {
        if (_afterClosePhase == 0)
        {
            if (IsWhitespace(c))
            {
                _afterCloseBuffer.Append(c);
                return true;
            }

            if (c == '`')
            {
                _afterCloseBuffer.Append(c);
                _afterCloseBackticks = 1;
                _afterClosePhase = 1;
                return true;
            }

            _pendingWhitespace.Append(_afterCloseBuffer);
            _afterCloseBuffer.Clear();
            _state = State.Normal;
            return false;
        }

        if (_afterClosePhase == 1)
        {
            if (c == '`')
            {
                _afterCloseBuffer.Append(c);
                _afterCloseBackticks++;
                if (_afterCloseBackticks == 3)
                {
                    _afterClosePhase = 2;
                }

                return true;
            }

            FlushAfterCloseBuffer(output);
            _state = State.Normal;
            return false;
        }

        if (c == '\n')
        {
            _afterCloseBuffer.Clear();
            _afterClosePhase = 0;
            _afterCloseBackticks = 0;
            _pendingWhitespace.Clear();
            _pendingWhitespace.Append('\n');
            _justStrippedTag = true;
            _state = State.Normal;
            return true;
        }

        if (c == ' ' || c == '\t' || c == '\r' || c == '`')
        {
            _afterCloseBuffer.Append(c);
            return true;
        }

        FlushAfterCloseBuffer(output);
        _state = State.Normal;
        return false;
    }

    private bool AppendCapture(char c)
    {
        if (char.IsHighSurrogate(c))
        {
            if (_captureBytes + 4 > MaxPayloadBytes)
            {
                return false;
            }

            _capture.Append(c);
            _captureBytes += 4;
            _pendingHighSurrogate = true;
            return true;
        }

        if (char.IsLowSurrogate(c) && _pendingHighSurrogate)
        {
            _capture.Append(c);
            _pendingHighSurrogate = false;
            return true;
        }

        int bytes = c < 0x80 ? 1 : (c < 0x800 ? 2 : 3);
        if (_captureBytes + bytes > MaxPayloadBytes)
        {
            return false;
        }

        _capture.Append(c);
        _captureBytes += bytes;
        _pendingHighSurrogate = false;
        return true;
    }

    private void EnterOversizeDiscard()
    {
        HadOversizedPayload = true;
        ResetCaptureState();
        _state = State.OversizeDiscard;
    }

    private void CompleteCapture()
    {
        string payload = _capture.ToString().Trim();
        if (payload.Length > 0)
        {
            _capturedPayloads.Add(payload);
        }

        ResetCaptureState();
        EnterAfterClose();
    }

    private void EnterAfterClose()
    {
        ResetCaptureState();
        _afterCloseBuffer.Clear();
        _afterClosePhase = 0;
        _afterCloseBackticks = 0;
        _justStrippedTag = true;
        _atLineStartBase = false;
        _state = State.AfterClose;
    }

    private void ResetCaptureState()
    {
        _capture.Clear();
        _captureBytes = 0;
        _pendingHighSurrogate = false;
        _closePrefix.Clear();
    }

    private void TryCaptureUnclosedPayload()
    {
        string raw = _capture.ToString() + _closePrefix.ToString();
        string? json = ExtractBalancedJsonObject(raw);
        if (!string.IsNullOrEmpty(json))
        {
            _capturedPayloads.Add(json);
        }
    }

    private static string? ExtractBalancedJsonObject(string text)
    {
        int start = text.IndexOf('{');
        if (start < 0)
        {
            return null;
        }

        int depth = 0;
        bool inString = false;
        bool escape = false;
        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (escape)
                {
                    escape = false;
                }
                else if (c == '\\')
                {
                    escape = true;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (c == '"')
            {
                inString = true;
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return text.Substring(start, i - start + 1).Trim();
                }
            }
        }

        return null;
    }

    private bool IsAtFenceLineStart()
    {
        if (_pendingWhitespace.Length == 0)
        {
            return _atLineStartBase;
        }

        for (int i = 0; i < _pendingWhitespace.Length; i++)
        {
            char ch = _pendingWhitespace[i];
            if (ch == '\n')
            {
                return true;
            }

            if (ch != ' ' && ch != '\t' && ch != '\r')
            {
                return false;
            }
        }

        return _atLineStartBase;
    }

    private void FlushPendingWhitespace(StringBuilder output)
    {
        if (_pendingWhitespace.Length == 0)
        {
            return;
        }

        AppendVisible(output, _pendingWhitespace.ToString());
        _pendingWhitespace.Clear();
    }

    private void FlushPendingFence(StringBuilder output)
    {
        if (_pendingFence.Length == 0)
        {
            return;
        }

        AppendVisible(output, _pendingFence.ToString());
        _pendingFence.Clear();
        _fenceBackticks = 0;
        _fenceInInfo = false;
    }

    private void FlushAfterCloseBuffer(StringBuilder output)
    {
        if (_afterCloseBuffer.Length == 0)
        {
            return;
        }

        AppendVisible(output, _afterCloseBuffer.ToString());
        _afterCloseBuffer.Clear();
        _afterClosePhase = 0;
        _afterCloseBackticks = 0;
    }

    private void AppendVisible(StringBuilder output, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        output.Append(text);
        _justStrippedTag = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n')
            {
                _atLineStartBase = true;
            }
            else if (c != ' ' && c != '\t' && c != '\r')
            {
                _atLineStartBase = false;
            }
        }
    }

    private void AppendVisible(StringBuilder output, char c)
    {
        output.Append(c);
        _justStrippedTag = false;
        if (c == '\n')
        {
            _atLineStartBase = true;
        }
        else if (c != ' ' && c != '\t' && c != '\r')
        {
            _atLineStartBase = false;
        }
    }

    private static bool IsWhitespace(char c) =>
        c == ' ' || c == '\t' || c == '\r' || c == '\n';

    private static bool CharsEqualIgnoreCase(char a, char b)
    {
        if (a == b)
        {
            return true;
        }

        return char.ToLowerInvariant(a) == char.ToLowerInvariant(b);
    }
}
