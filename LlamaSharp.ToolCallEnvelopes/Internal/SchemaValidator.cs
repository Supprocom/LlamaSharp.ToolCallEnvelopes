using System.Text;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal static class SchemaValidator
{
    // Null for a valid value; otherwise the first thing wrong with it.
    internal static SchemaViolation? Validate(
        SchemaNode schema,
        JsonElement value,
        string pointer,
        ToolEnvelopeLimits limits)
    {
        if (!StackGuard.HasRoom)
            return ValidateOnFreshStack(schema, value, pointer, limits);

        // The type allows null here; const and enum still have to hold it.
        if (schema.AllowsNull && value.ValueKind == JsonValueKind.Null)
        {
            return MatchLiterals(
                schema, candidate => candidate.ValueKind == JsonValueKind.Null, pointer);
        }

        switch (schema.Kind, value.ValueKind)
        {
            case (SchemaKind.Object, JsonValueKind.Object):
                return ValidateObject(schema, value.EnumerateObject(), pointer, limits);
            case (SchemaKind.Array, JsonValueKind.Array):
                return ValidateArray(
                    schema, value.GetArrayLength(), value.EnumerateArray(), pointer, limits);
            case (SchemaKind.String, JsonValueKind.String):
                return ValidateString(schema, value, pointer);
            case (SchemaKind.Integer or SchemaKind.Number, JsonValueKind.Number):
                return ValidateNumber(schema, value, pointer, limits);
            case (SchemaKind.Boolean, JsonValueKind.True or JsonValueKind.False):
            case (SchemaKind.Null, JsonValueKind.Null):
                return MatchLiterals(schema, candidate => ValuesEqual(value, candidate), pointer);
            default:
                return new(
                    pointer,
                    $"Expected {KindName(schema.Kind)} but found {ValueKindName(value)}.");
        }
    }

    // A const and an enum each have to hold the value.
    private static SchemaViolation? MatchLiterals(
        SchemaNode schema,
        Func<JsonElement, bool> matches,
        string pointer)
    {
        if (schema.Constant is { } constant && !matches(constant))
            return new(pointer, "The value does not match const.");
        if (schema.EnumValues.Count > 0 && !schema.EnumValues.Any(matches))
            return new(pointer, "The value is not one of the allowed enum values.");
        return null;
    }

    private static SchemaViolation? ValidateOnFreshStack(
        SchemaNode schema,
        JsonElement value,
        string pointer,
        ToolEnvelopeLimits limits) =>
        StackGuard.RunOnFreshStack(() => Validate(schema, value, pointer, limits));

    internal static bool ValuesEqual(JsonElement left, JsonElement right)
    {
        if (left.ValueKind == JsonValueKind.Number && right.ValueKind == JsonValueKind.Number)
        {
            return SchemaKeywordReader.TryReadNumber(left, out var leftNumber)
                   && SchemaKeywordReader.TryReadNumber(right, out var rightNumber)
                   && leftNumber == rightNumber;
        }

        if (left.ValueKind != right.ValueKind)
            return false;

        return left.ValueKind switch
        {
            JsonValueKind.String => string.Equals(
                left.GetString(), right.GetString(), StringComparison.Ordinal),
            JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => true,
            _ => string.Equals(left.GetRawText(), right.GetRawText(), StringComparison.Ordinal),
        };
    }

    private static SchemaViolation? ValidateObject(
        SchemaNode schema,
        JsonElement.ObjectEnumerator members,
        string pointer,
        ToolEnvelopeLimits limits)
    {
        var propertySchemas = schema.Properties.ToDictionary(
            property => property.Name,
            StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var property in members)
        {
            if (!JsonStringUnicode.TryValidateName(property, out var nameProblem))
                return new(pointer, nameProblem);

            var propertyPointer = JsonPointers.Property(pointer, property.Name);
            if (!seen.Add(property.Name))
            {
                return new(
                    propertyPointer,
                    $"Property '{property.Name}' is repeated.",
                    ToolEnvelopeErrorCode.DuplicateProperty);
            }

            if (!propertySchemas.TryGetValue(property.Name, out var compiledProperty))
                return new(propertyPointer, $"Property '{property.Name}' is not allowed.");

            if (Validate(compiledProperty.Schema, property.Value, propertyPointer, limits)
                is { } violation)
            {
                return violation;
            }
        }

        foreach (var required in schema.Properties.Where(property => property.IsRequired))
        {
            if (!seen.Contains(required.Name))
            {
                return new(
                    JsonPointers.Property(pointer, required.Name),
                    $"Required property '{required.Name}' is missing.");
            }
        }

        return null;
    }

    private static SchemaViolation? ValidateArray(
        SchemaNode schema,
        int count,
        JsonElement.ArrayEnumerator items,
        string pointer,
        ToolEnvelopeLimits limits)
    {
        if (count < schema.MinimumItems || count > schema.MaximumItems)
        {
            return new(
                pointer,
                $"Expected between {schema.MinimumItems} and {schema.MaximumItems} array items; "
                + $"found {count}.");
        }

        var index = 0;
        foreach (var item in items)
        {
            var itemPointer = JsonPointers.Index(pointer, index++);
            if (Validate(schema.ItemSchema, item, itemPointer, limits) is { } violation)
                return violation;
        }

        return null;
    }

    private static SchemaViolation? ValidateString(
        SchemaNode schema,
        JsonElement value,
        string pointer)
    {
        // ValuesEqual reads the string, which throws on an unpaired escaped surrogate.
        if (!JsonStringUnicode.TryValidate(value, out var unicodeProblem))
            return new(pointer, unicodeProblem);

        if (MatchLiterals(schema, candidate => ValuesEqual(value, candidate), pointer)
            is { } mismatch)
        {
            return mismatch;
        }

        var text = JsonStringUnicode.Text(value);
        var length = text.EnumerateRunes().Count();
        if (length < schema.MinimumLength || length > schema.MaximumLength)
        {
            return new(
                pointer,
                $"Expected between {schema.MinimumLength} and {schema.MaximumLength} Unicode "
                + $"characters; found {length}.");
        }

        return null;
    }

    private static SchemaViolation? ValidateNumber(
        SchemaNode schema,
        JsonElement value,
        string pointer,
        ToolEnvelopeLimits limits)
    {
        // A number is bounded before it is compared, and read exactly only once.
        var raw = value.GetRawText();
        if (raw.Length > limits.MaxGeneratedNumberCharacters
            || !ExactNumber.TryParseInDecimalRange(raw, out var number))
        {
            return new(
                pointer,
                $"The number must fit within {limits.MaxGeneratedNumberCharacters} characters "
                + "and the .NET decimal range.");
        }

        if (MatchLiterals(
                schema,
                candidate => SchemaKeywordReader.TryReadNumber(candidate, out var literal)
                             && literal == number,
                pointer) is { } mismatch)
        {
            return mismatch;
        }

        if (schema.Kind == SchemaKind.Integer && !number.IsInteger)
            return new(pointer, "Expected an integer value.");

        if (schema.Minimum is { } minimum && number.CompareTo(minimum) < 0)
            return new(pointer, $"The value is below the minimum {schema.MinimumText}.");

        if (schema.Maximum is { } maximum && number.CompareTo(maximum) > 0)
            return new(pointer, $"The value is above the maximum {schema.MaximumText}.");

        return null;
    }

    private static string KindName(SchemaKind kind) => kind switch
    {
        SchemaKind.Object => "an object",
        SchemaKind.Array => "an array",
        SchemaKind.String => "a string",
        SchemaKind.Integer => "an integer",
        SchemaKind.Number => "a number",
        SchemaKind.Boolean => "a boolean",
        SchemaKind.Null => "null",
        _ => kind.ToString(),
    };

    private static string ValueKindName(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => "an object",
        JsonValueKind.Array => "an array",
        JsonValueKind.String => "a string",
        JsonValueKind.Number => "a number",
        JsonValueKind.True or JsonValueKind.False => "a boolean",
        JsonValueKind.Null => "null",
        _ => value.ValueKind.ToString(),
    };
}
