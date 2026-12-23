using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal sealed class SchemaKeywordReader
{
    private const string SupportedDialect =
        "https://json-schema.org/draft/2020-12/schema";

    private static readonly HashSet<string> AnnotationKeywords = new(StringComparer.Ordinal)
    {
        "$comment",
        "default",
        "deprecated",
        "description",
        "examples",
        "readOnly",
        "title",
        "writeOnly",
    };

    private static readonly ExactNumber LargestCount =
        ExactNumber.Parse(int.MaxValue.ToString(CultureInfo.InvariantCulture));

    private readonly SchemaCompilationContext _context;

    internal SchemaKeywordReader(SchemaCompilationContext context) => _context = context;

    internal void ValidateReferenceKeywords(JsonElement.ObjectEnumerator properties, string pointer)
    {
        foreach (var property in properties)
        {
            if (property.Name != "$ref"
                && property.Name != "$schema"
                && !AnnotationKeywords.Contains(property.Name))
            {
                _context.Add(
                    ToolEnvelopePlanDiagnosticCode.UnsupportedKeyword,
                    "A reference node may contain only $ref and annotation keywords.",
                    JsonPointers.Property(pointer, property.Name));
            }
        }
    }

    internal void ValidateDialect(JsonElement dialect, string pointer)
    {
        var dialectPointer = JsonPointers.Property(pointer, "$schema");
        if (!string.IsNullOrEmpty(pointer))
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.UnsupportedKeyword,
                "A $schema declaration is accepted only at the tool schema root. Remove this "
                + "nested declaration so every node uses the plan's single supported dialect.",
                dialectPointer);
            return;
        }

        if (dialect.ValueKind != JsonValueKind.String
            || !string.Equals(dialect.GetString(), SupportedDialect, StringComparison.Ordinal))
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.UnsupportedKeyword,
                $"The root $schema field must be the exact string '{SupportedDialect}'. Change "
                + "the declaration to that dialect or remove it before compiling this bounded "
                + "tool schema profile.",
                dialectPointer);
        }
    }

    [UnnecessaryGuardGuard.GuardBoundary]
    internal HashSet<string> ReadRequiredNames(JsonElement schema, string pointer)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (!schema.TryGetProperty("required", out var required))
            return names;

        if (required.ValueKind != JsonValueKind.Array)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidRequiredProperty,
                "required must be an array of unique strings.",
                JsonPointers.Property(pointer, "required"));
            return names;
        }

        var index = 0;
        foreach (var value in required.EnumerateArray())
        {
            var itemPointer = JsonPointers.Index(JsonPointers.Property(pointer, "required"), index++);
            if (value.ValueKind != JsonValueKind.String)
            {
                _context.Add(
                    ToolEnvelopePlanDiagnosticCode.InvalidRequiredProperty,
                    "Every required entry must be a string.",
                    itemPointer);
                continue;
            }

            var name = JsonStringUnicode.Text(value);
            if (!names.Add(name))
            {
                _context.Add(
                    ToolEnvelopePlanDiagnosticCode.InvalidRequiredProperty,
                    $"Required property '{name}' is repeated.",
                    itemPointer);
            }
        }

        return names;
    }

    [UnnecessaryGuardGuard.GuardBoundary]
    internal IReadOnlyList<JsonElement> ReadEnumeration(
        JsonElement schema,
        SchemaKind kind,
        bool allowsNull,
        string pointer)
    {
        if (!schema.TryGetProperty("enum", out var enumeration))
            return [];

        if (enumeration.ValueKind != JsonValueKind.Array)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                "enum must be a non-empty array.",
                JsonPointers.Property(pointer, "enum"));
            return [];
        }

        var values = enumeration.EnumerateArray().ToArray();
        if (values.Length == 0)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                "enum must contain at least one value.",
                JsonPointers.Property(pointer, "enum"));
            return [];
        }

        if (values.Length > _context.Limits.MaxEnumValues)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.TooManyEnumValues,
                $"enum has {values.Length} values; the plan limit is "
                + $"{_context.Limits.MaxEnumValues}.",
                JsonPointers.Property(pointer, "enum"));
        }

        var textCharacters = values.Sum(value => value.GetRawText().Length);
        if (textCharacters > _context.Limits.MaxEnumTextCharacters)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.EnumTextTooLong,
                $"enum text uses {textCharacters} characters; the plan limit is "
                + $"{_context.Limits.MaxEnumTextCharacters}.",
                JsonPointers.Property(pointer, "enum"));
        }

        // Indexed by value, so that even an enum far over the value limit is checked in one pass.
        var firstIndexes = new Dictionary<(JsonValueKind, object?), int>();
        for (var index = 0; index < values.Length; index++)
        {
            if (!ValueMatchesKind(values[index], kind, allowsNull))
            {
                AddUnusableLiteral(
                    "enum",
                    values[index],
                    kind,
                    JsonPointers.Index(JsonPointers.Property(pointer, "enum"), index));
            }

            if (LiteralKey(values[index]) is { } key
                && !firstIndexes.TryAdd(key, index))
            {
                _context.Add(
                    ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                    $"The enum value repeats the value at index {firstIndexes[key]}; enum values "
                    + "must be unique.",
                    JsonPointers.Index(JsonPointers.Property(pointer, "enum"), index));
            }
        }

        return Array.AsReadOnly(values.Select(value => value.Clone()).ToArray());
    }

    // Equal keys exactly where SchemaValidator.ValuesEqual holds; null equals nothing.
    private static (JsonValueKind, object?)? LiteralKey(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => TryReadNumber(value, out var number)
            ? (JsonValueKind.Number, number)
            : null,
        JsonValueKind.String => (JsonValueKind.String, value.GetString()),
        JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => (value.ValueKind, null),
        _ => (value.ValueKind, value.GetRawText()),
    };

    [UnnecessaryGuardGuard.GuardBoundary]
    internal JsonElement? ReadConstant(
        JsonElement schema,
        SchemaKind kind,
        bool allowsNull,
        string pointer)
    {
        if (!schema.TryGetProperty("const", out var constant))
            return null;

        if (!ValueMatchesKind(constant, kind, allowsNull))
        {
            AddUnusableLiteral(
                "const",
                constant,
                kind,
                JsonPointers.Property(pointer, "const"));
        }

        return constant.Clone();
    }

    private void AddUnusableLiteral(
        string constraintName,
        JsonElement value,
        SchemaKind kind,
        string literalPointer)
    {
        string message;
        if (kind is SchemaKind.Integer or SchemaKind.Number && IsOutsideDecimalRange(value))
        {
            var preview = DiagnosticPreview.Create(
                value.GetRawText(),
                _context.Limits.MaxDiagnosticPreviewCharacters);
            message = $"The {constraintName} value '{preview}' is outside the .NET decimal range "
                      + "that numbers are limited to. Use a value inside that range, or declare "
                      + "the property as a string.";
        }
        else
        {
            message = $"The {constraintName} value does not match declared type "
                      + $"{SchemaKinds.JsonName(kind)}.";
        }

        _context.Add(
            ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
            message,
            literalPointer);
    }

    internal static bool IsOutsideDecimalRange(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && !TryReadNumber(value, out _);

    internal void ValidateConstantAgainstEnumeration(
        JsonElement? constant,
        IReadOnlyList<JsonElement> enumeration,
        string pointer)
    {
        if (constant is null || enumeration.Count == 0)
            return;

        // Already refused for its range; a number outside it equals no enum value.
        if (IsOutsideDecimalRange(constant.Value))
            return;

        if (!enumeration.Any(value => SchemaValidator.ValuesEqual(value, constant.Value)))
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                "const must also be one of the declared enum values.",
                pointer);
        }
    }

    [UnnecessaryGuardGuard.GuardBoundary]
    internal string? ReadDescription(JsonElement schema, string pointer)
    {
        if (!schema.TryGetProperty("description", out var description))
            return null;

        if (description.ValueKind != JsonValueKind.String)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "description must be a string.",
                JsonPointers.Property(pointer, "description"));
            return null;
        }

        var value = JsonStringUnicode.Text(description);
        if (value.Length > _context.Limits.MaxParameterDescriptionCharacters)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.DescriptionTooLong,
                $"The parameter description has {value.Length} characters; the plan limit is "
                + $"{_context.Limits.MaxParameterDescriptionCharacters}.",
                JsonPointers.Property(pointer, "description"));
        }

        if (value.Any(char.IsControl))
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "Parameter descriptions cannot contain control characters.",
                JsonPointers.Property(pointer, "description"));
        }

        return value;
    }

    [UnnecessaryGuardGuard.GuardBoundary]
    internal bool TryReadKind(
        JsonElement schema,
        string pointer,
        out SchemaKind kind,
        out bool allowsNull)
    {
        kind = default;
        allowsNull = false;
        // .NET's schema generator writes an enum that is sent as text without a type.
        if (!schema.TryGetProperty("type", out var type)
            && schema.TryGetProperty("enum", out var enumeration)
            && IsTextEnumeration(enumeration, out allowsNull))
        {
            kind = SchemaKind.String;
            return true;
        }

        if (type.ValueKind == JsonValueKind.Array)
            return TryReadNullableKind(type, pointer, out kind, out allowsNull);

        if (type.ValueKind != JsonValueKind.String)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "Every schema node must declare one explicit string-valued type.",
                JsonPointers.Property(pointer, "type"));
            return false;
        }

        var name = type.GetString();
        var known = KindNamed(name);
        if (known is null)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                $"Unsupported schema type '{name}'.",
                JsonPointers.Property(pointer, "type"));
            return false;
        }

        kind = known.Value;
        return true;
    }

    [UnnecessaryGuardGuard.GuardBoundary]
    private bool TryReadNullableKind(
        JsonElement type,
        string pointer,
        out SchemaKind kind,
        out bool allowsNull)
    {
        var names = type.EnumerateArray()
            .Select(entry => entry.ValueKind == JsonValueKind.String ? entry.GetString() : null)
            .ToArray();
        // UGG override: UGG7001
        // Why: a nullable type list holds exactly two names, the type and null.
        if (names.Length == 2
            && names.Count(name => name == "null") == 1
            && KindNamed(names[0] == "null" ? names[1] : names[0]) is { } other)
        {
            kind = other;
            allowsNull = true;
            return true;
        }

        _context.Add(
            ToolEnvelopePlanDiagnosticCode.InvalidSchema,
            "A type list is accepted only as one supported type and \"null\", in either order, "
            + "such as [\"integer\",\"null\"]. For a schema from JsonSchemaExporter, export with "
            + "JsonSerializerOptions.Strict, which writes one type for a number.",
            JsonPointers.Property(pointer, "type"));
        kind = default;
        allowsNull = false;
        return false;
    }

    private static SchemaKind? KindNamed(string? name) => name switch
    {
        "object" => SchemaKind.Object,
        "array" => SchemaKind.Array,
        "string" => SchemaKind.String,
        "integer" => SchemaKind.Integer,
        "number" => SchemaKind.Number,
        "boolean" => SchemaKind.Boolean,
        "null" => SchemaKind.Null,
        _ => null,
    };

    // An enum of texts, or of texts and null.
    private static bool IsTextEnumeration(JsonElement enumeration, out bool allowsNull)
    {
        allowsNull = false;
        if (enumeration.ValueKind != JsonValueKind.Array)
            return false;

        var kinds = enumeration.EnumerateArray().Select(value => value.ValueKind).ToArray();
        if (!kinds.Contains(JsonValueKind.String)
            || kinds.Any(kind => kind is not (JsonValueKind.String or JsonValueKind.Null)))
        {
            return false;
        }

        allowsNull = kinds.Contains(JsonValueKind.Null);
        return true;
    }

    internal void ValidateKeywords(
        JsonElement.ObjectEnumerator properties,
        SchemaKind kind,
        string pointer)
    {
        var allowed = new HashSet<string>(AnnotationKeywords, StringComparer.Ordinal)
        {
            "$defs",
            "$schema",
            "type",
        };

        switch (kind)
        {
            case SchemaKind.Object:
                allowed.UnionWith(["properties", "required", "additionalProperties"]);
                break;
            case SchemaKind.Array:
                allowed.UnionWith(["items", "minItems", "maxItems"]);
                break;
            case SchemaKind.String:
                allowed.UnionWith(["minLength", "maxLength"]);
                break;
            case SchemaKind.Integer:
            case SchemaKind.Number:
                allowed.UnionWith(["minimum", "maximum"]);
                break;
            case SchemaKind.Boolean:
            case SchemaKind.Null:
                break;
            default:
                throw new UnreachableException($"Schema kind '{kind}' has no keyword list.");
        }

        if (kind is not (SchemaKind.Object or SchemaKind.Array))
            allowed.UnionWith(["enum", "const"]);

        foreach (var property in properties)
        {
            if (!allowed.Contains(property.Name))
            {
                _context.Add(
                    ToolEnvelopePlanDiagnosticCode.UnsupportedKeyword,
                    $"Schema keyword '{property.Name}' is outside the supported tool profile.",
                    JsonPointers.Property(pointer, property.Name));
            }
        }
    }

    [UnnecessaryGuardGuard.GuardBoundary]
    internal int ReadNonNegativeInteger(
        JsonElement schema,
        string propertyName,
        string pointer,
        int defaultValue)
    {
        if (!schema.TryGetProperty(propertyName, out var value))
            return defaultValue;

        // JSON Schema counts 5.0 and 1e1 as integers, so the value decides, not the spelling.
        if (!TryReadNumber(value, out var number)
            || !number.IsInteger
            || number.Negative
            || number.CompareTo(LargestCount) > 0)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                $"{propertyName} must be an integer from 0 to {int.MaxValue}.",
                JsonPointers.Property(pointer, propertyName));
            return defaultValue;
        }

        return (int)decimal.Parse(
            number.ToJsonText(),
            NumberStyles.Float,
            CultureInfo.InvariantCulture);
    }

    [UnnecessaryGuardGuard.GuardBoundary]
    internal ExactNumber? ReadBound(
        JsonElement schema,
        string propertyName,
        string pointer,
        out string? displayText)
    {
        displayText = null;
        if (!schema.TryGetProperty(propertyName, out var value))
            return null;

        if (!TryReadNumber(value, out var number))
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                $"{propertyName} must be a finite number in the .NET decimal range.",
                JsonPointers.Property(pointer, propertyName));
            return null;
        }

        displayText = number.DisplayText(decimal.Parse(
            value.GetRawText(),
            NumberStyles.Float,
            CultureInfo.InvariantCulture));
        return number;
    }

    internal bool CheckUniqueProperties(JsonElement.ObjectEnumerator properties, string pointer)
    {
        var unique = true;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in properties)
        {
            if (!names.Add(property.Name))
            {
                unique = false;
                _context.Add(
                    ToolEnvelopePlanDiagnosticCode.DuplicateSchemaProperty,
                    $"Schema property '{property.Name}' is repeated.",
                    JsonPointers.Property(pointer, property.Name));
            }
        }

        return unique;
    }

    // A number is admitted only inside the decimal range, and then read exactly.
    internal static bool TryReadNumber(JsonElement value, out ExactNumber number)
    {
        number = default;
        return value.ValueKind == JsonValueKind.Number
               && ExactNumber.TryParseInDecimalRange(value.GetRawText(), out number);
    }

    private static bool ValueMatchesKind(JsonElement value, SchemaKind kind, bool allowsNull) =>
        allowsNull && value.ValueKind == JsonValueKind.Null || kind switch
        {
            SchemaKind.String => value.ValueKind == JsonValueKind.String,
            SchemaKind.Integer => TryReadNumber(value, out var number) && number.IsInteger,
            SchemaKind.Number => TryReadNumber(value, out _),
            SchemaKind.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            SchemaKind.Null => value.ValueKind == JsonValueKind.Null,
            _ => throw new UnreachableException("Only literal schema kinds take enum or const."),
        };

}
