using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal sealed class SchemaCompiler
{
    private readonly SchemaCompilationContext _context;
    private readonly SchemaKeywordReader _keywords;
    private readonly Dictionary<string, SchemaNode> _compiledByPointer = new(StringComparer.Ordinal);
    private readonly HashSet<string> _activePointers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _definitionPointers = new(StringComparer.Ordinal);
    private int _nextNodeId;
    private int _maximumDepth;

    internal SchemaCompiler(
        ToolDefinition tool,
        ToolEnvelopeLimits limits,
        List<ToolEnvelopePlanDiagnostic> diagnostics)
    {
        _context = new SchemaCompilationContext(tool, limits, diagnostics);
        _keywords = new SchemaKeywordReader(_context);
    }

    private ToolDefinition Tool => _context.Tool;
    private ToolEnvelopeLimits Limits => _context.Limits;

    internal CompiledTool? Compile()
    {
        var before = _context.DiagnosticCount;
        SchemaTextValidator.Validate(Tool.Parameters, _context);
        if (_context.DiagnosticCount != before)
            return null;

        var root = CompileNode(Tool.Parameters, string.Empty, depth: 1);
        if (root is not null && root.Kind != SchemaKind.Object)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.NonObjectSchema,
                "Tool arguments must declare type object at the schema root.",
                "/type");
        }
        else if (root?.AllowsNull == true)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "Tool arguments are always an object, so the schema root cannot allow null. "
                + "Declare type object only. For a schema from JsonSchemaExporter, set "
                + "TreatNullObliviousAsNonNullable = true in JsonSchemaExporterOptions.",
                "/type");
        }

        if (_nextNodeId > Limits.MaxSchemaRules)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.TooManySchemaRules,
                $"The schema needs {_nextNodeId} rules; the plan limit is {Limits.MaxSchemaRules}.",
                string.Empty);
        }

        return root is null || _context.DiagnosticCount != before
            ? null
            : new CompiledTool(Tool, root, _nextNodeId, _maximumDepth);
    }

    private SchemaNode? CompileNodeOnFreshStack(JsonElement schema, string pointer, int depth) =>
        StackGuard.RunOnFreshStack(() => CompileNode(schema, pointer, depth));

    private SchemaNode? CompileNode(JsonElement schema, string pointer, int depth)
    {
        // Every schema recursion passes here, including nested $defs, which restart the depth.
        if (!StackGuard.HasRoom)
            return CompileNodeOnFreshStack(schema, pointer, depth);

        if (_compiledByPointer.TryGetValue(pointer, out var existing))
        {
            var deepestUse = depth + existing.InstanceDepth - 1;
            if (deepestUse > Limits.MaxSchemaDepth)
            {
                _context.Add(
                    ToolEnvelopePlanDiagnosticCode.SchemaTooDeep,
                    $"The schema exceeds the maximum depth of {Limits.MaxSchemaDepth}.",
                    pointer);
                return null;
            }

            _maximumDepth = Math.Max(_maximumDepth, deepestUse);
            return existing;
        }

        if (depth > Limits.MaxSchemaDepth)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.SchemaTooDeep,
                $"The schema exceeds the maximum depth of {Limits.MaxSchemaDepth}.",
                pointer);
            return null;
        }

        _maximumDepth = Math.Max(_maximumDepth, depth);

        if (schema.ValueKind != JsonValueKind.Object)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "Each schema node must be a JSON object.",
                pointer);
            return null;
        }

        if (!_keywords.CheckUniqueProperties(schema.EnumerateObject(), pointer))
            return null;

        if (schema.TryGetProperty("$schema", out var dialect))
            _keywords.ValidateDialect(dialect, pointer);
        if (!_activePointers.Add(pointer))
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.CircularReference,
                "Recursive schemas are not supported.",
                pointer);
            return null;
        }

        try
        {
            if (schema.TryGetProperty("$defs", out var definitions))
                CompileDefinitions(definitions, pointer);
            if (schema.TryGetProperty("$ref", out var reference))
            {
                _keywords.ValidateReferenceKeywords(schema.EnumerateObject(), pointer);
                return CompileReference(schema, reference, pointer, depth);
            }

            if (!_keywords.TryReadKind(schema, pointer, out var kind, out var allowsNull))
                return null;

            _keywords.ValidateKeywords(schema.EnumerateObject(), kind, pointer);
            var description = _keywords.ReadDescription(schema, pointer);
            var supportsLiterals = kind is not (SchemaKind.Object or SchemaKind.Array);
            var enumeration = supportsLiterals
                ? _keywords.ReadEnumeration(schema, kind, allowsNull, pointer)
                : Array.Empty<JsonElement>();
            var constant = supportsLiterals
                ? _keywords.ReadConstant(schema, kind, allowsNull, pointer)
                : null;
            if (supportsLiterals)
                _keywords.ValidateConstantAgainstEnumeration(constant, enumeration, pointer);

            var id = _nextNodeId++;
            if (kind == SchemaKind.Array)
            {
                var array = CompileArray(schema, pointer, depth, id, description);
                return array is null ? null : Keep(array, allowsNull, pointer);
            }

            SchemaNode node = kind switch
            {
                SchemaKind.Object => CompileObject(
                    schema, pointer, depth, id, description),
                SchemaKind.String => CompileString(
                    schema, pointer, id, description, enumeration, constant, allowsNull),
                SchemaKind.Integer or SchemaKind.Number => CompileNumber(
                    schema, pointer, id, kind, description, enumeration, constant, allowsNull),
                SchemaKind.Boolean or SchemaKind.Null => new SchemaNode
                {
                    Id = id,
                    Kind = kind,
                    InstanceDepth = 1,
                    Description = description,
                    EnumValues = enumeration,
                    Constant = constant,
                },
                _ => throw new InvalidOperationException(
                    $"Schema field '{pointer}' compiled to unsupported kind '{kind}'. This "
                    + "indicates a package defect because TryReadKind must admit only kinds handled "
                    + "by CompileNode. No plan was produced; report the schema to the package "
                    + "maintainer."),
            };

            return Keep(node, allowsNull, pointer);
        }
        finally
        {
            _activePointers.Remove(pointer);
        }
    }

    private SchemaNode Keep(SchemaNode node, bool allowsNull, string pointer)
    {
        if (allowsNull && LiteralsHoldNull(node))
            node = node with { AllowsNull = true };
        _compiledByPointer[pointer] = node;
        return node;
    }

    // Where there is a const or an enum, it says itself whether null is one of its values.
    private static bool LiteralsHoldNull(SchemaNode node) =>
        node.Constant is not { ValueKind: not JsonValueKind.Null }
        && (node.EnumValues.Count == 0
            || node.EnumValues.Any(value => value.ValueKind == JsonValueKind.Null));

    private void CompileDefinitions(JsonElement definitions, string pointer)
    {
        // A node that fails is visited again by every reference to it. Its definitions already
        // reported what they had to, and compiling them on each visit can double per level.
        if (!_definitionPointers.Add(pointer))
            return;

        var definitionsPointer = JsonPointers.Property(pointer, "$defs");
        if (definitions.ValueKind != JsonValueKind.Object)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "The $defs field must be a JSON object whose properties are complete schemas.",
                definitionsPointer);
            return;
        }

        if (!_keywords.CheckUniqueProperties(definitions.EnumerateObject(), definitionsPointer))
            return;

        foreach (var definition in definitions.EnumerateObject())
        {
            CompileNode(
                definition.Value,
                JsonPointers.Property(definitionsPointer, definition.Name),
                depth: 1);
        }
    }

    private SchemaNode? CompileReference(
        JsonElement schema,
        JsonElement reference,
        string pointer,
        int depth)
    {
        var description = _keywords.ReadDescription(schema, pointer);

        var referenceText = reference.ValueKind == JsonValueKind.String
            ? JsonStringUnicode.Text(reference)
            : null;
        if (referenceText?.StartsWith('#') != true)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.UnknownReference,
                "Only local JSON Pointer references beginning with # are supported.",
                JsonPointers.Property(pointer, "$ref"));
            return null;
        }

        if (!TryResolveReference(referenceText, out var target, out var targetPointer))
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.UnknownReference,
                $"The local reference '{referenceText}' does not resolve.",
                JsonPointers.Property(pointer, "$ref"));
            return null;
        }

        if (_activePointers.Contains(targetPointer))
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.CircularReference,
                $"The local reference '{referenceText}' is recursive.",
                JsonPointers.Property(pointer, "$ref"));
            return null;
        }

        // UGG override: UGG7001
        // Why: the referenced schema's first level is the level of the reference, so it counts once.
        if (_compiledByPointer.TryGetValue(targetPointer, out var compiled)
            && depth + compiled.InstanceDepth - 1 > Limits.MaxSchemaDepth)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.SchemaTooDeep,
                $"The referenced schema exceeds the maximum depth of {Limits.MaxSchemaDepth} at this use.",
                JsonPointers.Property(pointer, "$ref"));
            return null;
        }

        var resolved = CompileNode(target, targetPointer, depth);
        return resolved is null || description is null
            ? resolved
            : resolved with { Description = description };
    }

    [UnnecessaryGuardGuard.GuardBoundary]
    private SchemaNode CompileObject(
        JsonElement schema,
        string pointer,
        int depth,
        int id,
        string? description)
    {
        if (!schema.TryGetProperty("additionalProperties", out var additional)
            || additional.ValueKind != JsonValueKind.False)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.OpenObject,
                "Every object schema must set additionalProperties to false.",
                JsonPointers.Property(pointer, "additionalProperties"));
        }

        var requiredNames = _keywords.ReadRequiredNames(schema, pointer);
        var properties = new List<SchemaProperty>();

        if (schema.TryGetProperty("properties", out var propertySchemas))
        {
            if (propertySchemas.ValueKind != JsonValueKind.Object)
            {
                _context.Add(
                    ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                    "Object properties must be a JSON object.",
                    JsonPointers.Property(pointer, "properties"));
            }
            else
            {
                _keywords.CheckUniqueProperties(
                    propertySchemas.EnumerateObject(),
                    JsonPointers.Property(pointer, "properties"));
                var entries = propertySchemas.EnumerateObject().ToArray();
                if (entries.Length > Limits.MaxPropertiesPerObject)
                {
                    _context.Add(
                        ToolEnvelopePlanDiagnosticCode.TooManyProperties,
                        $"The object has {entries.Length} properties; the plan limit is "
                        + $"{Limits.MaxPropertiesPerObject}.",
                        JsonPointers.Property(pointer, "properties"));
                }

                var knownNames = new HashSet<string>(entries.Select(entry => entry.Name), StringComparer.Ordinal);
                foreach (var requiredName in requiredNames)
                {
                    if (!knownNames.Contains(requiredName))
                    {
                        _context.Add(
                            ToolEnvelopePlanDiagnosticCode.InvalidRequiredProperty,
                            $"Required property '{requiredName}' is not declared in properties.",
                            JsonPointers.Property(pointer, "required"));
                    }
                }

                foreach (var entry in entries)
                {
                    var propertyPointer = JsonPointers.Property(
                        JsonPointers.Property(pointer, "properties"),
                        entry.Name);
                    var child = CompileNode(entry.Value, propertyPointer, depth + 1);
                    if (child is not null)
                    {
                        properties.Add(new SchemaProperty(
                            entry.Name,
                            child,
                            requiredNames.Contains(entry.Name)));
                    }
                }
            }
        }
        else if (requiredNames.Count > 0)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidRequiredProperty,
                "A schema with required names must declare properties.",
                JsonPointers.Property(pointer, "required"));
        }

        return new SchemaNode
        {
            Id = id,
            Kind = SchemaKind.Object,
            InstanceDepth = properties.Count == 0
                ? 1
                : 1 + properties.Max(property => property.Schema.InstanceDepth),
            Description = description,
            Properties = properties.AsReadOnly(),
        };
    }

    [UnnecessaryGuardGuard.GuardBoundary]
    private SchemaNode? CompileArray(
        JsonElement schema,
        string pointer,
        int depth,
        int id,
        string? description)
    {
        if (!schema.TryGetProperty("items", out var items))
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidSchema,
                "An array schema must declare one item schema.",
                JsonPointers.Property(pointer, "items"));
            return null;
        }

        var minimum = _keywords.ReadNonNegativeInteger(schema, "minItems", pointer, 0);
        var declaredMaximum = _keywords.ReadNonNegativeInteger(
            schema,
            "maxItems",
            pointer,
            Limits.MaxGeneratedArrayItems);
        var maximum = Math.Min(declaredMaximum, Limits.MaxGeneratedArrayItems);
        if (minimum > maximum)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                $"Array minItems {minimum} exceeds its effective maximum {maximum}.",
                pointer);
        }

        var itemNode = CompileNode(items, JsonPointers.Property(pointer, "items"), depth + 1);
        return itemNode is null
            ? null
            : new SchemaNode
            {
                Id = id,
                Kind = SchemaKind.Array,
                InstanceDepth = 1 + itemNode.InstanceDepth,
                Description = description,
                Items = itemNode,
                MinimumItems = minimum,
                MaximumItems = maximum,
            };
    }

    private SchemaNode CompileString(
        JsonElement schema,
        string pointer,
        int id,
        string? description,
        IReadOnlyList<JsonElement> enumeration,
        JsonElement? constant,
        bool allowsNull)
    {
        var minimum = _keywords.ReadNonNegativeInteger(schema, "minLength", pointer, 0);
        var declaredMaximum = _keywords.ReadNonNegativeInteger(
            schema,
            "maxLength",
            pointer,
            int.MaxValue);
        var maximum = Math.Min(declaredMaximum, Limits.MaxGeneratedStringCharacters);
        if (minimum > maximum)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                $"String minLength {minimum} exceeds its effective maximum {maximum}.",
                pointer);
        }

        // A value outside the schema's own bounds can never be valid and is left out. A valid
        // value that only the plan limit excludes is refused, so that nothing is dropped unseen.
        var effectiveEnumeration = new List<JsonElement>();
        var exceededLimit = false;
        for (var index = 0; index < enumeration.Count; index++)
        {
            var value = enumeration[index];
            if (allowsNull && value.ValueKind == JsonValueKind.Null)
            {
                effectiveEnumeration.Add(value);
                continue;
            }

            if (value.ValueKind != JsonValueKind.String)
                continue;

            var text = JsonStringUnicode.Text(value);
            var length = text.EnumerateRunes().Count();
            if (length < minimum || length > declaredMaximum)
                continue;

            if (length <= Limits.MaxGeneratedStringCharacters)
            {
                effectiveEnumeration.Add(value);
                continue;
            }

            exceededLimit = true;
            AddOverLimit(
                "enum",
                text,
                length,
                nameof(ToolEnvelopeLimits.MaxGeneratedStringCharacters),
                Limits.MaxGeneratedStringCharacters,
                JsonPointers.Index(JsonPointers.Property(pointer, "enum"), index));
        }

        if (enumeration.Count > 0 && effectiveEnumeration.Count == 0 && !exceededLimit)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                "No enum value satisfies the effective string length constraints.",
                pointer);
        }

        if (constant is { ValueKind: JsonValueKind.String } stringConstant)
        {
            var text = JsonStringUnicode.Text(stringConstant);
            var length = text.EnumerateRunes().Count();
            if (length < minimum || length > declaredMaximum)
            {
                _context.Add(
                    ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                    "The const value does not satisfy the effective string length constraints.",
                    JsonPointers.Property(pointer, "const"));
            }
            else if (length > Limits.MaxGeneratedStringCharacters)
            {
                AddOverLimit(
                    "const",
                    text,
                    length,
                    nameof(ToolEnvelopeLimits.MaxGeneratedStringCharacters),
                    Limits.MaxGeneratedStringCharacters,
                    JsonPointers.Property(pointer, "const"));
            }
        }

        return new SchemaNode
        {
            Id = id,
            Kind = SchemaKind.String,
            InstanceDepth = 1,
            Description = description,
            MinimumLength = minimum,
            MaximumLength = maximum,
            EnumValues = effectiveEnumeration.AsReadOnly(),
            Constant = constant,
        };
    }

    private SchemaNode CompileNumber(
        JsonElement schema,
        string pointer,
        int id,
        SchemaKind kind,
        string? description,
        IReadOnlyList<JsonElement> enumeration,
        JsonElement? constant,
        bool allowsNull)
    {
        var minimum = _keywords.ReadBound(schema, "minimum", pointer, out var minimumText);
        var maximum = _keywords.ReadBound(schema, "maximum", pointer, out var maximumText);
        if (minimum is { } lower && maximum is { } upper && lower.CompareTo(upper) > 0)
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                $"Numeric minimum {minimumText} exceeds maximum {maximumText}.",
                pointer);
        }
        else if (enumeration.Count == 0 && constant is null
                 && !CanGenerateNumber(kind, minimum, maximum))
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                $"No {(kind == SchemaKind.Integer ? "integer" : "number")} with minimum "
                + $"{minimumText ?? "none"} and maximum {maximumText ?? "none"} can be generated. "
                + "The grammar writes no exponent, ToolEnvelopeLimits.MaxGeneratedNumberCharacters "
                + $"is {Limits.MaxGeneratedNumberCharacters}, and at most half of the characters are "
                + "decimals. Widen the range, raise that limit in ToolEnvelopePlanOptions.Limits, "
                + "or list the values in an enum.",
                pointer);
        }

        var effectiveEnumeration = new List<JsonElement>();
        var exceededLimit = false;
        for (var index = 0; index < enumeration.Count; index++)
        {
            var value = enumeration[index];
            if (allowsNull && value.ValueKind == JsonValueKind.Null)
            {
                effectiveEnumeration.Add(value);
                continue;
            }

            if (!SchemaKeywordReader.TryReadNumber(value, out var number)
                || IsOutside(number, minimum, maximum))
            {
                continue;
            }

            var normalized = NormalizeNumber(value);
            var characters = normalized.GetRawText().Length;
            if (characters <= Limits.MaxGeneratedNumberCharacters)
            {
                effectiveEnumeration.Add(normalized);
                continue;
            }

            exceededLimit = true;
            AddOverLimit(
                "enum",
                value.GetRawText(),
                characters,
                nameof(ToolEnvelopeLimits.MaxGeneratedNumberCharacters),
                Limits.MaxGeneratedNumberCharacters,
                JsonPointers.Index(JsonPointers.Property(pointer, "enum"), index));
        }

        // A list whose only problem is the decimal range was already refused for that.
        if (enumeration.Count > 0 && effectiveEnumeration.Count == 0 && !exceededLimit
            && !enumeration.All(SchemaKeywordReader.IsOutsideDecimalRange))
        {
            _context.Add(
                ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                "No enum value satisfies the numeric bounds.",
                pointer);
        }

        JsonElement? effectiveConstant = constant;
        if (constant is { } numericConstant
            && SchemaKeywordReader.TryReadNumber(numericConstant, out var constantNumber))
        {
            effectiveConstant = NormalizeNumber(numericConstant);
            if (IsOutside(constantNumber, minimum, maximum))
            {
                _context.Add(
                    ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
                    "The const value does not satisfy the numeric bounds.",
                    JsonPointers.Property(pointer, "const"));
            }

            var literalCharacters = effectiveConstant.Value.GetRawText().Length;
            if (literalCharacters > Limits.MaxGeneratedNumberCharacters)
            {
                AddOverLimit(
                    "const",
                    numericConstant.GetRawText(),
                    literalCharacters,
                    nameof(ToolEnvelopeLimits.MaxGeneratedNumberCharacters),
                    Limits.MaxGeneratedNumberCharacters,
                    JsonPointers.Property(pointer, "const"));
            }
        }

        return new SchemaNode
        {
            Id = id,
            Kind = kind,
            InstanceDepth = 1,
            Description = description,
            Minimum = minimum,
            Maximum = maximum,
            MinimumText = minimumText,
            MaximumText = maximumText,
            EnumValues = effectiveEnumeration.AsReadOnly(),
            Constant = effectiveConstant,
        };
    }

    // Whether the grammar can write a number in the range, by rounding the bound nearest to zero
    // away from it.
    private bool CanGenerateNumber(SchemaKind kind, ExactNumber? minimum, ExactNumber? maximum)
    {
        var negative = maximum is { Sign: < 0 };
        if ((negative ? maximum : minimum) is not { } nearest || (!negative && nearest.Sign <= 0))
            return true;

        nearest = nearest with { Negative = false };
        var farthest = (negative ? minimum : maximum) is { } bound
            ? bound with { Negative = false }
            : (ExactNumber?)null;
        var characters = Limits.MaxGeneratedNumberCharacters - (negative ? 1 : 0);
        var (whole, fraction) = GrammarBuilder.DecimalDigits(characters);
        return Fits(characters, 0) || (kind == SchemaKind.Number && Fits(whole, fraction));

        bool Fits(int wholeDigits, int decimals)
        {
            var number = nearest.RoundUp(decimals);
            return number.Digits.Length + number.Exponent <= wholeDigits
                   && !IsOutside(number, null, farthest);
        }
    }

    private static bool IsOutside(ExactNumber number, ExactNumber? minimum, ExactNumber? maximum) =>
        minimum is { } lower && number.CompareTo(lower) < 0
        || maximum is { } upper && number.CompareTo(upper) > 0;

    private void AddOverLimit(
        string constraintName,
        string value,
        int length,
        string limitName,
        int limit,
        string literalPointer)
    {
        var preview = DiagnosticPreview.Create(value, Limits.MaxDiagnosticPreviewCharacters);
        _context.Add(
            ToolEnvelopePlanDiagnosticCode.InvalidConstraint,
            $"The {constraintName} value '{preview}' needs {length} characters, but "
            + $"ToolEnvelopeLimits.{limitName} is {limit}, so it could never be generated. Raise "
            + "that limit in ToolEnvelopePlanOptions.Limits, or shorten the value.",
            literalPointer);
    }

    // A whole number in plain digits if they fit the limit, because GetInt32 refuses 1E3.
    // Otherwise the shortest exact text, which can be the schema author's own.
    private JsonElement NormalizeNumber(JsonElement value)
    {
        var raw = value.GetRawText();
        var number = ExactNumber.Parse(raw);
        if (number.IsInteger && number.WholeText() is var digits
            && digits.Length <= Limits.MaxGeneratedNumberCharacters)
        {
            return ParseNumber(digits);
        }

        var shortest = number.ToJsonText();
        return raw.Length < shortest.Length ? value.Clone() : ParseNumber(shortest);
    }

    private static JsonElement ParseNumber(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    // A reference is a URI fragment, so it is percent-decoded as a whole before it is split
    // (RFC 6901, section 6). The text as written is tried second, so that a name that holds
    // such an escape literally stays reachable.
    private bool TryResolveReference(
        string reference,
        out JsonElement target,
        out string pointer) =>
        (PercentDecode(reference) is { } decoded
         && TryResolvePointer(decoded, out target, out pointer))
        || TryResolvePointer(reference, out target, out pointer);

    private bool TryResolvePointer(
        string reference,
        out JsonElement target,
        out string pointer)
    {
        target = Tool.Parameters;
        pointer = string.Empty;
        if (reference == "#")
            return true;

        if (!reference.StartsWith("#/", StringComparison.Ordinal))
            return false;

        foreach (var encodedSegment in reference[2..].Split('/'))
        {
            if (!JsonPointers.TryUnescape(encodedSegment, out var segment))
                return false;
            if (target.ValueKind == JsonValueKind.Object)
            {
                if (!target.TryGetProperty(segment, out target))
                    return false;
            }
            else if (target.ValueKind == JsonValueKind.Array
                      && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                      && (segment == "0" || segment[0] != '0')
                     && index < target.GetArrayLength())
            {
                target = target[index];
            }
            else
            {
                return false;
            }

            pointer = JsonPointers.Property(pointer, segment);
        }

        return true;
    }

    // Null when nothing is escaped, an escape is malformed, or the bytes are not UTF-8.
    private static string? PercentDecode(string text)
    {
        if (!text.Contains('%', StringComparison.Ordinal))
            return null;

        var bytes = Encoding.UTF8.GetBytes(text);
        var length = 0;
        for (var index = 0; index < bytes.Length; index++)
        {
            var value = bytes[index];
            if (value == '%')
            {
                // UGG override: UGG7001
                // Why: a percent escape is the percent sign and two hex digits.
                if (index + 2 >= bytes.Length
                    || !Uri.IsHexDigit((char)bytes[index + 1])
                    || !Uri.IsHexDigit((char)bytes[index + 2]))
                {
                    return null;
                }

                value = (byte)((Uri.FromHex((char)bytes[index + 1]) << 4)
                               | Uri.FromHex((char)bytes[index + 2]));
                // UGG override: UGG7001
                // Why: moves past the two hex digits of the escape just read.
                index += 2;
            }

            bytes[length++] = value;
        }

        return Utf8.IsValid(bytes.AsSpan(0, length))
            ? Encoding.UTF8.GetString(bytes, 0, length)
            : null;
    }
}
