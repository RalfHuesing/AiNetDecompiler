namespace AiNetDecompiler.Tests.Repository;

/// <summary>
/// Blanks comments and the contents of string and character literals while preserving every
/// character position and line break, so textual rules can match code without false hits.
/// </summary>
internal static class CSharpTextMask
{
    private enum FrameKind
    {
        Hole,
        Regular,
        Verbatim,
        Raw
    }

    private sealed class Frame
    {
        public Frame(FrameKind kind, int interpolationDepth, int quoteCount)
        {
            Kind = kind;
            InterpolationDepth = interpolationDepth;
            QuoteCount = quoteCount;
        }

        public FrameKind Kind { get; }

        public int InterpolationDepth { get; }

        public int QuoteCount { get; }

        public int BraceDepth { get; set; }
    }

    public static string Apply(string text, string description)
    {
        var result = text.ToCharArray();
        var frames = new Stack<Frame>();
        var index = 0;

        while (index < text.Length)
        {
            var frame = frames.Count > 0 ? frames.Peek() : null;
            if (frame is null || frame.Kind == FrameKind.Hole)
            {
                index = ScanCode(text, result, frames, frame, index);
            }
            else
            {
                index = ScanString(text, result, frames, frame, index);
            }
        }

        if (frames.Count > 0)
        {
            throw new InvalidOperationException(
                $"The repository rule scanner found an unterminated string literal in '{description}'.");
        }

        return new string(result);
    }

    private static int ScanCode(string text, char[] result, Stack<Frame> frames, Frame? hole, int index)
    {
        var inString = frames.Count > 0;
        var current = text[index];
        var next = index + 1 < text.Length ? text[index + 1] : '\0';

        if (current == '/' && next == '/')
        {
            var end = index;
            while (end < text.Length && text[end] != '\n' && text[end] != '\r')
            {
                end++;
            }

            Blank(result, index, end);
            return end;
        }

        if (current == '/' && next == '*')
        {
            var close = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
            var end = close < 0 ? text.Length : close + 2;
            Blank(result, index, end);
            return end;
        }

        if (current == '\'')
        {
            var end = index + 1;
            while (end < text.Length && text[end] != '\'' && text[end] != '\n')
            {
                end += text[end] == '\\' ? 2 : 1;
            }

            Blank(result, index + 1, Math.Min(end, text.Length));
            return Math.Min(end + 1, text.Length);
        }

        if (current is '$' or '@' or '"')
        {
            var cursor = index;
            var interpolationDepth = 0;
            var verbatim = false;
            while (cursor < text.Length && text[cursor] is '$' or '@')
            {
                interpolationDepth += text[cursor] == '$' ? 1 : 0;
                verbatim |= text[cursor] == '@';
                cursor++;
            }

            if (cursor < text.Length && text[cursor] == '"')
            {
                return BeginString(text, frames, cursor, interpolationDepth, verbatim);
            }

            return cursor == index ? index + 1 : cursor;
        }

        if (hole is not null)
        {
            if (current == '{')
            {
                hole.BraceDepth++;
            }
            else if (current == '}')
            {
                if (hole.BraceDepth > 0)
                {
                    hole.BraceDepth--;
                }
                else
                {
                    frames.Pop();
                    var closeEnd = index + Math.Max(1, hole.InterpolationDepth);
                    Blank(result, index, closeEnd);
                    return closeEnd;
                }
            }
        }

        if (inString)
        {
            Blank(result, index, index + 1);
        }

        return index + 1;
    }

    private static int BeginString(string text, Stack<Frame> frames, int quoteIndex, int interpolationDepth, bool verbatim)
    {
        var quotes = 0;
        while (quoteIndex + quotes < text.Length && text[quoteIndex + quotes] == '"')
        {
            quotes++;
        }

        if (quotes >= 3)
        {
            frames.Push(new Frame(FrameKind.Raw, interpolationDepth, quotes));
            return quoteIndex + quotes;
        }

        if (quotes == 2 && !verbatim)
        {
            return quoteIndex + 2;
        }

        frames.Push(new Frame(verbatim ? FrameKind.Verbatim : FrameKind.Regular, interpolationDepth, 1));
        return quoteIndex + 1;
    }

    private static int ScanString(string text, char[] result, Stack<Frame> frames, Frame frame, int index)
    {
        var current = text[index];

        switch (frame.Kind)
        {
            case FrameKind.Regular when current == '\\':
                Blank(result, index, Math.Min(index + 2, text.Length));
                return index + 2;
            case FrameKind.Regular when current == '"':
                frames.Pop();
                return index + 1;
            case FrameKind.Verbatim when current == '"':
                if (index + 1 < text.Length && text[index + 1] == '"')
                {
                    Blank(result, index, index + 2);
                    return index + 2;
                }

                frames.Pop();
                return index + 1;
            case FrameKind.Raw when current == '"' && RunLength(text, index, '"') >= frame.QuoteCount:
                frames.Pop();
                return index + RunLength(text, index, '"');
        }

        if (current == '{' && frame.InterpolationDepth > 0)
        {
            var run = RunLength(text, index, '{');
            var holeWidth = frame.Kind == FrameKind.Raw ? frame.InterpolationDepth : 1;
            if (frame.Kind != FrameKind.Raw && run >= 2)
            {
                Blank(result, index, index + 2);
                return index + 2;
            }

            if (run >= holeWidth)
            {
                Blank(result, index, index + run);
                frames.Push(new Frame(FrameKind.Hole, frame.Kind == FrameKind.Raw ? frame.InterpolationDepth : 1, 0));
                return index + run;
            }
        }

        Blank(result, index, index + 1);
        return index + 1;
    }

    private static int RunLength(string text, int index, char value)
    {
        var length = 0;
        while (index + length < text.Length && text[index + length] == value)
        {
            length++;
        }

        return length;
    }

    private static void Blank(char[] result, int start, int end)
    {
        for (var position = start; position < end && position < result.Length; position++)
        {
            if (result[position] is not ('\r' or '\n'))
            {
                result[position] = ' ';
            }
        }
    }
}
