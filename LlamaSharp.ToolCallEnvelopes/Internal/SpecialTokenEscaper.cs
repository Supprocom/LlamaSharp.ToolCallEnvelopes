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

    internal string InText(string text) => Escape(text, insideStringsOnly: false, text.Length);

    // For JSON text, or lines of plain text whose quotes all belong to serialized strings. Only
    // characters inside a string are written as escapes and no escape is cut, so every value
    // stays equal.
    internal string InJson(string text) => Escape(text, insideStringsOnly: true, text.Length);

    // The same two for data that fixed text follows: a token that starts in the data and runs on
    // into that text is found too. Both return the data and the text after it.
    internal string InTextBefore(string data, string after) =>
        Escape(data + after, insideStringsOnly: false, data.Length);

    internal string InJsonBefore(string data, string after) =>
        Escape(data + after, insideStringsOnly: true, data.Length);

    // Only a token that starts before dataEnd counts.
    private string Escape(string text, bool insideStringsOnly, int dataEnd)
    {
        var found = Find(text, 0);
        if (found < 0)
            return text;

        var output = new StringBuilder(text.Length);
        var copied = 0;
        var position = 0;
        var inString = false;
        for (; found >= 0 && found < dataEnd; found = Find(text, found + 1))
        {
            if (insideStringsOnly)
            {
                // Walks to the found place one character or one whole escape at a time.
                while (position < found)
                {
                    if (inString && text[position] == '\\')
                    {
                        position += text[position + 1] == 'u' ? 6 : 2;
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
