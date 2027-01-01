using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

// Reads one reply. A method returns null after it has kept the error.
internal sealed class ToolEnvelopeParser(ToolEnvelopeTurn turn, string output)
{
    private ToolEnvelopeError? _error;

    private ToolEnvelopePlan Plan => turn.Plan;

    private bool RequiresCalls =>
        turn.Choice.Kind is ToolChoiceKind.Required or ToolChoiceKind.Named;

    internal static bool TryParse(
        ToolEnvelopeTurn turn,
        string output,
        [NotNullWhen(true)] out ToolEnvelopeOutcome? outcome,
        [NotNullWhen(false)] out ToolEnvelopeError? error)
    {
        var reply = new ToolEnvelopeParser(turn, output);
        outcome = reply.Read();
        if (outcome is not null)
        {
            error = null;
            return true;
        }

        error = reply._error
            ?? throw new UnreachableException("A reply without an outcome has an error.");
        return false;
    }

    private ToolEnvelopeOutcome? Reject(
        ToolEnvelopeErrorCode code,
        string problem,
        string pointer = "")
    {
        _error = Plan.Error(code, problem, pointer, output);
        return null;
    }

    private ToolEnvelopeOutcome? Read()
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return Reject(
                ToolEnvelopeErrorCode.EmptyOutput,
                $"Expected one complete JSON object, but the model returned "
                + $"{(output.Length == 0 ? "no characters" : "only whitespace")}.");
        }

        var limits = Plan.Options.Limits;
        if (output.Length > limits.MaxEnvelopeCharacters)
        {
            return Reject(
                ToolEnvelopeErrorCode.OutputTooLarge,
                $"Expected at most {limits.MaxEnvelopeCharacters} response characters, "
                + $"but the model returned {output.Length}.");
        }

        if (!JsonStringUnicode.TryValidateResponse(output, out var responseProblem))
            return Reject(ToolEnvelopeErrorCode.MalformedJson, responseProblem);

        var maximumDepth = limits.MaxSchemaDepth;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(output, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = maximumDepth > int.MaxValue - 8 ? int.MaxValue : maximumDepth + 8,
            });
        }
        catch (JsonException exception)
        {
            return Reject(
                ToolEnvelopeErrorCode.MalformedJson,
                $"The model output is not one complete JSON value: {exception.Message}");
        }

        using (document)
            return ReadRoot(document.RootElement);
    }

    private ToolEnvelopeOutcome? ReadRoot(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return Reject(
                ToolEnvelopeErrorCode.ExpectedObject,
                $"Expected one JSON object at the response root, but the model returned "
                + $"{Describe(root)}.");
        }

        var properties = root.EnumerateObject().ToArray();
        if (!CheckUnique(properties, string.Empty))
            return null;
        // UGG override: UGG7001
        // Why: a reply holds exactly one root field.
        if (properties.Length != 1)
        {
            var observed = properties.Length == 0
                ? "no fields"
                : $"{properties.Length} fields ({string.Join(", ", properties.Select(
                    property => $"'{property.Name}'"))})";
            return Reject(
                ToolEnvelopeErrorCode.UnknownProperty,
                $"Expected exactly one root field named 'text', 'tool_calls', or 'refusal', "
                + $"but the model returned {observed}.");
        }

        var property = properties[0];
        return property.Name switch
        {
            "text" => RequiresCalls
                ? Reject(
                    ToolEnvelopeErrorCode.ToolCallsRequired,
                    "This turn requires the 'tool_calls' branch, but the model returned the "
                    + "'text' branch.",
                    "/text")
                : ReadText(
                    property.Name,
                    property.Value,
                    ToolEnvelopeErrorCode.EmptyText,
                    ToolEnvelopeErrorCode.TextTooLarge,
                    Plan.Options.Limits.MaxFinalTextCharacters,
                    text => new ToolEnvelopeOutcome.AssistantMessage(text)),
            "tool_calls" => ReadCalls(property.Value),
            "refusal" => !Plan.Options.AllowRefusal || RequiresCalls
                ? Reject(
                    ToolEnvelopeErrorCode.RefusalNotAllowed,
                    "This turn does not permit the 'refusal' branch, but the model returned it.",
                    "/refusal")
                : ReadText(
                    property.Name,
                    property.Value,
                    ToolEnvelopeErrorCode.EmptyRefusal,
                    ToolEnvelopeErrorCode.RefusalTooLarge,
                    Plan.Options.Limits.MaxRefusalCharacters,
                    refusal => new ToolEnvelopeOutcome.Refusal(refusal)),
            _ => Reject(
                ToolEnvelopeErrorCode.UnknownProperty,
                $"Envelope property '{property.Name}' is not allowed.",
                $"/{JsonPointers.Escape(property.Name)}"),
        };
    }

    // The 'text' and 'refusal' branches: one string that is not blank and not too long.
    private ToolEnvelopeOutcome? ReadText(
        string name,
        JsonElement value,
        ToolEnvelopeErrorCode emptyCode,
        ToolEnvelopeErrorCode tooLargeCode,
        int limit,
        Func<string, ToolEnvelopeOutcome> create)
    {
        var pointer = $"/{name}";
        if (value.ValueKind != JsonValueKind.String)
        {
            return Reject(
                ToolEnvelopeErrorCode.InvalidPropertyType,
                $"Expected '{name}' to be a JSON string, but the model returned "
                + $"{Describe(value)}.",
                pointer);
        }

        if (!JsonStringUnicode.TryValidate(value, out var unicodeProblem))
            return Reject(ToolEnvelopeErrorCode.MalformedJson, unicodeProblem, pointer);

        var text = JsonStringUnicode.Text(value);
        if (string.IsNullOrWhiteSpace(text))
        {
            return Reject(
                emptyCode,
                $"Expected '{name}' to contain at least one non-whitespace character, but the "
                + $"model returned a {text.Length}-character blank string.",
                pointer);
        }

        var characters = text.EnumerateRunes().Count();
        if (characters > limit)
        {
            return Reject(
                tooLargeCode,
                $"Expected '{name}' to contain at most {limit} Unicode characters, but the model "
                + $"returned {characters}.",
                pointer);
        }

        return create(text);
    }

    private ToolEnvelopeOutcome? ReadCalls(JsonElement value)
    {
        if (turn.Choice.Kind == ToolChoiceKind.None || Plan.Tools.Count == 0)
        {
            return Reject(
                ToolEnvelopeErrorCode.ToolCallsNotAllowed,
                "This turn does not permit the 'tool_calls' branch, but the model returned it.",
                "/tool_calls");
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            return Reject(
                ToolEnvelopeErrorCode.InvalidPropertyType,
                $"Expected 'tool_calls' to be a JSON array, but the model returned "
                + $"{Describe(value)}.",
                "/tool_calls");
        }

        var count = value.GetArrayLength();
        if (count == 0)
        {
            return Reject(
                ToolEnvelopeErrorCode.EmptyToolCalls,
                "Expected 'tool_calls' to contain at least one call, but the model returned an "
                + "empty array.",
                "/tool_calls");
        }

        if (count > Plan.Options.MaxCallsPerTurn)
        {
            return Reject(
                ToolEnvelopeErrorCode.TooManyToolCalls,
                $"tool_calls contains {count} calls; the turn limit is "
                + $"{Plan.Options.MaxCallsPerTurn}.",
                "/tool_calls");
        }

        var calls = new List<ToolCall>(count);
        var index = 0;
        foreach (var callValue in value.EnumerateArray())
        {
            var callPointer = $"/tool_calls/{index}";
            if (callValue.ValueKind != JsonValueKind.Object)
            {
                return Reject(
                    ToolEnvelopeErrorCode.InvalidToolCall,
                    $"Expected this tool call to be a JSON object, but the model returned "
                    + $"{Describe(callValue)}.",
                    callPointer);
            }

            var properties = callValue.EnumerateObject().ToArray();
            if (!CheckUnique(properties, callPointer))
                return null;

            // UGG override: UGG7001
            // Why: a tool call holds exactly two fields, name and arguments.
            if (properties.Length != 2
                || properties.Any(property => property.Name is not ("name" or "arguments")))
            {
                return Reject(
                    ToolEnvelopeErrorCode.InvalidToolCall,
                    $"Expected exactly the fields 'name' and 'arguments', but the model returned "
                    + $"{properties.Length} field(s): {string.Join(", ", properties.Select(
                        property => $"'{property.Name}'"))}.",
                    callPointer);
            }

            var nameValue = properties.Single(property => property.Name == "name").Value;
            var arguments = properties.Single(property => property.Name == "arguments").Value;
            if (nameValue.ValueKind != JsonValueKind.String)
            {
                return Reject(
                    ToolEnvelopeErrorCode.InvalidPropertyType,
                    $"Expected the tool name to be a JSON string, but the model returned "
                    + $"{Describe(nameValue)}.",
                    $"{callPointer}/name");
            }

            if (!JsonStringUnicode.TryValidate(nameValue, out var nameProblem))
            {
                return Reject(
                    ToolEnvelopeErrorCode.MalformedJson,
                    nameProblem,
                    $"{callPointer}/name");
            }

            var name = JsonStringUnicode.Text(nameValue);

            if (turn.Choice.Kind == ToolChoiceKind.Named
                && !string.Equals(name, turn.Choice.ToolName, StringComparison.Ordinal))
            {
                return Reject(
                    ToolEnvelopeErrorCode.WrongTool,
                    $"This turn requires tool '{turn.Choice.ToolName}', not '{name}'.",
                    $"{callPointer}/name");
            }

            if (!Plan.ContainsTool(name))
            {
                return Reject(
                    ToolEnvelopeErrorCode.UnknownTool,
                    $"Tool '{name}' is not in this plan.",
                    $"{callPointer}/name");
            }

            if (!Plan.TryCreateCall(
                    index,
                    name,
                    arguments,
                    $"{callPointer}/arguments",
                    out var call,
                    out var error))
            {
                // The preview shows the whole reply, not only the arguments.
                _error = error with { PayloadPreview = Plan.CreateDiagnosticPreview(output) };
                return null;
            }

            calls.Add(call);
            index++;
        }

        return new ToolEnvelopeOutcome.ToolRequest(calls.AsReadOnly());
    }

    private bool CheckUnique(IReadOnlyList<JsonProperty> properties, string pointer)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in properties)
        {
            if (!JsonStringUnicode.TryValidateName(property, out var nameProblem))
            {
                Reject(ToolEnvelopeErrorCode.MalformedJson, nameProblem, pointer);
                return false;
            }

            if (!names.Add(property.Name))
            {
                Reject(
                    ToolEnvelopeErrorCode.DuplicateProperty,
                    $"Property '{property.Name}' is repeated.",
                    $"{pointer}/{JsonPointers.Escape(property.Name)}");
                return false;
            }
        }

        return true;
    }

    private static string Describe(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => "a JSON object",
        JsonValueKind.Array => "a JSON array",
        JsonValueKind.String => "a JSON string",
        JsonValueKind.Number => "a JSON number",
        JsonValueKind.True or JsonValueKind.False => "a JSON boolean",
        JsonValueKind.Null => "JSON null",
        _ => $"JSON token kind {value.ValueKind}",
    };
}
