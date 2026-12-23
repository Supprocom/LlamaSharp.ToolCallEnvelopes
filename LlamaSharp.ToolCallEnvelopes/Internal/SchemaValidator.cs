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

        if (!KindMatches(schema.Kind, value))
        {
            violation = new SchemaViolation(
                pointer,
                $"Expected {KindName(schema.Kind)} but found {ValueKindName(value)}.");
            return false;
        }

        // ValuesEqual reads the string, which throws on an unpaired escaped surrogate.
        if (schema.Kind == SchemaKind.String
            && !JsonStringUnicode.TryValidate(value, out var unicodeProblem))
        {
            violation = new SchemaViolation(pointer, unicodeProblem);
            return false;
        }

        // A number is bounded before it is compared, and read exactly only once.
        ExactNumber number = default;
        var isNumber = schema.Kind is SchemaKind.Integer or SchemaKind.Number;
        if (isNumber && !TryReadBoundedNumber(value, pointer, limits, out number, out violation))
            return false;

        if (schema.Constant is { } constant && !Matches(constant))
        {
            violation = NotTheConstant(pointer);
            return false;
        }

        if (schema.EnumValues.Count > 0
            && !schema.EnumValues.Any(Matches))
        {
            violation = NotInTheEnumeration(pointer);
            return false;
        }

        switch (schema.Kind)
        {
            case SchemaKind.Object:
                return ValidateObject(schema, value, pointer, limits, out violation);
            case SchemaKind.Array:
                return ValidateArray(schema, value, pointer, limits, out violation);
            case SchemaKind.String:
                return ValidateString(schema, value, pointer, out violation);
            case SchemaKind.Integer:
            case SchemaKind.Number:
                return ValidateNumber(schema, number, pointer, out violation);
            case SchemaKind.Boolean:
            case SchemaKind.Null:
                violation = null;
                return true;
            default:
                throw new InvalidOperationException(
                    $"Compiled schema node {schema.Id} has unsupported kind "
                    + $"'{schema.Kind}' during post-generation validation. This indicates a package "
                    + "defect because every admitted kind must have a validator. The call was not "
                    + "dispatched; report the plan and response to the package maintainer.");
        }

        bool Matches(JsonElement candidate) => isNumber
            ? SchemaKeywordReader.TryReadNumber(candidate, out var literal) && literal == number
            : ValuesEqual(value, candidate);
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
        JsonElement value,
        string pointer,
        ToolEnvelopeLimits limits,
        [NotNullWhen(false)] out SchemaViolation? violation)
    {
        var propertySchemas = schema.Properties.ToDictionary(
            property => property.Name,
            StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var property in value.EnumerateObject())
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
        JsonElement value,
        string pointer,
        ToolEnvelopeLimits limits,
        [NotNullWhen(false)] out SchemaViolation? violation)
    {
        var count = value.GetArrayLength();
        if (count < schema.MinimumItems || count > schema.MaximumItems)
        {
            violation = new SchemaViolation(
                pointer,
                $"Expected between {schema.MinimumItems} and {schema.MaximumItems} array items; "
                + $"found {count}.");
            return false;
        }

        var index = 0;
        foreach (var item in value.EnumerateArray())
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
        ExactNumber number,
        string pointer,
        [NotNullWhen(false)] out SchemaViolation? violation)
    {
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

    private static bool KindMatches(SchemaKind kind, JsonElement value) => kind switch
    {
        SchemaKind.Object => value.ValueKind == JsonValueKind.Object,
        SchemaKind.Array => value.ValueKind == JsonValueKind.Array,
        SchemaKind.String => value.ValueKind == JsonValueKind.String,
        SchemaKind.Integer or SchemaKind.Number => value.ValueKind == JsonValueKind.Number,
        SchemaKind.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        SchemaKind.Null => value.ValueKind == JsonValueKind.Null,
        _ => false,
    };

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
