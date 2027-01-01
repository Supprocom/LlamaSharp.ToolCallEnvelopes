using System.Diagnostics.CodeAnalysis;
using System.Text;
using LlamaSharp.ToolCallEnvelopes.Internal;

namespace LlamaSharp.ToolCallEnvelopes;

/// <summary>
/// A single-use, bounded stream reader. Updates remain provisional until completion succeeds.
/// </summary>
public sealed class ToolEnvelopeStreamReader
{
    private readonly ToolEnvelopeTurn _turn;
    private readonly StringBuilder _raw = new();
    private readonly StreamProjection _projection;
    private ReaderState _state;
    private ToolEnvelopeError? _terminalError;
    private bool _completionInvoked;

    internal ToolEnvelopeStreamReader(ToolEnvelopeTurn turn)
    {
        _turn = turn;
        _projection = new StreamProjection(RejectMalformedString);
    }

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
        var limits = _turn.Plan.Options.Limits;
        if (_raw.Length + fragment.Length > limits.MaxEnvelopeCharacters)
        {
            // The preview never shows more of the fragment than its own maximum.
            var shown = Math.Min(fragment.Length, limits.MaxDiagnosticPreviewCharacters);
            throw Reject(_turn.Plan.Error(
                ToolEnvelopeErrorCode.OutputTooLarge,
                $"Expected at most {limits.MaxEnvelopeCharacters} accumulated "
                + $"response characters, but this fragment would raise the total from {_raw.Length} "
                + $"to {_raw.Length + fragment.Length}.",
                string.Empty,
                _raw.ToString() + fragment[..shown]));
        }

        // The whole fragment goes in first, because an error's preview shows it.
        _raw.Append(fragment);
        return _projection.Feed(fragment);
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

    private ToolEnvelopeException RejectMalformedString(string message, string pointer) =>
        Reject(_turn.Plan.Error(
            ToolEnvelopeErrorCode.MalformedJson,
            message,
            pointer,
            _raw.ToString()));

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

    private enum ReaderState
    {
        Open,
        Completed,
        Rejected,
    }
}
