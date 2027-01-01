using System.Text;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

// Reads a reply one character at a time, as far as it has the shape that can be shown early: text
// or refusal as decoded text, tool calls as raw argument JSON. Any other shape ends it quietly.
internal sealed class StreamProjection(Func<string, string, ToolEnvelopeException> reject)
{
    private const string TextName = "text";
    private const string ToolCallsName = "tool_calls";
    private const string RefusalName = "refusal";
    private const string EscapeLetters = "\"\\/bfnrt";
    private const string EscapedCharacters = "\"\\/\b\f\n\r\t";

    // One step a token. A punctuation mark is that character, '"' with a name is that string,
    // '"' alone is any string (the first one is the root name), and "{}" is an object copied as is.
    private static readonly string[] Steps =
    [
        "{", "\"", ":",
        "[", "{", "\"name", ":", "\"", ",", "\"arguments", ":", "{}", "}", "]", "}",
    ];

    private const int RootName = 1;
    private const int RootValue = 3;
    private const int CallStart = 4;
    private const int CallsEnd = 13;

    private static readonly int LongestRootName =
        new[] { TextName, ToolCallsName, RefusalName }.Max(name => name.Length);

    private readonly StringBuilder _name = new();
    private readonly StringBuilder _output = new();
    private readonly List<ToolEnvelopeStreamUpdate> _updates = [];
    private int _step;
    private bool _ended;
    private string? _textProperty;
    private bool _inName;
    private bool _inText;
    private bool _escaped;
    private int _unicodeDigits;
    private int _unicodeValue;
    private char? _pendingHighSurrogate;
    private int _callIndex;
    private int _argumentDepth;
    private bool _inArgumentString;

    internal IReadOnlyList<ToolEnvelopeStreamUpdate> Feed(string fragment)
    {
        if (_ended)
            return [];

        foreach (var character in fragment)
        {
            if (!Read(character))
            {
                _ended = true;
                break;
            }
        }

        Flush();
        var updates = _updates.ToArray();
        _updates.Clear();
        return updates;
    }

    private bool Read(char character)
    {
        if (_inText)
            return ReadText(character);
        if (_argumentDepth > 0)
            return CopyArguments(character);
        if (_inName)
            return ReadName(character);
        if (character is ' ' or '\t' or '\r' or '\n')
            return true;
        if (_step == RootValue && _textProperty is not null)
            return _inText = character == '"';
        if (_step == CallsEnd && character == ',')
        {
            _callIndex++;
            _step = CallStart;
            return true;
        }

        var step = Steps[_step];
        if (character != step[0])
            return false;
        if (character == '"')
        {
            _name.Clear();
            _inName = true;
            return true;
        }

        if (step == "{}")
            return CopyArguments(character);

        return ++_step < Steps.Length;
    }

    // Names are compared as written, without decoding escapes.
    private bool ReadName(char character)
    {
        if (character == '\\' || JsonStringUnicode.IsControlCharacter(character))
            return false;

        var isRoot = _step == RootName;
        var expected = Steps[_step].AsSpan(1);
        if (character != '"')
        {
            if (!isRoot && expected.IsEmpty)
                return true;
            _name.Append(character);
            // No longer name is one of the three, so the rest of it need not be read.
            return _name.Length <= LongestRootName;
        }

        _inName = false;
        _step++;
        if (!isRoot)
            return expected.IsEmpty || _name.Equals(expected);

        var name = _name.ToString();
        _textProperty = name is TextName or RefusalName ? name : null;
        return _textProperty is not null || name == ToolCallsName;
    }

    private bool ReadText(char character)
    {
        if (_unicodeDigits > 0)
        {
            if (!char.IsAsciiHexDigit(character))
                throw Reject("A Unicode escape contains a non-hexadecimal character.");

            _unicodeValue = (_unicodeValue << 4) | Uri.FromHex(character);
            if (--_unicodeDigits == 0)
                AppendUnicode((char)_unicodeValue);
        }
        else if (_escaped)
        {
            _escaped = false;
            if (character == 'u')
            {
                _unicodeDigits = JsonStringUnicode.UnicodeEscapeDigits;
                _unicodeValue = 0;
                return true;
            }

            var letter = EscapeLetters.IndexOf(character);
            if (letter < 0)
                throw Reject($"Unknown JSON escape '\\{character}'.");

            AppendUnicode(EscapedCharacters[letter]);
        }
        else if (character == '\\')
        {
            _escaped = true;
        }
        else if (character == '"')
        {
            if (_pendingHighSurrogate is not null)
                throw Reject("A Unicode high surrogate is missing its low surrogate.");

            // The rest is left to completion.
            return false;
        }
        else
        {
            if (JsonStringUnicode.IsControlCharacter(character))
                throw Reject("A JSON string contains an unescaped control character.");

            AppendUnicode(character);
        }

        return true;
    }

    private void AppendUnicode(char character)
    {
        if (char.IsHighSurrogate(character))
        {
            if (_pendingHighSurrogate is not null)
                throw Reject("Two Unicode high surrogates occur without a low surrogate.");

            _pendingHighSurrogate = character;
            return;
        }

        if (char.IsLowSurrogate(character))
        {
            if (_pendingHighSurrogate is null)
                throw Reject("A Unicode low surrogate occurs without a high surrogate.");

            _output.Append(_pendingHighSurrogate.Value).Append(character);
            _pendingHighSurrogate = null;
            return;
        }

        if (_pendingHighSurrogate is not null)
            throw Reject("A Unicode high surrogate is missing its low surrogate.");

        _output.Append(character);
    }

    private ToolEnvelopeException Reject(string message) => reject(message, "/" + _textProperty);

    private bool CopyArguments(char character)
    {
        _output.Append(character);
        if (_inArgumentString)
        {
            if (_escaped)
                _escaped = false;
            else if (character == '\\')
                _escaped = true;
            else if (character == '"')
                _inArgumentString = false;
        }
        else if (character == '"')
        {
            _inArgumentString = true;
        }
        else if (character is '{' or '[')
        {
            _argumentDepth++;
        }
        else if (character is '}' or ']' && --_argumentDepth == 0)
        {
            Flush();
            _step++;
        }

        return true;
    }

    // One update for what this fragment added to the text, or to the arguments of one call.
    private void Flush()
    {
        if (_output.Length == 0)
            return;

        var delta = _output.ToString();
        _updates.Add(_textProperty switch
        {
            TextName => new ToolEnvelopeStreamUpdate.AssistantTextDelta(delta),
            RefusalName => new ToolEnvelopeStreamUpdate.RefusalDelta(delta),
            _ => new ToolEnvelopeStreamUpdate.ToolArgumentsDelta(_callIndex, delta),
        });
        _output.Clear();
    }
}
