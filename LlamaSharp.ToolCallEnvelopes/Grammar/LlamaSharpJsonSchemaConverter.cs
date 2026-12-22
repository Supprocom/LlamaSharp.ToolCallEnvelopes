using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace LlamaSharp.ToolCallEnvelopes;

/// <summary>
/// Converts a JSON Schema document into a GBNF grammar that
/// <see cref="LLama.Sampling.Grammar"/> can apply via
/// <see cref="LLama.Sampling.DefaultSamplingPipeline.Grammar"/>.
/// <para>
/// C# port of llama.cpp's reference <c>json-schema-to-grammar</c>.
/// Covers the OpenAI strict-mode structured-output profile plus a
/// pragmatic superset of common non-strict keywords. See
/// <c>docs/internal/llamasharp-json-schema-plan.md</c> for the full
/// coverage matrix.
/// </para>
/// <para>
/// Callers on the tool-calling paths must <em>not</em> consult this
/// converter: the tool envelope grammar
/// (<see cref="LlamaSharpToolGrammar"/>) always takes precedence.
/// </para>
/// </summary>
public static class LlamaSharpJsonSchemaConverter
{
    /// <summary>Hard cap on rules per conversion. Pathologically large
    /// schemas are forced to fall back to the generic JSON grammar.</summary>
    private const int MaxRulesPerConversion = 256;

    /// <summary>Cap on optional-property cartesian enumeration before
    /// collapsing to "required-first, optional-any-order".</summary>
    private const int OptionalCartesianCap = 4;

    /// <summary>Small-integer window within which numeric range
    /// constraints are enforced via literal alternation.</summary>
    private const int NumericRangeWindowMin = -9999;
    private const int NumericRangeWindowMax = 9999;
    private const int NumericRangeMaxCount = 64;

    /// <summary>Small-string length window within which minLength/maxLength
    /// are enforced via character-class repetition.</summary>
    private const int StringLengthWindowMax = 64;

    /// <summary>Array repetition relax threshold. Lower bounds above
    /// this collapse to <c>+</c>.</summary>
    private const int ArrayLowerBoundCap = 8;

    // The validation and applicator keywords of draft 7 and 2020-12, by the
    // type of value they apply to. Anything else is an annotation or unknown,
    // and JSON Schema says to ignore it.
    private static readonly string[] AnyTypeKeywords =
    [
        "type", "enum", "const", "$ref", "$dynamicRef", "$recursiveRef",
        "allOf", "anyOf", "oneOf", "not", "if", "then", "else",
    ];

    private static readonly string[] NumberKeywords =
    [
        "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "multipleOf",
    ];

    private static readonly string[] StringKeywords =
    [
        "minLength", "maxLength", "pattern", "format",
    ];

    private static readonly string[] ArrayKeywords =
    [
        "items", "prefixItems", "additionalItems", "unevaluatedItems",
        "contains", "minContains", "maxContains", "minItems", "maxItems", "uniqueItems",
    ];

    private static readonly string[] ObjectKeywords =
    [
        "properties", "patternProperties", "additionalProperties", "unevaluatedProperties",
        "propertyNames", "required", "dependentRequired", "dependentSchemas",
        "dependencies", "minProperties", "maxProperties",
    ];

    private static IEnumerable<string> KeywordsFor(string type) => type switch
    {
        "number" or "integer" => NumberKeywords,
        "string" => StringKeywords,
        "array" => ArrayKeywords,
        "object" => ObjectKeywords,
        _ => [],
    };

    // What the grammar for each type really enforces.
    private static string[] HandledFor(string type) => type switch
    {
        "number" or "integer" => ["type", "minimum", "maximum"],
        "string" => ["type", "minLength", "maxLength", "pattern", "format"],
        // Items in tuple form are all that is written, and in any other form
        // additionalItems has no effect.
        "array" => ["type", "items", "additionalItems", "minItems", "maxItems"],
        "object" => ["type", "properties", "required", "additionalProperties"],
        _ => ["type"],
    };

    private static IEnumerable<string> AllKeywords =>
        AnyTypeKeywords.Concat(NumberKeywords).Concat(StringKeywords)
            .Concat(ArrayKeywords).Concat(ObjectKeywords);

    // The keywords that can have an effect beside the declared type.
    private static IEnumerable<string> ApplicableKeywords(JsonElement schema)
    {
        var types = DeclaredTypes(schema);
        return types.Count == 0
            ? AllKeywords
            : AnyTypeKeywords.Concat(types.SelectMany(KeywordsFor));
    }

