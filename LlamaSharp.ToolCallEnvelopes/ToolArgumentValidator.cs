using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Converter = LlamaSharp.ToolCallEnvelopes.LlamaSharpJsonSchemaConverter;

namespace LlamaSharp.ToolCallEnvelopes;

/// <summary>
/// Checks the arguments of one call against the tool's schema. It covers what
/// strict mode accepts, and reads each schema the way the grammar converter
/// does: whatever the grammar can write passes, and nothing else should.
/// </summary>
internal sealed class ToolArgumentValidator
{
    private readonly Converter.SchemaDefinitions _definitions;

    // Places in the arguments are numbered, so that a path is only written out
    // when there is a failure. Place 0 is the arguments object.
    private readonly List<(int Parent, string? Name, int Index)> _places = [(-1, null, -1)];
    private readonly Dictionary<(int Parent, string? Name, int Index), int> _placeIds = new();

    // Kept so that branches which refer to each other are not tried again and
    // again. Null while the answer is being worked out.
    private readonly Dictionary<(string Reference, int Place), bool?> _references = new();
    private readonly Dictionary<string, LlamaSharpPatternMatcher?> _patterns = new(StringComparer.Ordinal);
    private int _failedAt = -1;

    private readonly CancellationToken _cancellationToken;

    private ToolArgumentValidator(JsonElement root, CancellationToken cancellationToken)
    {
        _definitions = new Converter.SchemaDefinitions(root);
        _cancellationToken = cancellationToken;
    }

    /// <summary>
    /// On failure, <paramref name="path"/> leads from the arguments to the
    /// value that did not match.
    /// </summary>
    public static bool TryValidate(
        JsonElement schema,
        JsonElement arguments,
        out string path,
        CancellationToken cancellationToken = default)
    {
        var validator = new ToolArgumentValidator(schema, cancellationToken);
        if (validator.Matches(schema, arguments, 0))
        {
            path = string.Empty;
            return true;
        }

        path = validator.WritePath(validator._failedAt);
        return false;
    }

    private bool Matches(JsonElement schema, JsonElement value, int place)
    {
        var earlier = _failedAt;
        if (RuntimeHelpers.TryEnsureSufficientExecutionStack() && Check(schema, value, place))
        {
            // A branch that failed on the way to a match says nothing.
            _failedAt = earlier;
            return true;
        }

        return Fail(place);
    }

    // The first place recorded is the deepest one.
    private bool Fail(int place)
    {
        if (_failedAt < 0)
            _failedAt = place;
        return false;
    }

    private bool Check(JsonElement schema, JsonElement value, int place)
    {
        if (schema.ValueKind == JsonValueKind.True)
            return true;
        if (schema.ValueKind != JsonValueKind.Object)
            return false;

        if (schema.TryGetProperty("$ref", out var reference) && reference.ValueKind == JsonValueKind.String)
            return MatchesReference(reference.GetString()!, value, place);
        if (schema.TryGetProperty("const", out var constant))
            return JsonElement.DeepEquals(constant, value);
        if (schema.TryGetProperty("enum", out var values) && values.ValueKind == JsonValueKind.Array)
            return values.EnumerateArray().Any(entry => JsonElement.DeepEquals(entry, value));
        if ((schema.TryGetProperty("anyOf", out var branches) && branches.ValueKind == JsonValueKind.Array)
            || (schema.TryGetProperty("oneOf", out branches) && branches.ValueKind == JsonValueKind.Array))
        {
            return branches.EnumerateArray().Any(branch => Matches(branch, value, place));
        }

        if (schema.TryGetProperty("allOf", out var all) && all.ValueKind == JsonValueKind.Array)
        {
            var merged = Converter.TryMergeAllOf(all, string.Empty, _ => { });
            return merged.HasValue && Matches(merged.Value, value, place);
        }

        if (schema.TryGetProperty("type", out _))
        {
            return Converter.DeclaredTypes(schema)
                .Any(type => CheckType(schema, type, value, place));
        }

        return !Converter.IsUntypedObject(schema) || CheckObject(schema, value, place);
    }

    private bool CheckType(JsonElement schema, string type, JsonElement value, int place) =>
        type switch
        {
            "object" => CheckObject(schema, value, place),
            "array" => CheckArray(schema, value, place),
            "string" => CheckString(schema, value),
            "number" => value.ValueKind == JsonValueKind.Number,
            "integer" => CheckInteger(schema, value),
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "null" => value.ValueKind == JsonValueKind.Null,
            _ => false,
        };

    private bool MatchesReference(string reference, JsonElement value, int place)
    {
        var key = (reference, place);
        if (_references.TryGetValue(key, out var known))
            return known == true;

        _references[key] = null;
        var matches = _definitions.TryResolve(reference, out var target, out _)
                      && Matches(target, value, place);
        _references[key] = matches;
        return matches;
    }

    private bool CheckObject(JsonElement schema, JsonElement value, int place)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return false;

