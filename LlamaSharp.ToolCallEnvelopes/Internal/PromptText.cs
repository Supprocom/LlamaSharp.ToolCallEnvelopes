using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

// Prompt text and the places in it that hold data. The text leaves only through For, so data
// cannot reach a prompt without the search for special tokens.
internal sealed class PromptText
{
    private readonly string _text;
    private readonly DataRegion[] _regions;

    private PromptText(string text, DataRegion[] regions)
    {
        _text = text;
        _regions = regions;
    }

    internal bool IsEmpty => _text.Length == 0;

    // The same instance each time no special token starts in the data.
    internal string For(SpecialTokenEscaper tokens) => tokens.Escape(_text, _regions);

    // Takes interpolated strings only: their literal parts are the package's own words, and
    // each hole is data of a type that says how it is written.
    internal sealed class Writer
    {
        private readonly StringBuilder _text = new();
        private readonly List<DataRegion> _regions = [];

        internal int Length => _text.Length;

        // The handler has written everything by the time this is entered.
        internal void Write([InterpolatedStringHandlerArgument("")] ref Handler text)
        {
        }

        internal PromptText Finish() => new(_text.ToString(), _regions.ToArray());

        private void Data(string value, bool isJson)
        {
            _regions.Add(new DataRegion(_text.Length, value.Length, isJson));
            _text.Append(value);
        }

        [InterpolatedStringHandler]
        internal readonly ref struct Handler
        {
            private readonly Writer _writer;

            public Handler(int literalLength, int formattedCount, Writer writer) =>
                _writer = writer;

            public void AppendLiteral(string value) => _writer._text.Append(value);

            // Data as a JSON string, quotes included.
            public void AppendFormatted(string value) =>
                _writer.Data(
                    CanonicalJson.SerializeString(
                        JsonStringUnicode.ShowUnpairedSurrogates(value)),
                    isJson: true);

            public void AppendFormatted(int value) => _writer._text.Append(value);

            public void AppendFormatted(JsonElement value) =>
                _writer.Data(CanonicalJson.SerializeValue(value), isJson: true);

            // Escaped, so that an enum value such as "<|im_end|>" never stands in the prompt as
            // the model's own token. The caller may not have named the tokens, so every "<" is
            // escaped. The grammar allows both spellings.
            public void AppendFormatted(SchemaLiteral value) =>
                _writer.Data(CanonicalJson.EscapeForPrompt(value.Json), isJson: true);

            public void AppendFormatted(PlainData value) =>
                _writer.Data(CanonicalJson.EscapeForPrompt(value.Text), isJson: false);

            public void AppendFormatted(CallerText value) => _writer._text.Append(value.Text);

            public void AppendFormatted(SchemaKind value) =>
                _writer._text.Append(SchemaKinds.JsonName(value));

            public void AppendFormatted(ToolEnvelopeErrorCode value) =>
                _writer._text.Append(value.ToString());

            public void AppendFormatted(SchemaPath value)
            {
                _writer._text.Append('$');
                foreach (var name in value.Names)
                {
                    _writer._text.Append('[');
                    if (name is not null)
                        AppendFormatted(name);
                    _writer._text.Append(']');
                }
            }

            public void AppendFormatted(PromptText value)
            {
                var start = _writer._text.Length;
                foreach (var region in value._regions)
                    _writer._regions.Add(region with { Start = start + region.Start });
                _writer._text.Append(value._text);
            }
        }
    }
}

// A part of a prompt that holds data. In a JSON part only characters inside strings are escaped.
internal readonly record struct DataRegion(int Start, int Length, bool IsJson);

// A schema's const, enum value or bound, as the schema spells it.
internal readonly record struct SchemaLiteral(string Json);

// Text of the reply that is quoted outside JSON.
internal readonly record struct PlainData(string Text);

// The application's own system prompt or user text, which stays as written.
internal readonly record struct CallerText(string Text);

// Where the catalog walk stands: a property name for each object and null for array items.
internal sealed class SchemaPath
{
    private readonly List<string?> _names = [];

    internal IReadOnlyList<string?> Names => _names;

    internal void Push(string? name) => _names.Add(name);

    internal void Pop() => _names.RemoveAt(_names.Count - 1);
}