    // Empty when no type is declared, or not as a string or array of strings.
    internal static List<string> DeclaredTypes(JsonElement schema)
    {
        var types = new List<string>();
        if (!schema.TryGetProperty("type", out var type))
            return types;

        if (type.ValueKind == JsonValueKind.String)
        {
            types.Add(type.GetString()!);
        }
        else if (type.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in type.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.String)
                    return [];
                types.Add(entry.GetString()!);
            }
        }

        return types;
    }

    // No type, but keywords that only say something about an object. It is
    // then treated as one, as the root of a tool's parameters is.
    internal static bool IsUntypedObject(JsonElement schema) =>
        !schema.TryGetProperty("type", out _)
        && (schema.TryGetProperty("properties", out _)
            || schema.TryGetProperty("required", out _)
            || schema.TryGetProperty("additionalProperties", out _))
        && !NumberKeywords.Concat(StringKeywords).Concat(ArrayKeywords)
            .Any(keyword => schema.TryGetProperty(keyword, out _));

    private static bool HasType(JsonElement value, string type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => JsonNumbers.TryGetWhole(value, out _),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => false,
    };

    // A value of the wrong kind would be passed over, so it is not enforced.
    private static void TrackObjectValues(JsonElement schema, string pointer, Action<string> track)
    {
        if (schema.TryGetProperty("properties", out var properties)
            && properties.ValueKind != JsonValueKind.Object)
        {
            track($"{pointer}/properties (invalid kind)");
        }

        if (schema.TryGetProperty("required", out var required)
            && (required.ValueKind != JsonValueKind.Array
                || required.EnumerateArray().Any(entry => entry.ValueKind != JsonValueKind.String)))
        {
            track($"{pointer}/required (invalid kind)");
        }

        if (schema.TryGetProperty("additionalProperties", out var additional)
            && additional.ValueKind is not (JsonValueKind.Object or JsonValueKind.True or JsonValueKind.False))
        {
            track($"{pointer}/additionalProperties (invalid kind)");
        }
    }

    // allOf shallow merge — only for the common "object with combined
    // properties/required" pattern. Null when it cannot be merged; whatever a
    // merge would lose is given to track.
    internal static JsonElement? TryMergeAllOf(JsonElement allOfEl, string pointer, Action<string> track)
    {
        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var required = new HashSet<string>(StringComparer.Ordinal);
        var closed = new List<(string Pointer, HashSet<string> Names)>();
        var index = 0;

        foreach (var branch in allOfEl.EnumerateArray())
        {
            var branchPointer = $"{pointer}/allOf/{index++}";
            if (branch.ValueKind != JsonValueKind.Object) return null;
            if (branch.TryGetProperty("$ref", out _)) return null;
            if (branch.TryGetProperty("anyOf", out _) ||
                branch.TryGetProperty("oneOf", out _) ||
                branch.TryGetProperty("allOf", out _) ||
                branch.TryGetProperty("not", out _)) return null;

            var types = DeclaredTypes(branch);
            if (types.Count > 0 && !types.Contains("object"))
                return null;
            if (types.Count == 0 && branch.TryGetProperty("type", out _))
                track($"{branchPointer}/type (invalid kind)");

            // Keywords for other types have no effect on an object.
            foreach (var keyword in AnyTypeKeywords.Concat(ObjectKeywords))
            {
                if (keyword is not ("type" or "properties" or "required" or "additionalProperties")
                    && branch.TryGetProperty(keyword, out _))
                {
                    track($"{branchPointer}/{keyword} (lost in allOf)");
                }
            }

            TrackObjectValues(branch, branchPointer, track);

            var names = new HashSet<string>(StringComparer.Ordinal);
            if (branch.TryGetProperty("properties", out var p) &&
                p.ValueKind == JsonValueKind.Object)
            {
                foreach (var pp in p.EnumerateObject())
                {
                    names.Add(pp.Name);
                    if (properties.TryGetValue(pp.Name, out var earlier)
                        && !JsonElement.DeepEquals(earlier, pp.Value))
                    {
                        track($"{branchPointer}/properties/{pp.Name} (differs between allOf branches)");
                    }

                    properties[pp.Name] = pp.Value;
                }
            }

            if (branch.TryGetProperty("required", out var r) &&
                r.ValueKind == JsonValueKind.Array)
                foreach (var rr in r.EnumerateArray())
                    if (rr.ValueKind == JsonValueKind.String)
                        required.Add(rr.GetString()!);

            if (branch.TryGetProperty("additionalProperties", out var additional))
            {
                if (additional.ValueKind == JsonValueKind.False)
                    closed.Add((branchPointer, names));
                else if (additional.ValueKind == JsonValueKind.Object
                         && AllKeywords.Any(k => additional.TryGetProperty(k, out _)))
                    track($"{branchPointer}/additionalProperties (lost in allOf)");
            }
        }

        if (index == 0) return null;

        foreach (var (branchPointer, names) in closed)
        {
            if (properties.Keys.Any(name => !names.Contains(name)))
                track($"{branchPointer}/additionalProperties (forbids a property of another allOf branch)");
        }

        // Synthesize a merged object JSON and reparse.
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "object");
            w.WritePropertyName("properties");
            w.WriteStartObject();
            foreach (var (k, v) in properties)
            {
                w.WritePropertyName(k);
                v.WriteTo(w);
            }
            w.WriteEndObject();
            if (required.Count > 0)
            {
                w.WritePropertyName("required");
                w.WriteStartArray();
                foreach (var name in required) w.WriteStringValue(name);
                w.WriteEndArray();
            }
            if (closed.Count > 0)
                w.WriteBoolean("additionalProperties", false);
            w.WriteEndObject();
        }
        using var doc = JsonDocument.Parse(ms.ToArray());
        return doc.RootElement.Clone();
    }

    /// <summary>LRU cache of converted grammars keyed on the SHA-256 of
    /// the schema's minified JSON. Bounded so steady-state memory stays
    /// flat regardless of unique-schema churn.</summary>
    private static readonly ConcurrentDictionary<string, CacheEntry> _grammarCache = new();
    private static long _cacheTick;
    private const int CacheCapacity = 256;

    private sealed record CacheEntry(bool Success, string Grammar, string[] Unsupported, long LastUsed);

    /// <summary>
    /// Attempts to convert <paramref name="schema"/> into a GBNF grammar
    /// whose root rule is named <c>root</c>.
    /// </summary>
    public static bool TryConvert(
        JsonElement schema,
        out string grammar,
        out IReadOnlyList<string> unsupportedKeywords)
    {
        grammar = string.Empty;
        unsupportedKeywords = Array.Empty<string>();

        if (schema.ValueKind != JsonValueKind.Object)
        {
            unsupportedKeywords = new[] { "/ (non-object schema root)" };
            return false;
        }

        if (!JsonUnicode.IsValid(schema))
        {
            unsupportedKeywords = new[] { "/ (invalid Unicode)" };
            return false;
        }

        var cacheKey = ComputeCacheKey(schema);
        if (_grammarCache.TryGetValue(cacheKey, out var cached))
        {
            _grammarCache[cacheKey] = cached with { LastUsed = Interlocked.Increment(ref _cacheTick) };
            unsupportedKeywords = cached.Unsupported;
            if (cached.Success)
            {
                grammar = cached.Grammar;
                return true;
            }
            return false;
        }

        var walker = new SchemaWalker(schema, prefix: string.Empty);
        var ok = walker.TryBuild(out var built, out var unsupportedList);
        var unsupportedArr = unsupportedList.ToArray();

        // How deep the stack reaches depends on the calling thread, so that
        // refusal is not kept for other callers.
        if (!walker.StackExceeded)
        {
            _grammarCache[cacheKey] = new CacheEntry(
                ok, ok ? built : string.Empty, unsupportedArr,
                Interlocked.Increment(ref _cacheTick));
            TrimCache();
        }

        unsupportedKeywords = unsupportedArr;
        if (!ok) return false;

        grammar = built;
        return true;
    }

    /// <summary>
    /// Attempts to convert <paramref name="schema"/> into a GBNF
    /// <em>fragment</em> whose rules are prefixed with
    /// <paramref name="prefix"/> so the result can be spliced into a
    /// larger composite grammar (per-tool strict-mode arguments).
    /// <para>
    /// The returned <paramref name="rulesBody"/> contains only the rule
    /// lines produced by this schema — no <c>root ::=</c> line and no
    /// shared JSON primitives block. The caller is responsible for
    /// emitting the primitives fragment (<see cref="LlamaSharpJsonGrammars.BuildJsonValueGrammarFragment"/>)
    /// exactly once for the combined grammar, and for wiring
    /// <paramref name="topRuleName"/> into its own root.
    /// </para>
    /// </summary>
    public static bool TryConvertFragment(
        JsonElement schema,
        string prefix,
        out string topRuleName,
        out string rulesBody,
        out IReadOnlyList<string> unsupportedKeywords)
    {
        topRuleName = string.Empty;
        rulesBody = string.Empty;
        unsupportedKeywords = Array.Empty<string>();

        if (schema.ValueKind != JsonValueKind.Object)
        {
            unsupportedKeywords = new[] { "/ (non-object schema root)" };
            return false;
        }

        if (!JsonUnicode.IsValid(schema))
        {
            unsupportedKeywords = new[] { "/ (invalid Unicode)" };
            return false;
        }

        var walker = new SchemaWalker(schema, prefix ?? string.Empty);
        if (!walker.TryBuildFragment(out var top, out var body, out var unsupportedList))
        {
            unsupportedKeywords = unsupportedList.ToArray();
            return false;
        }

        topRuleName = top;
        rulesBody = body;
        unsupportedKeywords = unsupportedList.ToArray();
        return true;
    }

    private static void TrimCache()
    {
        if (_grammarCache.Count <= CacheCapacity) return;
        var oldest = _grammarCache
            .OrderBy(kvp => kvp.Value.LastUsed)
            .Take(_grammarCache.Count - CacheCapacity)
            .Select(kvp => kvp.Key)
            .ToArray();
        foreach (var key in oldest)
            _grammarCache.TryRemove(key, out _);
    }

    private static string ComputeCacheKey(JsonElement schema)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms))
        {
            schema.WriteTo(writer);
        }
        var bytes = SHA256.HashData(ms.ToArray());
        return Convert.ToHexString(bytes);
    }

    // ═══════════════════════════════════════════════════════════════════
    // SchemaWalker — owns mutable state for a single conversion call.
    // ═══════════════════════════════════════════════════════════════════
    private sealed class SchemaWalker
    {
        private readonly JsonElement _root;
        private readonly string _prefix;
        private readonly SchemaDefinitions _definitions;
        private readonly List<(string Name, string Body)> _rules = new();
        private readonly Dictionary<string, string> _nameByContentHash = new(StringComparer.Ordinal);
        private readonly HashSet<string> _reservedNames = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _refToRuleName = new(StringComparer.Ordinal);
        private readonly List<string> _unsupported = new();
        private readonly HashSet<string> _unsupportedSet = new(StringComparer.Ordinal);

        // Each location repeats the names above it, so the list is limited by
        // its characters: about the schema's own length, and never less than
        // a floor that keeps small schemas listed in full.
        private readonly int _listLimit;
        private long _listedCharacters;
        private bool _listCut;
        private bool _ruleCountExceeded;

        public bool StackExceeded { get; private set; }

        // The reference whose target is being read for the current value, and
        // the references it reaches for that same value.
        private string? _reference;
        private long _repetitions;
        private readonly List<(string From, string To)> _sameValueReferences = new();

        public SchemaWalker(JsonElement root, string prefix = "")
        {
            _root = root;
            _listLimit = Math.Max(root.GetRawText().Length, LlamaSharpRegexToGrammar.MaxQuantifierBound);
            _prefix = prefix ?? string.Empty;
            _definitions = new SchemaDefinitions(root);

            foreach (var reserved in new[]
            {
                "root", "ws", "value", "object", "object-kv", "array",
                "string", "char", "number", "integer", "boolean", "null-lit",
            })
            {
                _reservedNames.Add(reserved);
            }
        }

        public bool TryBuild(out string grammar, out IReadOnlyList<string> unsupported)
        {
            grammar = string.Empty;
            unsupported = _unsupported;
            try
            {
                var topRule = Visit(_root, "/", "top");
                if (_ruleCountExceeded || topRule is null) return false;
                TrackReferenceLoops();

                var sb = new StringBuilder();
                sb.AppendLine($"root ::= ws {topRule} ws");
                foreach (var (name, body) in _rules)
                    sb.AppendLine($"{name} ::= {body}");

                // Primitives are always appended so rules that reference
                // value/string/number/etc. compile regardless of order.
                sb.AppendLine(LlamaSharpJsonGrammars.BuildJsonValueGrammarFragment());

                grammar = sb.ToString();
                return true;
            }
            catch (ConversionAbortedException)
            {
                return false;
            }
        }

        /// <summary>
        /// Builds the rule body without emitting a <c>root</c> line or
        /// the shared primitives fragment. Used when the result will
        /// be spliced into a composite grammar whose caller already
        /// owns a single <c>root</c> and appends the primitives once.
        /// </summary>
        public bool TryBuildFragment(
            out string topRuleName,
            out string rulesBody,
            out IReadOnlyList<string> unsupported)
        {
            topRuleName = string.Empty;
            rulesBody = string.Empty;
            unsupported = _unsupported;
            try
            {
                var topRule = Visit(_root, "/", "top");
                if (_ruleCountExceeded || topRule is null) return false;
                TrackReferenceLoops();

                var sb = new StringBuilder();
                foreach (var (name, body) in _rules)
                    sb.AppendLine($"{name} ::= {body}");

                topRuleName = topRule;
                rulesBody = sb.ToString();
                return true;
            }
            catch (ConversionAbortedException)
            {
                return false;
            }
        }

        private sealed class ConversionAbortedException : Exception { }

        // ───────────────────────────────────────────────────────────────
        // Visit: returns the rule name for a subschema, emitting rules
        // as needed. `pointer` is the JSON-pointer location used for
        // unsupported-keyword diagnostics. `hint` is a rule-name seed.
        // ───────────────────────────────────────────────────────────────
        private string Visit(JsonElement schema, string pointer, string hint)
        {
            // A stack overflow ends the process and cannot be caught.
            if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            {
                StackExceeded = true;
                TrackUnsupported($"{pointer} (nested too deeply)");
                throw new ConversionAbortedException();
            }

            if (_rules.Count >= MaxRulesPerConversion)
            {
                _ruleCountExceeded = true;
                throw new ConversionAbortedException();
            }

            if (schema.ValueKind == JsonValueKind.True)
                return EmitPrimitiveRef("value");
            if (schema.ValueKind == JsonValueKind.False)
            {
                TrackUnsupported($"{pointer} (false schema)");
                return EmitPrimitiveRef("value");
            }
            if (schema.ValueKind != JsonValueKind.Object)
            {
                TrackUnsupported($"{pointer} (non-object subschema)");
                return EmitPrimitiveRef("value");
            }

            // $ref short-circuits everything else (spec-mandated).
            if (schema.TryGetProperty("$ref", out var refProp) &&
                refProp.ValueKind == JsonValueKind.String)
            {
                TrackBeside(schema, pointer, "$ref", typeAdded: false);
                return VisitRef(refProp.GetString()!, pointer);
            }

            // enum / const produce literal alternations at any level.
            if (schema.TryGetProperty("const", out var constEl))
            {
                TrackBeside(schema, pointer, "const", TypeCovers(schema, [constEl]));
                return EmitEnum(new[] { constEl }, pointer, hint);
            }
            if (schema.TryGetProperty("enum", out var enumEl) &&
                enumEl.ValueKind == JsonValueKind.Array)
            {
                var values = enumEl.EnumerateArray().ToArray();
                TrackBeside(schema, pointer, "enum", TypeCovers(schema, values));
                return EmitEnum(values, pointer, hint);
            }

            // Composition.
            if (schema.TryGetProperty("anyOf", out var anyOfEl) &&
                anyOfEl.ValueKind == JsonValueKind.Array)
            {
                TrackBeside(schema, pointer, "anyOf", BranchesDeclareType(schema, anyOfEl));
                return EmitUnion(anyOfEl, pointer, hint, isOneOf: false);
            }
            if (schema.TryGetProperty("oneOf", out var oneOfEl) &&
                oneOfEl.ValueKind == JsonValueKind.Array)
            {
                TrackUnsupported($"{pointer}/oneOf (relaxed to anyOf)");
                TrackBeside(schema, pointer, "oneOf", typeAdded: false);
                return EmitUnion(oneOfEl, pointer, hint, isOneOf: true);
            }
            if (schema.TryGetProperty("allOf", out var allOfEl) &&
                allOfEl.ValueKind == JsonValueKind.Array)
            {
                var merged = TryMergeAllOf(allOfEl, pointer, TrackUnsupported);
                TrackBeside(schema, pointer, "allOf", merged.HasValue
                    && schema.TryGetProperty("type", out var allOfType)
                    && allOfType.ValueKind == JsonValueKind.String
                    && allOfType.GetString() == "object");
                if (merged.HasValue)
                    return Visit(merged.Value, pointer, hint);
                TrackUnsupported($"{pointer}/allOf (unmergeable; using first branch)");
                var first = allOfEl.EnumerateArray().FirstOrDefault();
                if (first.ValueKind == JsonValueKind.Object)
                    return Visit(first, pointer + "/allOf/0", hint);
                return EmitPrimitiveRef("value");
            }

            // Type-driven dispatch.
            if (schema.TryGetProperty("type", out var typeEl))
            {
                if (typeEl.ValueKind == JsonValueKind.String)
                    return VisitTyped(schema, typeEl.GetString()!, pointer, hint);

                var types = DeclaredTypes(schema);
                if (types.Count > 0)
                {
                    var branches = new List<string>();
                    foreach (var type in types)
                        branches.Add(VisitTyped(schema, type, pointer, hint));
                    return EmitAlternationRule(branches, hint);
                }

                TrackUnsupported($"{pointer}/type (invalid kind)");
            }

            if (IsUntypedObject(schema))
                return VisitTyped(schema, "object", pointer, hint);

            // No type, no composition, no enum → any JSON value.
            TrackUnhandled(schema, pointer, AllKeywords, []);
            return EmitPrimitiveRef("value");
        }

        // A path that reads one keyword leaves every other one unenforced.
        // "type" is the exception where that path already guarantees it.
        private void TrackBeside(JsonElement schema, string pointer, string read, bool typeAdded) =>
            TrackUnhandled(
                schema,
                pointer,
                ApplicableKeywords(schema),
                typeAdded ? [read, "type"] : [read]);

        private void TrackUnhandled(
            JsonElement schema,
            string pointer,
            IEnumerable<string> keywords,
            string[] handled)
        {
            foreach (var keyword in keywords)
            {
                if (!handled.Contains(keyword) && schema.TryGetProperty(keyword, out _))
                    TrackUnsupported($"{pointer}/{keyword}");
            }
        }

        private static bool TypeCovers(JsonElement schema, JsonElement[] values)
        {
            var types = DeclaredTypes(schema);
            return values.All(value => types.Any(type => HasType(value, type)));
        }

        private static bool BranchesDeclareType(JsonElement schema, JsonElement branches)
        {
            if (!schema.TryGetProperty("type", out var type))
                return false;

            return branches.EnumerateArray().All(branch =>
                branch.ValueKind == JsonValueKind.Object
                && branch.TryGetProperty("type", out var own)
                && JsonElement.DeepEquals(own, type));
        }

        // A part of an object or array is a new value. A $ref found there
        // does not lead straight back to the one being read.
        private string VisitInside(JsonElement schema, string pointer, string hint)
        {
            var outer = _reference;
            _reference = null;
            var rule = Visit(schema, pointer, hint);
            _reference = outer;
            return rule;
        }

        // ───────────────────────────────────────────────────────────────
        // Type-specific emitters.
        // ───────────────────────────────────────────────────────────────
        private string VisitTyped(JsonElement schema, string type, string pointer, string hint)
        {
            TrackUnhandled(schema, pointer, AnyTypeKeywords.Concat(KeywordsFor(type)), HandledFor(type));
            return type switch
            {
                "object" => EmitObject(schema, pointer, hint),
                "array" => EmitArray(schema, pointer, hint),
                "string" => EmitString(schema, pointer, hint),
                "number" => EmitNumber(schema, pointer, hint, integerOnly: false),
                "integer" => EmitNumber(schema, pointer, hint, integerOnly: true),
                "boolean" => EmitPrimitiveRef("boolean"),
                "null" => EmitPrimitiveRef("null-lit"),
                _ => TrackUnknownType(pointer, type),
            };
        }

        private string TrackUnknownType(string pointer, string type)
        {
            TrackUnsupported($"{pointer}/type ({type})");
            return EmitPrimitiveRef("value");
        }

        private string EmitObject(JsonElement schema, string pointer, string hint)
        {
            TrackObjectValues(schema, pointer, TrackUnsupported);

            var properties = ReadProperties(schema);
            var required = ReadRequired(schema);
            var (additionalAllowed, additionalSchema) = ReadAdditional(schema);

            // Only declared properties can be made to appear.
            var declared = new HashSet<string>(properties.Select(kv => kv.Key), StringComparer.Ordinal);
            foreach (var name in required)
            {
                if (!declared.Contains(name))
                    TrackUnsupported($"{pointer}/required ({name} is not declared in properties)");
            }

            // Empty object (no props declared; no constraints) → open object.
            if (properties.Count == 0)
            {
                if (additionalAllowed == false)
                {
                    return EmitNamedRule(hint + "-empty-obj", "\"{\" ws \"}\"");
                }
                // The open object writes any value, whatever their schema says.
                if (additionalSchema is { } extra && AllKeywords.Any(k => extra.TryGetProperty(k, out _)))
                    TrackUnsupported($"{pointer}/additionalProperties (no properties are declared)");
                return EmitPrimitiveRef("object");
            }

            // Emit a rule per property value.
            var kvRuleNames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, sub) in properties)
            {
                var valueRule = VisitInside(sub, $"{pointer}/properties/{name}", hint + "-" + Sanitize(name));
                var kvRule = EmitNamedRule(
                    hint + "-kv-" + Sanitize(name),
                    $"{FormatStringLiteral(name)} ws \":\" ws {valueRule}");
                kvRuleNames[name] = kvRule;
            }

            // A name listed twice must still be written only once.
            var reqNames = required.Where(r => kvRuleNames.ContainsKey(r)).Distinct().ToList();
            var optNames = properties.Select(kv => kv.Key)
                .Where(p => !reqNames.Contains(p)).ToList();

            string? extraKvRule = null;
            if (additionalAllowed == true && additionalSchema is null)
            {
                extraKvRule = EmitPrimitiveRef("object-kv");
            }
            else if (additionalSchema.HasValue)
            {
                var extraValue = VisitInside(additionalSchema.Value,
                    $"{pointer}/additionalProperties", hint + "-addl");
                extraKvRule = EmitNamedRule(
                    hint + "-addl-kv",
                    $"string ws \":\" ws {extraValue}");
            }

            return EmitObjectShapeRule(
                kvRuleNames, reqNames, optNames, extraKvRule, hint);
        }

        private string EmitObjectShapeRule(
            Dictionary<string, string> kvRuleNames,
            List<string> reqNames,
            List<string> optNames,
            string? extraKvRule,
            string hint)
        {
            var sb = new StringBuilder();

            if (reqNames.Count == 0 && optNames.Count == 0)
            {
                sb.Append("\"{\" ws \"}\"");
                if (extraKvRule is not null)
                    sb.Append($" | \"{{\" ws {extraKvRule} ( ws \",\" ws {extraKvRule} )* ws \"}}\"");
                return EmitNamedRule(hint + "-obj", sb.ToString());
            }

            var requiredPart = string.Join(" ws \",\" ws ",
                reqNames.Select(n => kvRuleNames[n]));

            // Collect candidates for the optional tail.
            var tailCandidates = optNames.Select(n => kvRuleNames[n]).ToList();
            if (extraKvRule is not null && !tailCandidates.Contains(extraKvRule))
                tailCandidates.Add(extraKvRule);

            if (reqNames.Count > 0 && tailCandidates.Count == 0)
            {
                return EmitNamedRule(hint + "-obj", $"\"{{\" ws {requiredPart} ws \"}}\"");
            }

            if (reqNames.Count == 0 && tailCandidates.Count > 0)
            {
                var optAlt = BuildAlternation(tailCandidates);
                var optKvRule = EmitNamedRule(hint + "-opt-kv", optAlt);
                return EmitNamedRule(
                    hint + "-obj",
                    $"\"{{\" ws \"}}\" | \"{{\" ws {optKvRule} ( ws \",\" ws {optKvRule} )* ws \"}}\"");
            }

            // Required + optional tail.
            var tailAlt = BuildAlternation(tailCandidates);
            var tailKvRule = EmitNamedRule(hint + "-tail-kv", tailAlt);
            return EmitNamedRule(
                hint + "-obj",
                $"\"{{\" ws {requiredPart} ( ws \",\" ws {tailKvRule} )* ws \"}}\"");
        }

        private string EmitArray(JsonElement schema, string pointer, string hint)
        {
            if (schema.TryGetProperty("items", out var anyItems)
                && anyItems.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array
                    or JsonValueKind.True or JsonValueKind.False))
            {
                TrackUnsupported($"{pointer}/items (invalid kind)");
            }

            // Tuple form: items is an array of subschemas.
            if (schema.TryGetProperty("items", out var itemsEl) &&
                itemsEl.ValueKind == JsonValueKind.Array &&
                itemsEl.GetArrayLength() > 0)
            {
                var parts = new List<string>();
                var i = 0;
                foreach (var sub in itemsEl.EnumerateArray())
                {
                    parts.Add(VisitInside(sub, $"{pointer}/items/{i}", hint + $"-i{i}"));
                    i++;
                }
                // Exactly this many items are written, so the limits must agree.
                if (ReadCount(schema, "minItems", pointer) > parts.Count)
                    TrackUnsupported($"{pointer}/minItems (more than the tuple holds)");
                if (ReadCount(schema, "maxItems", pointer) < parts.Count)
                    TrackUnsupported($"{pointer}/maxItems (less than the tuple holds)");
                var tupleBody = "\"[\" ws " +
                    string.Join(" ws \",\" ws ", parts) +
                    " ws \"]\"";
                return EmitNamedRule(hint + "-arr", tupleBody);
            }

            var min = ReadCount(schema, "minItems", pointer);
            var max = ReadCount(schema, "maxItems", pointer);
            if (min > max)
                TrackUnsupported($"{pointer}/minItems (greater than maxItems)");

            // No item at all. The repetition below would still write one.
            var noItems = schema.TryGetProperty("items", out var anyItem)
                          && anyItem.ValueKind == JsonValueKind.False;
            if (noItems && min > 0)
                TrackUnsupported($"{pointer}/minItems (items is false)");
            if (noItems || max == 0)
                return EmitNamedRule(hint + "-arr", "\"[\" ws \"]\"");

            string itemRule = "value";
            if (schema.TryGetProperty("items", out var singleItems) &&
                singleItems.ValueKind == JsonValueKind.Object)
            {
                itemRule = VisitInside(singleItems, $"{pointer}/items", hint + "-item");
            }

            if (min.HasValue && min.Value > ArrayLowerBoundCap)
            {
                TrackUnsupported($"{pointer}/minItems (> {ArrayLowerBoundCap}; relaxed)");
                min = null;
            }

            // The optional items are written as one repetition, which llama.cpp
            // cannot load from this size on.
            if (max.HasValue && max.Value - Math.Max(min ?? 0, 1) >= LlamaSharpRegexToGrammar.LlamaRepetitionThreshold)
            {
                TrackUnsupported($"{pointer}/maxItems (more than llama.cpp can repeat; relaxed)");
                max = null;
            }

            string body;
            long repetitions = 0;
            if (!min.HasValue && !max.HasValue)
            {
                body =
                    $"\"[\" ws \"]\" | \"[\" ws {itemRule} ( ws \",\" ws {itemRule} )* ws \"]\"";
            }
            else
            {
                var lo = min ?? 0;
                if (max.HasValue && max.Value < lo) max = lo;
                if (lo == 0 && max is null)
                {
                    body =
                        $"\"[\" ws \"]\" | \"[\" ws {itemRule} ( ws \",\" ws {itemRule} )* ws \"]\"";
                }
                else
                {
                    var inner = new StringBuilder();
                    if (lo == 0)
                    {
                        inner.Append("\"[\" ws \"]\" | \"[\" ws ");
                        inner.Append(itemRule);
                        if (max.HasValue && max.Value > 1)
                        {
                            inner.Append($" ( ws \",\" ws {itemRule} ){{0,{max.Value - 1}}}");
                            repetitions = max.Value - 1;
                        }
                        else if (!max.HasValue)
                            inner.Append($" ( ws \",\" ws {itemRule} )*");
                        inner.Append(" ws \"]\"");
                    }
                    else
                    {
                        inner.Append("\"[\" ws ");
                        inner.Append(itemRule);
                        for (int k = 1; k < lo; k++)
                            inner.Append($" ws \",\" ws {itemRule}");
                        if (max.HasValue)
                        {
                            var extra = max.Value - lo;
                            if (extra > 0)
                            {
                                inner.Append($" ( ws \",\" ws {itemRule} ){{0,{extra}}}");
                                repetitions = extra;
                            }
                        }
                        else
                        {
                            inner.Append($" ( ws \",\" ws {itemRule} )*");
                        }
                        inner.Append(" ws \"]\"");
                    }
                    body = inner.ToString();
                }
            }

            return EmitNamedRule(hint + "-arr", body, repetitions, pointer);
        }

        // One rule is written for a string: by format, else by pattern, else by
        // length. A second constraint beside the first would be dropped.
        private void TrackStringCombinations(JsonElement schema, string pointer)
        {
            var hasFormat = HasText(schema, "format");
            var hasPattern = HasText(schema, "pattern");
            var hasLength = schema.TryGetProperty("maxLength", out _)
                            || (schema.TryGetProperty("minLength", out var min)
                                && !(JsonNumbers.TryGetWhole(min, out var count) && count == 0));

            if (hasFormat && (hasPattern || hasLength))
                TrackUnsupported($"{pointer}/format (beside pattern or length limits)");
            if (hasPattern && hasLength)
                TrackUnsupported($"{pointer}/pattern (beside length limits)");
        }

        private static bool HasText(JsonElement schema, string name) =>
            schema.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 };

        private string EmitString(JsonElement schema, string pointer, string hint)
        {
            foreach (var keyword in new[] { "format", "pattern" })
            {
                if (schema.TryGetProperty(keyword, out var value) && value.ValueKind != JsonValueKind.String)
                    TrackUnsupported($"{pointer}/{keyword} (invalid kind)");
            }

            TrackStringCombinations(schema, pointer);

            // Phase 5 — honour a supported `format` keyword by emitting
            // a specialised rule from LlamaSharpStringFormatGrammars.
            // Unsupported formats still track as unsupported so the
            // conversion report explains which keys were ignored.
            if (schema.TryGetProperty("format", out var fmt) &&
                fmt.ValueKind == JsonValueKind.String &&
                fmt.GetString() is { Length: > 0 } fmtName)
            {
                var fragment = LlamaSharpStringFormatGrammars.TryGet(fmtName);
                if (fragment is not null)
                {
                    foreach (var (helperHint, helperBody) in fragment.Helpers)
                        EmitHelperRule(_prefix + helperHint, PrefixHelpers(helperBody, fragment));
                    return EmitNamedRule(
                        hint + "-" + Sanitize(fmtName),
                        PrefixHelpers(fragment.TopBody, fragment));
                }
                TrackUnsupported($"{pointer}/format ({fmtName})");
            }

            // Pattern keyword: pass through to a trivial-regex probe. If
            // the pattern can be turned into a safe, anchored regular
            // grammar, we use it; otherwise fall back to the generic
            // string primitive and record as unsupported.
            if (schema.TryGetProperty("pattern", out var patternEl) &&
                patternEl.ValueKind == JsonValueKind.String &&
                patternEl.GetString() is { Length: > 0 } pattern)
            {
                if (LlamaSharpRegexToGrammar.TryConvert(pattern, out var patternBody, out var repeated, out _, out var loads)
                    && loads)
                    return EmitNamedRule(hint + "-pat", patternBody, repeated, pointer);
                TrackUnsupported($"{pointer}/pattern");
            }

            var min = ReadCount(schema, "minLength", pointer) ?? 0;
            var max = ReadCount(schema, "maxLength", pointer);
            if (min > max)
            {
                TrackUnsupported($"{pointer}/minLength (greater than maxLength)");
                max = min;
            }

            if (min == 0 && !max.HasValue)
                return EmitPrimitiveRef("string");

            if (max.HasValue && max.Value > StringLengthWindowMax)
            {
                TrackUnsupported($"{pointer}/maxLength (> {StringLengthWindowMax}; relaxed)");
                max = null;
            }
            if (min > StringLengthWindowMax)
            {
                TrackUnsupported($"{pointer}/minLength (> {StringLengthWindowMax}; relaxed)");
                min = 0;
            }

            if (min == 0 && !max.HasValue)
                return EmitPrimitiveRef("string");

            // Repeat char class between bounds.
            var body = max.HasValue
                ? $"\"\\\"\" char{{{min},{max.Value}}} \"\\\"\""
                : $"\"\\\"\" char{{{min},}} \"\\\"\"";

            return EmitNamedRule(hint + "-str", body, max ?? min, pointer);
        }

        private string EmitNumber(JsonElement schema, string pointer, string hint, bool integerOnly)
        {
            var min = TryGetInt(schema, "minimum");
            var max = TryGetInt(schema, "maximum");
            if (!min.HasValue && schema.TryGetProperty("minimum", out _))
                TrackUnsupported($"{pointer}/minimum (not enforced)");
            if (!max.HasValue && schema.TryGetProperty("maximum", out _))
                TrackUnsupported($"{pointer}/maximum (not enforced)");

            var basePrim = integerOnly ? "integer" : "number";

            if (!integerOnly || !min.HasValue || !max.HasValue)
            {
                if (min.HasValue || max.HasValue)
                    TrackUnsupported($"{pointer}/minimum|maximum (not enforced)");
                return EmitPrimitiveRef(basePrim);
            }

            // Integer, finite bounds.
            if (min.Value < NumericRangeWindowMin || max.Value > NumericRangeWindowMax ||
                max.Value < min.Value ||
                (max.Value - min.Value + 1) > NumericRangeMaxCount)
            {
                TrackUnsupported($"{pointer}/minimum|maximum (range too wide; relaxed)");
                return EmitPrimitiveRef(basePrim);
            }

            var literals = new List<string>();
            for (long v = min.Value; v <= max.Value; v++)
                literals.Add($"\"{v.ToString(CultureInfo.InvariantCulture)}\"");
            return EmitNamedRule(hint + "-int-range", string.Join(" | ", literals));
        }

        private string EmitEnum(JsonElement[] values, string pointer, string hint)
        {
            if (values.Length == 0)
            {
                TrackUnsupported($"{pointer}/enum (empty)");
                return EmitPrimitiveRef("value");
            }

            var literals = values.Select(v => JsonLiteralToGbnf(v)).ToList();
            return EmitNamedRule(hint + "-enum", string.Join(" | ", literals));
        }

        private string EmitUnion(JsonElement array, string pointer, string hint, bool isOneOf)
        {
            var parts = new List<string>();
            var i = 0;
            foreach (var sub in array.EnumerateArray())
            {
                parts.Add(Visit(sub, $"{pointer}/{(isOneOf ? "oneOf" : "anyOf")}/{i}", hint + $"-u{i}"));
                i++;
            }
            if (parts.Count == 0)
            {
                TrackUnsupported($"{pointer}/anyOf (empty)");
                return EmitPrimitiveRef("value");
            }
            return EmitAlternationRule(parts, hint);
        }

        private string VisitRef(string refPath, string pointer)
        {
            if (!refPath.StartsWith('#'))
            {
                TrackUnsupported($"{pointer}/$ref ({refPath}; non-local)");
                return EmitPrimitiveRef("value");
            }

            if (_reference is not null)
                _sameValueReferences.Add((_reference, refPath));

            if (_refToRuleName.TryGetValue(refPath, out var existing))
                return existing;

            if (!_definitions.TryResolve(refPath, out var target, out var defName))
            {
                TrackUnsupported($"{pointer}/$ref ({refPath}; unresolved)");
                return EmitPrimitiveRef("value");
            }

            // Pre-register the rule name so recursive refs resolve.
            var ruleName = AllocateRuleName("def-" + Sanitize(defName));
            _refToRuleName[refPath] = ruleName;

            // Visit target and replace the slot contents.
            var outer = _reference;
            _reference = refPath;
            var innerName = Visit(target, refPath, "def-" + Sanitize(defName));
            _reference = outer;
            // Body is an alias alternation with a single branch.
            AddOrAliasRule(ruleName, innerName);
            return ruleName;
        }

        // ───────────────────────────────────────────────────────────────
        // Rule emission helpers.
        // ───────────────────────────────────────────────────────────────
        private string EmitPrimitiveRef(string primitive)
        {
            return primitive;
        }

        private string EmitAlternationRule(IList<string> branches, string hint)
        {
            if (branches.Count == 1) return branches[0];
            var body = BuildAlternation(branches);
            return EmitNamedRule(hint + "-alt", body);
        }

        private static string BuildAlternation(IEnumerable<string> branches) =>
            string.Join(" | ", branches);

        // llama.cpp turns {0,n} into about n rules, so the repetitions of all
        // the rules written are limited together, not one at a time.
        private string EmitNamedRule(
            string hint, string body, long repetitions = 0, string pointer = "")
        {
            var hash = HashBody(body);
            if (_nameByContentHash.TryGetValue(hash, out var existing))
                return existing;

            var name = AllocateRuleName(hint);
            _rules.Add((name, body));
            _nameByContentHash[hash] = name;

            _repetitions += repetitions;
            if (repetitions > 0 && _repetitions > LlamaSharpRegexToGrammar.MaxQuantifierBound)
            {
                TrackUnsupported(
                    $"{pointer} (repetitions add up to more than {LlamaSharpRegexToGrammar.MaxQuantifierBound})");
            }

            if (_rules.Count >= MaxRulesPerConversion)
            {
                _ruleCountExceeded = true;
                throw new ConversionAbortedException();
            }
            return name;
        }

        // Helpers refer to each other by name, so each one is written under
        // exactly that name and is never swapped for a rule with the same body.
        private void EmitHelperRule(string name, string body)
        {
            if (!_reservedNames.Add(name)) return;

            _rules.Add((name, body));
            _nameByContentHash.TryAdd(HashBody(body), name);
            if (_rules.Count >= MaxRulesPerConversion)
            {
                _ruleCountExceeded = true;
                throw new ConversionAbortedException();
            }
        }

        private string PrefixHelpers(string body, LlamaSharpStringFormatGrammars.Fragment fragment)
        {
            foreach (var (helperHint, _) in fragment.Helpers)
                body = body.Replace(helperHint, _prefix + helperHint, StringComparison.Ordinal);
            return body;
        }

        private void AddOrAliasRule(string name, string targetRuleName)
        {
            _rules.Add((name, targetRuleName));
        }

        private string AllocateRuleName(string hint)
        {
            var candidate = Sanitize(hint);
            if (string.IsNullOrEmpty(candidate)) candidate = "rule";
            if (!string.IsNullOrEmpty(_prefix))
                candidate = _prefix + candidate;
            if (!_reservedNames.Contains(candidate) && !NameInUse(candidate))
            {
                _reservedNames.Add(candidate);
                return candidate;
            }
            var i = 2;
            while (true)
            {
                var next = $"{candidate}-{i}";
                if (!_reservedNames.Contains(next) && !NameInUse(next))
                {
                    _reservedNames.Add(next);
                    return next;
                }
                i++;
            }
        }

        private bool NameInUse(string name)
        {
            foreach (var (n, _) in _rules)
                if (string.Equals(n, name, StringComparison.Ordinal))
                    return true;
            return false;
        }

        private static string Sanitize(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (var ch in s)
            {
                if (char.IsAsciiLetterOrDigit(ch))
                    sb.Append(char.ToLowerInvariant(ch));
                else
                    sb.Append('-');
            }
            var result = sb.ToString().Trim('-');
            while (result.Contains("--", StringComparison.Ordinal))
                result = result.Replace("--", "-", StringComparison.Ordinal);
            return result;
        }

        private static string HashBody(string body)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(body));
            return Convert.ToHexString(bytes);
        }

        private void TrackUnsupported(string pointer)
        {
            if (_listCut || !_unsupportedSet.Add(pointer))
                return;

            if (_listedCharacters > _listLimit)
            {
                _listCut = true;
                _unsupported.Add("/ (more locations were found and are not listed)");
                return;
            }

            _unsupported.Add(pointer);
            _listedCharacters += pointer.Length;
        }

        // A $ref that comes back to itself on the same value means nothing and
        // gives a left-recursive grammar. Removes every reference that does not
        // lead into a loop; whatever is left does. No recursion, as the chain
        // of references can be any length.
        private void TrackReferenceLoops()
        {
            var open = new Dictionary<string, int>(StringComparer.Ordinal);
            var sources = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (from, to) in _sameValueReferences)
            {
                open[from] = open.GetValueOrDefault(from) + 1;
                open.TryAdd(to, 0);
                if (!sources.TryGetValue(to, out var list))
                    sources.Add(to, list = new List<string>());
                list.Add(from);
            }

            var done = new Stack<string>(open.Where(entry => entry.Value == 0).Select(entry => entry.Key));
            while (done.Count > 0)
            {
                if (!sources.TryGetValue(done.Pop(), out var list)) continue;
                foreach (var from in list)
                {
                    if (--open[from] == 0)
                        done.Push(from);
                }
            }

            foreach (var (reference, count) in open)
            {
                if (count > 0)
                    TrackUnsupported($"{reference}/$ref (loops without an object or array in between)");
            }
        }

        private static List<KeyValuePair<string, JsonElement>> ReadProperties(JsonElement schema)
        {
            var list = new List<KeyValuePair<string, JsonElement>>();
            if (schema.TryGetProperty("properties", out var p) &&
                p.ValueKind == JsonValueKind.Object)
                foreach (var pp in p.EnumerateObject())
                    list.Add(new KeyValuePair<string, JsonElement>(pp.Name, pp.Value));
            return list;
        }

        private static List<string> ReadRequired(JsonElement schema)
        {
            var list = new List<string>();
            if (schema.TryGetProperty("required", out var r) &&
                r.ValueKind == JsonValueKind.Array)
                foreach (var rr in r.EnumerateArray())
                    if (rr.ValueKind == JsonValueKind.String)
                        list.Add(rr.GetString()!);
            return list;
        }

        private static (bool? Allowed, JsonElement? Schema) ReadAdditional(JsonElement schema)
        {
            if (!schema.TryGetProperty("additionalProperties", out var a))
                return (null, null);
            if (a.ValueKind == JsonValueKind.False) return (false, null);
            if (a.ValueKind == JsonValueKind.True) return (true, null);
            if (a.ValueKind == JsonValueKind.Object) return (null, a);
            return (null, null);
        }

        // A length or item limit, which may be written 10.0. Null when absent.
        private int? ReadCount(JsonElement schema, string name, string pointer)
        {
            if (!schema.TryGetProperty(name, out var el)) return null;
            if (JsonNumbers.TryGetWhole(el, out var count) && count is >= 0 and <= int.MaxValue)
                return (int)count;
            TrackUnsupported($"{pointer}/{name} (not a whole number from 0 to {int.MaxValue})");
            return null;
        }

        private static int? TryGetInt(JsonElement schema, string name)
        {
            if (!schema.TryGetProperty(name, out var el)) return null;
            // 1.0 is the whole number 1.
            if (JsonNumbers.TryGetWhole(el, out var v) && v is >= int.MinValue and <= int.MaxValue)
                return (int)v;
            return null;
        }

        private static string JsonLiteralToGbnf(JsonElement v)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
                v.WriteTo(w);
            var json = Encoding.UTF8.GetString(ms.ToArray());
            return FormatStringLiteral(json, alreadyJsonEncoded: true);
        }

        private static string FormatStringLiteral(string s, bool alreadyJsonEncoded = false)
        {
            string json;
            if (alreadyJsonEncoded)
            {
                json = s;
            }
            else
            {
                using var ms = new MemoryStream();
                using (var w = new Utf8JsonWriter(ms))
                    w.WriteStringValue(s);
                json = Encoding.UTF8.GetString(ms.ToArray());
            }
            var sb = new StringBuilder(json.Length + 2);
            sb.Append('"');
            foreach (var ch in json)
            {
                if (ch == '"') sb.Append("\\\"");
                else if (ch == '\\') sb.Append("\\\\");
                else sb.Append(ch);
            }
            sb.Append('"');
            return sb.ToString();
        }
    }

    /// <summary>
    /// The root's named schemas. <c>$defs</c> and <c>definitions</c> are kept
    /// apart, because one name may stand for a different schema in each.
    /// </summary>
    internal sealed class SchemaDefinitions
    {
        private const string DefsPrefix = "#/$defs/";
        private const string DefinitionsPrefix = "#/definitions/";

        private readonly Dictionary<string, JsonElement> _defs;
        private readonly Dictionary<string, JsonElement> _definitions;

        public SchemaDefinitions(JsonElement root)
        {
            _defs = Read(root, "$defs");
            _definitions = Read(root, "definitions");
        }

        public bool TryResolve(string refPath, out JsonElement target, out string defName)
        {
            target = default;
            defName = "ref";
            if (!refPath.StartsWith('#'))
                return false;

            // A $ref is a URI fragment: percent-decode it as a whole, then read
            // it as a JSON pointer. Failing that, take the text as written.
            var written = refPath.Substring(1);
            if (PercentDecode(written) is { } decoded
                && TryResolvePointer(decoded, out target, out defName))
            {
                return true;
            }

            return TryResolvePointer(written, out target, out defName)
                   || TryResolveName(refPath, out target, out defName);
        }

        // Supported shapes: /$defs/Name and /definitions/Name, with ~1 and ~0.
        private bool TryResolvePointer(string pointer, out JsonElement target, out string defName)
        {
            target = default;
            defName = "ref";
            var segments = pointer.Split('/');
            if (segments.Length != 3 || segments[0].Length != 0)
                return false;

            var table = Unescape(segments[1]) switch
            {
                "$defs" => _defs,
                "definitions" => _definitions,
                _ => null,
            };
            if (table is null)
                return false;

            defName = Unescape(segments[2]);
            return table.TryGetValue(defName, out target);
        }

        // The whole rest of the text as the name, so that a name holding a
        // slash or a tilde that was never escaped is still found.
        private bool TryResolveName(string refPath, out JsonElement target, out string defName)
        {
            target = default;
            defName = "ref";
            if (refPath.StartsWith(DefsPrefix, StringComparison.Ordinal))
            {
                defName = refPath.Substring(DefsPrefix.Length);
                return _defs.TryGetValue(defName, out target);
            }

            if (refPath.StartsWith(DefinitionsPrefix, StringComparison.Ordinal))
            {
                defName = refPath.Substring(DefinitionsPrefix.Length);
                return _definitions.TryGetValue(defName, out target);
            }

            return false;
        }

        private static string Unescape(string segment) =>
            segment.Replace("~1", "/", StringComparison.Ordinal)
                .Replace("~0", "~", StringComparison.Ordinal);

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
                    if (index + 2 >= bytes.Length
                        || !Uri.IsHexDigit((char)bytes[index + 1])
                        || !Uri.IsHexDigit((char)bytes[index + 2]))
                    {
                        return null;
                    }

                    value = (byte)((Uri.FromHex((char)bytes[index + 1]) << 4)
                                   | Uri.FromHex((char)bytes[index + 2]));
                    index += 2;
                }

                bytes[length++] = value;
            }

            return Utf8.IsValid(bytes.AsSpan(0, length))
                ? Encoding.UTF8.GetString(bytes, 0, length)
                : null;
        }

        private static Dictionary<string, JsonElement> Read(JsonElement root, string keyword)
        {
            var schemas = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty(keyword, out var found)
                && found.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in found.EnumerateObject())
                    schemas[property.Name] = property.Value;
            }

            return schemas;
        }
    }

    /// <summary>
    /// Clears the process-local schema grammar cache.
    /// </summary>
    public static void ResetCache() => _grammarCache.Clear();
}
