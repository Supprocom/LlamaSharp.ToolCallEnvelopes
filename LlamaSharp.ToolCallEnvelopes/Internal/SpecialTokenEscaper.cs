using System.Buffers;
using System.Text;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

// Breaks every place where a special token of the model starts by writing that character as a
// \uXXXX escape. One search looks for all tokens at once. Both methods return the given
// instance when no token occurs.
internal sealed class SpecialTokenEscaper
{
    private readonly SearchValues<string>? _tokens;

    internal SpecialTokenEscaper(IReadOnlyList<string> tokens)
    {
        if (tokens.Count > 0)
            _tokens = SearchValues.Create(tokens.ToArray(), StringComparison.Ordinal);
    }

    // For messages made outside a plan, which has the tokens.
    internal static SpecialTokenEscaper None { get; } = new([]);

    internal string InText(string text) => Escape(text, insideStringsOnly: false);

    // For JSON text, or lines of plain text whose quotes all belong to serialized strings. Only
    // characters inside a string are written as escapes and no escape is cut, so every value
    // stays equal.
    internal string InJson(string text) => Escape(text, insideStringsOnly: true);

    // A token is searched for in the whole text and counts where it starts inside data. The
    // same instance when none does.
    internal string Escape(string text, ReadOnlySpan<DataRegion> regions)
    {
        var found = Find(text, 0);
        if (found < 0)
            return text;

        var output = new StringBuilder(text.Length);
        var copied = 0;
        var current = 0;
        var walked = -1;
        var position = 0;
        var inString = false;
        for (; found >= 0; found = Find(text, found + 1))
        {
            while (current < regions.Length
                   && regions[current].Start + regions[current].Length <= found)
            {
                current++;
            }

            if (current == regions.Length)
                break;

            var region = regions[current];
            if (found < region.Start || found < copied)
                continue;

            if (region.IsJson)
            {
                if (walked != current)
                {
                    walked = current;
                    position = region.Start;
                    inString = false;
                }

                // Walks to the found place one character or one whole escape at a time.
                while (position < found)
                {
                    if (inString && text[position] == '\\')
                    {
                        position += text[position + 1] == 'u'
                            ? JsonStringUnicode.UnicodeEscapeLength
                            : 2;
                        continue;
                    }

                    if (text[position] == '"')
                        inString = !inString;
                    position++;
                }

                if (position != found || !inString || text[found] is '"' or '\\')
                    continue;
            }

            var width = char.IsSurrogatePair(text, found) ? 2 : 1;
            output.Append(text, copied, found - copied);
            for (var index = found; index < found + width; index++)
                output.Append($"\\u{(int)text[index]:X4}");
            copied = found + width;
            position = copied;
        }

        return copied == 0
            ? text
            : output.Append(text, copied, text.Length - copied).ToString();
    }

    private string Escape(string text, bool insideStringsOnly)
    {
        var found = Find(text, 0);
        if (found < 0)
            return text;

        var output = new StringBuilder(text.Length);
        var copied = 0;
        var position = 0;
        var inString = false;
        for (; found >= 0; found = Find(text, found + 1))
        {
            if (insideStringsOnly)
            {
                // Walks to the found place one character or one whole escape at a time.
                while (position < found)
                {
                    if (inString && text[position] == '\\')
                    {
                        position += text[position + 1] == 'u'
                            ? JsonStringUnicode.UnicodeEscapeLength
                            : 2;
                        continue;
                    }

                    if (text[position] == '"')
                        inString = !inString;
                    position++;
                }

                if (position != found || !inString || text[found] is '"' or '\\')
                    continue;
            }
            else if (found < copied)
            {
                continue;
            }

            var width = char.IsSurrogatePair(text, found) ? 2 : 1;
            output.Append(text, copied, found - copied);
            for (var index = found; index < found + width; index++)
                output.Append($"\\u{(int)text[index]:X4}");
            copied = found + width;
            position = copied;
        }

        return copied == 0
            ? text
            : output.Append(text, copied, text.Length - copied).ToString();
    }

    private int Find(string text, int start)
    {
        if (_tokens is null)
            return -1;

        var found = text.AsSpan(start).IndexOfAny(_tokens);
        return found < 0 ? -1 : start + found;
    }
}
