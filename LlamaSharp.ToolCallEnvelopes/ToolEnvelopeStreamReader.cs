using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using LlamaSharp.ToolCallEnvelopes.Internal;

namespace LlamaSharp.ToolCallEnvelopes;

/// <summary>
/// A single-use, bounded stream reader. Updates remain provisional until completion succeeds.
/// </summary>
public sealed class ToolEnvelopeStreamReader
{
    private const string TextName = "text";
    private const string ToolCallsName = "tool_calls";
    private const string RefusalName = "refusal";

    private static readonly int LongestRootName =
        new[] { TextName, ToolCallsName, RefusalName }.Max(name => name.Length);

    private readonly ToolEnvelopeTurn _turn;
    private readonly StringBuilder _raw = new();
    private ProjectionKind _projection;
    private int _stringIndex;
    private bool _stringEscaped;
    private int _unicodeDigits;
    private int _unicodeValue;
    private char? _pendingHighSurrogate;
    private CanonicalToolProjection? _toolProjection;
    private ReaderState _state;
    private ToolEnvelopeError? _terminalError;
    private bool _completionInvoked;

    internal ToolEnvelopeStreamReader(ToolEnvelopeTurn turn) => _turn = turn;

    internal string RawOutput => _raw.ToString();

    /// <summary>
    /// Feeds one model fragment and returns coalesced provisional updates for that fragment.
    /// </summary>
    public IReadOnlyList<ToolEnvelopeStreamUpdate> Feed(string fragment)
    {
        Guard.NotNull(
            fragment,
            nameof(fragment),
            "A model stream fragment cannot be null. Yield non-null newly generated text; an empty "
            + "string is accepted when the adapter cannot avoid an empty fragment.");
        EnsureOpen();
        if (fragment.Length == 0)
            return Array.Empty<ToolEnvelopeStreamUpdate>();

        if (_raw.Length + fragment.Length > _turn.Plan.Options.Limits.MaxEnvelopeCharacters)
        {
            throw Reject(_turn.Plan.Error(
                ToolEnvelopeErrorCode.OutputTooLarge,
                $"Expected at most {_turn.Plan.Options.Limits.MaxEnvelopeCharacters} accumulated "
                + $"response characters, but this fragment would raise the total from {_raw.Length} "
                + $"to {_raw.Length + fragment.Length}.",
                string.Empty,
                PreviewRaw(fragment)));
        }

        _raw.Append(fragment);
        // Detection reads the whole buffer, and whitespace alone decides nothing: the next other
        // character has all of it read again.
        if (_projection == ProjectionKind.Unknown && fragment.AsSpan().ContainsAnyExcept(" \t\r\n"))
        {
            var detection = DetectProjection(_raw);
            _projection = detection.Kind;
            _stringIndex = detection.ValueStart;
            if (_projection == ProjectionKind.ToolCalls)
            {
                _toolProjection = new CanonicalToolProjection();
                return _toolProjection.Feed(_raw.ToString());
            }
        }
        else if (_toolProjection is not null)
        {
            return _toolProjection.Feed(fragment);
        }

        return _projection switch
        {
            ProjectionKind.Text => FeedString(isRefusal: false),
            ProjectionKind.Refusal => FeedString(isRefusal: true),
            _ => Array.Empty<ToolEnvelopeStreamUpdate>(),
        };
    }

    /// <summary>Completes, parses, and validates the accumulated model response.</summary>
    public ToolEnvelopeOutcome Complete()
    {
        if (TryComplete(out var outcome, out var error))
            return outcome;
        throw new ToolEnvelopeException(error);
    }

    /// <summary>Attempts to complete, parse, and validate the accumulated response.</summary>
    public bool TryComplete(
        [NotNullWhen(true)] out ToolEnvelopeOutcome? outcome,
        [NotNullWhen(false)] out ToolEnvelopeError? error)
    {
        if (_completionInvoked)
        {
            throw new InvalidOperationException(
                "Complete or TryComplete has already been called for this single-use stream reader. "
                + "Retain the first returned outcome or error; create a new reader from the same "
                + "ToolEnvelopeTurn for a separate model attempt.");
        }
        _completionInvoked = true;
        if (_terminalError is { } terminal)
        {
            outcome = null;
            error = terminal;
            return false;
        }

        var raw = _raw.ToString();
        if (_turn.TryParse(raw, out outcome, out error))
        {
            _state = ReaderState.Completed;
            return true;
        }

        Reject(error);
        return false;
    }

