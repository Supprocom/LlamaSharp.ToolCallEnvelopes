using System.Buffers;
using System.Globalization;
using System.Text;

namespace LlamaSharp.ToolCallEnvelopes;

/// <summary>
/// Keeps quoted data from spelling a string that the loaded model's vocabulary
/// reads as one special token. The first character of each such string is
/// written as a \uXXXX escape.
/// </summary>
internal sealed class SpecialTokenEscaper
{
    private readonly SearchValues<string>? _tokens;

    private SpecialTokenEscaper(SearchValues<string>? tokens) => _tokens = tokens;

    public static SpecialTokenEscaper Create(IReadOnlyList<string> tokens, string paramName)
    {
        ArgumentNullException.ThrowIfNull(tokens, paramName);

        var kept = new List<string>(tokens.Count);
        foreach (var token in tokens)
        {
            if (token is null)
                throw new ArgumentException("Special tokens cannot contain a null entry.", paramName);
            if (token.Length > 0)
                kept.Add(token);
        }

        return new SpecialTokenEscaper(
            kept.Count == 0 ? null : SearchValues.Create(kept.ToArray(), StringComparison.Ordinal));
    }

    /// <summary>For plain text. Returns the same string when nothing matches.</summary>
    public string InText(string text)
    {
        var match = Next(text, 0);
        if (match < 0)
            return text;

        var escaped = new StringBuilder(text.Length);
        var copied = 0;
        while (match >= 0)
        {
            escaped.Append(text, copied, match - copied);
            copied = match + AppendEscape(escaped, text, match);
            // From the very next character, so that overlaps are found.
            match = Next(text, copied);
        }

        return escaped.Append(text, copied, text.Length - copied).ToString();
    }

    /// <summary>
    /// For serialized JSON. Only characters inside strings are rewritten, so
    /// the value read back is the same.
    /// </summary>
    public string InJson(string json)
    {
        var match = Next(json, 0);
        if (match < 0)
            return json;

        var escaped = new StringBuilder(json.Length);
        var copied = 0;
        var inString = false;
        var index = 0;
        while (index < json.Length && match >= 0)
        {
            if (match < index)
            {
                match = Next(json, index);
                continue;
            }

            var character = json[index];
            var length = 1;
            if (!inString)
            {
                inString = character == '"';
            }
            else if (character == '\\')
            {
                // An escape is one unit: \n is two characters, \uXXXX six.
                length = index + 1 < json.Length && json[index + 1] == 'u' ? 6 : 2;
            }
            else if (character == '"')
            {
                inString = false;
            }
            else if (match == index)
            {
                escaped.Append(json, copied, index - copied);
                length = AppendEscape(escaped, json, index);
                copied = index + length;
            }

            index += length;
        }

        return escaped.Append(json, copied, json.Length - copied).ToString();
    }

    private int Next(string text, int start)
    {
        if (_tokens is null)
            return -1;

        var found = text.AsSpan(start).IndexOfAny(_tokens);
        return found < 0 ? -1 : start + found;
    }

    // Writes the character at the index, or both halves of a surrogate pair,
    // and returns how many were written.
    private static int AppendEscape(StringBuilder target, string text, int index)
    {
        var length = char.IsSurrogatePair(text, index) ? 2 : 1;
        for (var i = 0; i < length; i++)
            target.Append("\\u").Append(((int)text[index + i]).ToString("X4", CultureInfo.InvariantCulture));
        return length;
    }
}
