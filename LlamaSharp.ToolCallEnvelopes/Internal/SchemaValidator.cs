using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal static class SchemaValidator
{
    internal static bool TryValidate(
        SchemaNode schema,
        JsonElement value,
        string pointer,
        ToolEnvelopeLimits limits,
        [NotNullWhen(false)] out SchemaViolation? violation)
    {
        if (!StackGuard.HasRoom)
            return TryValidateOnFreshStack(schema, value, pointer, limits, out violation);

        if (schema.AllowsNull && value.ValueKind == JsonValueKind.Null)
            return TryValidateNull(schema, pointer, out violation);

        switch (schema.Kind, value.ValueKind)
        {
            case (SchemaKind.Object, JsonValueKind.Object):
                return ValidateObject(
                    schema, value.EnumerateObject(), pointer, limits, out violation);
            case (SchemaKind.Array, JsonValueKind.Array):
                return ValidateArray(
                    schema,
                    value.GetArrayLength(),
                    value.EnumerateArray(),
                    pointer,
                    limits,
                    out violation);
            case (SchemaKind.String, JsonValueKind.String):
                return ValidateString(schema, value, pointer, out violation);
            case (SchemaKind.Integer or SchemaKind.Number, JsonValueKind.Number):
                return ValidateNumber(schema, value, pointer, limits, out violation);
            case (SchemaKind.Boolean, JsonValueKind.True or JsonValueKind.False):
            case (SchemaKind.Null, JsonValueKind.Null):
                return TryMatchLiterals(
                    schema,
                    candidate => ValuesEqual(value, candidate),
                    pointer,
                    out violation);
            default:
                violation = new SchemaViolation(
                    pointer,
                    $"Expected {KindName(schema.Kind)} but found {ValueKindName(value)}.");
                return false;
        }
    }

    // A const and an enum each have to hold the value.
    private static bool TryMatchLiterals(
        SchemaNode schema,
        Func<JsonElement, bool> matches,
        string pointer,
        [NotNullWhen(false)] out SchemaViolation? violation)
    {
        if (schema.Constant is { } constant && !matches(constant))
            violation = NotTheConstant(pointer);
        else if (schema.EnumValues.Count > 0 && !schema.EnumValues.Any(matches))
            violation = NotInTheEnumeration(pointer);
        else
            violation = null;
        return violation is null;
    }

    // The type allows null here; const and enum still have to hold it.
    private static bool TryValidateNull(
        SchemaNode schema,
        string pointer,
        [NotNullWhen(false)] out SchemaViolation? violation)
    {
        if (schema.Constant is { } constant && constant.ValueKind != JsonValueKind.Null)
            violation = NotTheConstant(pointer);
        else if (schema.EnumValues.Count > 0
                 && !schema.EnumValues.Any(value => value.ValueKind == JsonValueKind.Null))
            violation = NotInTheEnumeration(pointer);
        else
            violation = null;
        return violation is null;
    }

    private static SchemaViolation NotTheConstant(string pointer) =>
        new(pointer, "The value does not match const.");

    private static SchemaViolation NotInTheEnumeration(string pointer) =>
        new(pointer, "The value is not one of the allowed enum values.");

    private static bool TryValidateOnFreshStack(
        SchemaNode schema,
        JsonElement value,
        string pointer,
        ToolEnvelopeLimits limits,
        [NotNullWhen(false)] out SchemaViolation? violation)
    {
        violation = StackGuard.RunOnFreshStack(() =>
        {
            TryValidate(schema, value, pointer, limits, out var found);
            return found;
        });
        return violation is null;
    }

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

    private static bool ValidateObject(
        SchemaNode schema,
        JsonElement.ObjectEnumerator members,
        string pointer,
        ToolEnvelopeLimits limits,
        [NotNullWhen(false)] out SchemaViolation? violation)
    {
        var propertySchemas = schema.Properties.ToDictionary(
            property => property.Name,
            StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var property in members)
        {
            if (!JsonStringUnicode.TryValidateName(property, out var nameProblem))
            {
                violation = new SchemaViolation(pointer, nameProblem);
                return false;
            }

            var propertyPointer = JsonPointers.Property(pointer, property.Name);
            if (!seen.Add(property.Name))
            {
                violation = new SchemaViolation(
                    propertyPointer,
                    $"Property '{property.Name}' is repeated.",
                    ToolEnvelopeErrorCode.DuplicateProperty);
                return false;
            }

            if (!propertySchemas.TryGetValue(property.Name, out var compiledProperty))
            {
                violation = new SchemaViolation(
                    propertyPointer,
                    $"Property '{property.Name}' is not allowed.");
                return false;
            }

            if (!TryValidate(
                    compiledProperty.Schema,
                    property.Value,
                    propertyPointer,
                    limits,
                    out violation))
            {
                return false;
            }
        }

        foreach (var required in schema.Properties.Where(property => property.IsRequired))
        {
            if (!seen.Contains(required.Name))
            {
                violation = new SchemaViolation(
                    JsonPointers.Property(pointer, required.Name),
                    $"Required property '{required.Name}' is missing.");
                return false;
            }
        }

        violation = null;
        return true;
    }

    private static bool ValidateArray(
        SchemaNode schema,
        int count,
        JsonElement.ArrayEnumerator items,
        string pointer,
        ToolEnvelopeLimits limits,
        [NotNullWhen(false)] out SchemaViolation? violation)
    {
        if (count < schema.MinimumItems || count > schema.MaximumItems)
        {
            violation = new SchemaViolation(
                pointer,
                $"Expected between {schema.MinimumItems} and {schema.MaximumItems} array items; "
                + $"found {count}.");
            return false;
        }

        var index = 0;
        foreach (var item in items)
        {
            if (!TryValidate(
                    schema.ItemSchema,
                    item,
                    JsonPointers.Index(pointer, index++),
                    limits,
                    out violation))
            {
                return false;
            }
        }

        violation = null;
        return true;
    }

    private static bool ValidateString(
        SchemaNode schema,
        JsonElement value,
        string pointer,
        [NotNullWhen(false)] out SchemaViolation? violation)
    {
        // ValuesEqual reads the string, which throws on an unpaired escaped surrogate.
        if (!JsonStringUnicode.TryValidate(value, out var unicodeProblem))
        {
            violation = new SchemaViolation(pointer, unicodeProblem);
            return false;
        }

        if (!TryMatchLiterals(schema, candidate => ValuesEqual(value, candidate), pointer, out violation))
            return false;

        var text = JsonStringUnicode.Text(value);
        var length = text.EnumerateRunes().Count();
        if (length < schema.MinimumLength || length > schema.MaximumLength)
        {
            violation = new SchemaViolation(
                pointer,
                $"Expected between {schema.MinimumLength} and {schema.MaximumLength} Unicode "
                + $"characters; found {length}.");
            return false;
        }

        violation = null;
        return true;
    }

    private static bool TryReadBoundedNumber(
        JsonElement value,
        string pointer,
        ToolEnvelopeLimits limits,
        out ExactNumber number,
        [NotNullWhen(false)] out SchemaViolation? violation)
    {
        number = default;
        var raw = value.GetRawText();
        if (raw.Length > limits.MaxGeneratedNumberCharacters
            || !ExactNumber.TryParseInDecimalRange(raw, out number))
        {
            violation = new SchemaViolation(
                pointer,
                $"The number must fit within {limits.MaxGeneratedNumberCharacters} characters "
                + "and the .NET decimal range.");
            return false;
        }

        violation = null;
        return true;
    }

    private static bool ValidateNumber(
        SchemaNode schema,
        JsonElement value,
        string pointer,
        ToolEnvelopeLimits limits,
        [NotNullWhen(false)] out SchemaViolation? violation)
    {
        // A number is bounded before it is compared, and read exactly only once.
        if (!TryReadBoundedNumber(value, pointer, limits, out var number, out violation))
            return false;

        if (!TryMatchLiterals(
                schema,
                candidate => SchemaKeywordReader.TryReadNumber(candidate, out var literal)
                             && literal == number,
                pointer,
                out violation))
        {
            return false;
        }

        if (schema.Kind == SchemaKind.Integer && !number.IsInteger)
        {
            violation = new SchemaViolation(pointer, "Expected an integer value.");
            return false;
        }

        if (schema.Minimum is { } minimum && number.CompareTo(minimum) < 0)
        {
            violation = new SchemaViolation(
                pointer,
                $"The value is below the minimum {schema.MinimumText}.");
            return false;
        }

        if (schema.Maximum is { } maximum && number.CompareTo(maximum) > 0)
        {
            violation = new SchemaViolation(
                pointer,
                $"The value is above the maximum {schema.MaximumText}.");
            return false;
        }

        violation = null;
        return true;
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