    private IReadOnlyList<ToolEnvelopeStreamUpdate> FeedString(bool isRefusal)
    {
        if (_stringIndex < 0 || _stringIndex >= _raw.Length)
            return Array.Empty<ToolEnvelopeStreamUpdate>();

        var decoded = new StringBuilder();
        while (_stringIndex < _raw.Length)
        {
            var character = _raw[_stringIndex++];
            if (_unicodeDigits > 0)
            {
                if (!TryHex(character, out var value))
                {
                    throw RejectMalformedString(
                        "A Unicode escape contains a non-hexadecimal character.");
                }

                _unicodeValue = (_unicodeValue << 4) | value;
                _unicodeDigits--;
                if (_unicodeDigits == 0)
                    AppendUnicode(decoded, (char)_unicodeValue);
                continue;
            }

            if (_stringEscaped)
            {
                _stringEscaped = false;
                switch (character)
                {
                    case '"': AppendUnicode(decoded, '"'); break;
                    case '\\': AppendUnicode(decoded, '\\'); break;
                    case '/': AppendUnicode(decoded, '/'); break;
                    case 'b': AppendUnicode(decoded, '\b'); break;
                    case 'f': AppendUnicode(decoded, '\f'); break;
                    case 'n': AppendUnicode(decoded, '\n'); break;
                    case 'r': AppendUnicode(decoded, '\r'); break;
                    case 't': AppendUnicode(decoded, '\t'); break;
                    case 'u':
                        _unicodeDigits = 4;
                        _unicodeValue = 0;
                        break;
                    default:
                        throw RejectMalformedString($"Unknown JSON escape '\\{character}'.");
                }

                continue;
            }

            if (character == '\\')
            {
                _stringEscaped = true;
                continue;
            }

            if (character == '"')
            {
                if (_pendingHighSurrogate is not null)
                {
                    throw RejectMalformedString(
                        "A Unicode high surrogate is missing its low surrogate.");
                }

                _projection = ProjectionKind.Finished;
                break;
            }

            if (character < 0x20)
            {
                throw RejectMalformedString(
                    "A JSON string contains an unescaped control character.");
            }

            if (_pendingHighSurrogate is not null || char.IsSurrogate(character))
                AppendUnicode(decoded, character);
            else
                decoded.Append(character);
        }

        if (decoded.Length == 0)
            return Array.Empty<ToolEnvelopeStreamUpdate>();

        return isRefusal
            ? new ToolEnvelopeStreamUpdate[]
            {
                new ToolEnvelopeStreamUpdate.RefusalDelta(decoded.ToString()),
            }
            : new ToolEnvelopeStreamUpdate[]
            {
                new ToolEnvelopeStreamUpdate.AssistantTextDelta(decoded.ToString()),
            };
    }

    private void AppendUnicode(StringBuilder output, char character)
    {
        if (char.IsHighSurrogate(character))
        {
            if (_pendingHighSurrogate is not null)
            {
                throw RejectMalformedString(
                    "Two Unicode high surrogates occur without a low surrogate.");
            }

            _pendingHighSurrogate = character;
            return;
        }

        if (char.IsLowSurrogate(character))
        {
            if (_pendingHighSurrogate is null)
            {
                throw RejectMalformedString(
                    "A Unicode low surrogate occurs without a high surrogate.");
            }

            output.Append(_pendingHighSurrogate.Value).Append(character);
            _pendingHighSurrogate = null;
            return;
        }

        if (_pendingHighSurrogate is not null)
        {
            throw RejectMalformedString("A Unicode high surrogate is missing its low surrogate.");
        }

        output.Append(character);
    }

    private ToolEnvelopeException RejectMalformedString(string message) =>
        Reject(_turn.Plan.Error(
            ToolEnvelopeErrorCode.MalformedJson,
            message,
            _projection == ProjectionKind.Text ? "/text" : "/refusal",
            PreviewRaw()));