        var closed = false;
        var open = false;
        JsonElement? extra = null;
        if (schema.TryGetProperty("additionalProperties", out var additional))
        {
            closed = additional.ValueKind == JsonValueKind.False;
            open = additional.ValueKind == JsonValueKind.True;
            if (additional.ValueKind == JsonValueKind.Object)
                extra = additional;
        }

        // With no properties declared the grammar writes any object, or only
        // the empty one.
        if (!schema.TryGetProperty("properties", out var properties)
            || properties.ValueKind != JsonValueKind.Object
            || !properties.EnumerateObject().Any())
        {
            return !closed || !value.EnumerateObject().Any();
        }

        if (schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
        {
            var present = value.EnumerateObject()
                .Select(property => property.Name)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var entry in required.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { } name
                    && !present.Contains(name))
                {
                    return Fail(Child(place, name, -1));
                }
            }
        }

        foreach (var property in value.EnumerateObject())
        {
            var child = Child(place, property.Name, -1);
            if (properties.TryGetProperty(property.Name, out var declared))
            {
                if (!Matches(declared, property.Value, child))
                    return false;
            }
            else if (extra is { } rest)
            {
                if (!Matches(rest, property.Value, child))
                    return false;
            }
            else if (!open)
            {
                // Also when additionalProperties is absent: the grammar writes
                // declared properties only.
                return Fail(child);
            }
        }

        return true;
    }

    private bool CheckArray(JsonElement schema, JsonElement value, int place)
    {
        if (value.ValueKind != JsonValueKind.Array)
            return false;

        var length = value.GetArrayLength();
        var hasItems = schema.TryGetProperty("items", out var items);
        if (hasItems && items.ValueKind == JsonValueKind.Array && items.GetArrayLength() > 0)
        {
            if (length != items.GetArrayLength())
                return false;

            var part = items.EnumerateArray();
            var position = 0;
            foreach (var item in value.EnumerateArray())
            {
                part.MoveNext();
                if (!Matches(part.Current, item, Child(place, null, position++)))
                    return false;
            }

            return true;
        }

        if (hasItems && items.ValueKind == JsonValueKind.False && length > 0)
            return false;
        if (TryGetLimit(schema, "minItems", out var minimum) && length < minimum)
            return false;
        if (TryGetLimit(schema, "maxItems", out var maximum) && length > maximum)
            return false;

        if (hasItems && items.ValueKind == JsonValueKind.Object)
        {
            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                if (!Matches(items, item, Child(place, null, index++)))
                    return false;
            }
        }

        return true;
    }

    private bool CheckString(JsonElement schema, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            return false;

        var text = value.GetString()!;
        if (schema.TryGetProperty("format", out var format)
            && format.ValueKind == JsonValueKind.String
            && LlamaSharpStringFormatGrammars.TryGetRegex(format.GetString()!) is { } shape)
        {
            return shape.IsMatch(text);
        }

        if (schema.TryGetProperty("pattern", out var pattern)
            && pattern.ValueKind == JsonValueKind.String
            && pattern.GetString() is { Length: > 0 } source)
        {
            if (!_patterns.TryGetValue(source, out var matcher))
            {
                LlamaSharpRegexToGrammar.TryConvert(source, out _, out _, out matcher, out _);
                _patterns.Add(source, matcher);
            }

            return matcher is not null && matcher.IsMatch(text, _cancellationToken);
        }

        var length = 0;
        foreach (var _ in text.EnumerateRunes())
            length++;
        return (!TryGetLimit(schema, "minLength", out var minimum) || length >= minimum)
               && (!TryGetLimit(schema, "maxLength", out var maximum) || length <= maximum);
    }

    // Written without an exponent, with nothing but zeros after the point.
    private static bool CheckInteger(JsonElement schema, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number)
            return false;

        var text = value.GetRawText();
        if (text.Contains('e') || text.Contains('E'))
            return false;
        var point = text.IndexOf('.');
        if (point >= 0 && text.AsSpan(point + 1).IndexOfAnyExcept('0') >= 0)
            return false;

        JsonNumbers.TryGetWhole(value, out var number);
        return (!TryGetLimit(schema, "minimum", out var minimum) || number >= minimum)
               && (!TryGetLimit(schema, "maximum", out var maximum) || number <= maximum);
    }

    private static bool TryGetLimit(JsonElement schema, string name, out long limit)
    {
        limit = 0;
        return schema.TryGetProperty(name, out var element) && JsonNumbers.TryGetWhole(element, out limit);
    }

    private int Child(int parent, string? name, int index)
    {
        var key = (parent, name, index);
        if (!_placeIds.TryGetValue(key, out var id))
        {
            id = _places.Count;
            _places.Add(key);
            _placeIds.Add(key, id);
        }

        return id;
    }

    private string WritePath(int place)
    {
        var steps = new Stack<string>();
        for (var at = place; at > 0; at = _places[at].Parent)
        {
            var (_, name, index) = _places[at];
            steps.Push(name is null ? $"[{index}]" : "." + name);
        }

        var path = new StringBuilder();
        while (steps.Count > 0)
            path.Append(steps.Pop());
        return path.ToString();
    }
}