    private string PreviewRaw(string suffix = "")
    {
        var maximum = _turn.Plan.Options.Limits.MaxDiagnosticPreviewCharacters;
        var preview = new StringBuilder(Math.Min(maximum, _raw.Length + suffix.Length));
        for (var index = 0; index < _raw.Length && preview.Length < maximum; index++)
            preview.Append(_raw[index]);
        for (var index = 0; index < suffix.Length && preview.Length < maximum; index++)
            preview.Append(suffix[index]);

        // Never end on the high half of a surrogate pair whose low half was cut off.
        var next = preview.Length < _raw.Length + suffix.Length
            ? preview.Length < _raw.Length
                ? _raw[preview.Length]
                : suffix[preview.Length - _raw.Length]
            : '\0';
        if (preview.Length > 0
            && char.IsHighSurrogate(preview[^1])
            && char.IsLowSurrogate(next))
        {
            preview.Length--;
        }

        return preview.ToString();
    }

    private ToolEnvelopeException Reject(ToolEnvelopeError error)
    {
        _state = ReaderState.Rejected;
        _terminalError = error;
        return new ToolEnvelopeException(error);
    }

    private void EnsureOpen()
    {
        if (_state != ReaderState.Open)
        {
            throw new InvalidOperationException(
                _state == ReaderState.Completed
                    ? "This single-use stream reader already completed successfully, so it cannot "
                      + "accept another model fragment. Create a new reader for a separate attempt."
                    : "This single-use stream reader already rejected the response, so it cannot "
                      + "accept another model fragment. Inspect the original ToolEnvelopeError and "
                      + "retry through a new turn or reader with bounded backpressure.");
        }
    }

    private static ProjectionDetection DetectProjection(StringBuilder raw)
    {
        var index = 0;
        SkipWhitespace(raw, ref index);
        if (index >= raw.Length)
            return ProjectionDetection.Incomplete;
        if (raw[index++] != '{')
            return ProjectionDetection.Unsupported;
        SkipWhitespace(raw, ref index);
        if (!TryReadSimpleString(raw, ref index, out var property, out var complete) || !complete)
            return complete ? ProjectionDetection.Unsupported : ProjectionDetection.Incomplete;
        SkipWhitespace(raw, ref index);
        if (index >= raw.Length)
            return ProjectionDetection.Incomplete;
        if (raw[index++] != ':')
            return ProjectionDetection.Unsupported;
        SkipWhitespace(raw, ref index);

        if (property == ToolCallsName)
            return new ProjectionDetection(ProjectionKind.ToolCalls, -1);
        if (property is not (TextName or RefusalName))
            return ProjectionDetection.Unsupported;
        if (index >= raw.Length)
            return ProjectionDetection.Incomplete;
        if (raw[index] != '"')
            return ProjectionDetection.Unsupported;

        return new ProjectionDetection(
            property == TextName ? ProjectionKind.Text : ProjectionKind.Refusal,
            index + 1);
    }

    private static bool TryReadSimpleString(
        StringBuilder raw,
        ref int index,
        out string value,
        out bool complete)
    {
        value = string.Empty;
        complete = false;
        if (index >= raw.Length)
            return false;
        if (raw[index++] != '"')
        {
            complete = true;
            return false;
        }

        var text = new StringBuilder();
        while (index < raw.Length)
        {
            var character = raw[index++];
            if (character == '"')
            {
                value = text.ToString();
                complete = true;
                return true;
            }

            if (character == '\\' || character < 0x20)
            {
                complete = true;
                return false;
            }

            text.Append(character);
            // No longer name is one of the three, so the rest of it need not be read.
            if (text.Length > LongestRootName)
            {
                complete = true;
                return false;
            }
        }

        return false;
    }

    private static void SkipWhitespace(StringBuilder raw, ref int index)
    {
        while (index < raw.Length && raw[index] is ' ' or '\t' or '\r' or '\n')
            index++;
    }

    private static bool TryHex(char character, out int value)
    {
        value = character switch
        {
            >= '0' and <= '9' => character - '0',
            >= 'a' and <= 'f' => character - 'a' + 10,
            >= 'A' and <= 'F' => character - 'A' + 10,
            _ => -1,
        };
        return value >= 0;
    }

    private enum ProjectionKind
    {
        Unknown,
        Text,
        Refusal,
        ToolCalls,
        Unsupported,
        Finished,
    }

    private enum ReaderState
    {
        Open,
        Completed,
        Rejected,
    }

    private readonly record struct ProjectionDetection(ProjectionKind Kind, int ValueStart)
    {
        internal static ProjectionDetection Incomplete { get; } = new(ProjectionKind.Unknown, -1);
        internal static ProjectionDetection Unsupported { get; } = new(ProjectionKind.Unsupported, -1);
    }

}
