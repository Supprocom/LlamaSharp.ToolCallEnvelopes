using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LlamaSharp.ToolCallEnvelopes.Internal;

internal static class GrammarBuilder
{
    // The shortest negative decimal that the number rules write.
    internal const string ShortestNegativeDecimal = "-0.0";

    internal static string Build(
        ToolChoice choice,
        IReadOnlyList<CompiledTool> tools,
        ToolEnvelopePlanOptions options)
    {
        var builder = new Builder(choice, tools, options);
        return builder.Build();
    }

    // The most digits on each side of the point in a decimal of this many characters, no sign.
    internal static (int Whole, int Fraction) DecimalDigits(int characters) =>
        (characters / 2, characters - 1 - (characters / 2));

    private sealed class Builder
    {
        private readonly ToolChoice _choice;
        private readonly IReadOnlyList<CompiledTool> _tools;
        private readonly ToolEnvelopePlanOptions _options;
        private readonly List<(string Name, string Body)> _rules = [];
        private readonly Dictionary<(int ToolIndex, int NodeId), string> _schemaRules = [];
        private readonly Dictionary<string, string> _nameRules = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Atom, int Maximum), string> _atMostRules = [];
        private readonly Dictionary<(string Atom, int Power), string> _exactPowerRules = [];
        private bool _usesJsonCharacter;
        private bool _usesInteger;
        private bool _usesNumber;

        internal Builder(
            ToolChoice choice,
            IReadOnlyList<CompiledTool> tools,
            ToolEnvelopePlanOptions options)
        {
            _choice = choice;
            _tools = tools;
            _options = options;
        }

        internal string Build()
        {
            var rootAlternatives = new List<string>();
            var allowsAssistant = _choice.Kind is ToolChoiceKind.Auto or ToolChoiceKind.None;
            var selectedTools = SelectTools();

            if (allowsAssistant)
            {
                rootAlternatives.Add("assistant-message");
                _usesJsonCharacter = true;
                AddRule(
                    "assistant-message",
                    $"{Terminal("{")} gap {Terminal("\"text\"")} gap {Terminal(":")} gap "
                    + $"assistant-text gap {Terminal("}")}");
                AddRule(
                    "assistant-text",
                    QuotedString(
                        1,
                        _options.Limits.MaxFinalTextCharacters,
                        "assistant-character"));
            }

            if (selectedTools.Count > 0)
            {
                rootAlternatives.Add("tool-request");
                AddToolRequest(selectedTools);
            }

            if (allowsAssistant && _options.AllowRefusal)
            {
                rootAlternatives.Add("refusal");
                _usesJsonCharacter = true;
                AddRule(
                    "refusal",
                    $"{Terminal("{")} gap {Terminal("\"refusal\"")} gap {Terminal(":")} gap "
                    + $"refusal-text gap {Terminal("}")}");
                AddRule(
                    "refusal-text",
                    QuotedString(
                        1,
                        _options.Limits.MaxRefusalCharacters,
                        "refusal-character"));
            }

            AddSharedRules();
            var output = new StringBuilder();
            // Line ends are written one by one: a literal may hold U+2028, U+2029 or U+0085.
            output.Append("root ::= ").AppendJoin(" | ", rootAlternatives).Append('\n');
            foreach (var (name, body) in _rules)
                output.Append(name).Append(" ::= ").Append(body).Append('\n');

            if (_usesJsonCharacter)
            {
                output.Append(
                    "json-char ::= [^\"\\\\\\x00-\\x1F] "
                    + "| \"\\\\\" ( \"\\\"\" | \"\\\\\" | \"/\" | \"b\" | \"f\" | \"n\" | \"r\" | \"t\" ) "
                    + "| unicode-bmp | unicode-pair\n");
                output.Append(
                    "unicode-bmp ::= \"\\\\\" \"u\" "
                    + "( [0-9a-cA-C] hex hex hex | [dD] [0-7] hex hex "
                    + "| [e-fE-F] hex hex hex )\n");
                output.Append(
                    "unicode-pair ::= \"\\\\\" \"u\" [dD] [89aAbB] hex hex "
                    + "\"\\\\\" \"u\" [dD] [c-fC-F] hex hex\n");
                output.Append("hex ::= [0-9a-fA-F]\n");
            }

            output.Append("gap ::= [ \\t]?\n");
            return output.ToString();
        }

        private void AddSharedRules()
        {
            if (_usesInteger || _usesNumber)
            {
                var maximum = _options.Limits.MaxGeneratedNumberCharacters;
                AddRule(
                    "integer-value",
                    UnsignedInteger(maximum, withLargest: true, "positive-integer-digit")
                    + " | "
                    + Terminal("-")
                    + " ( "
                    + UnsignedInteger(maximum - 1, withLargest: true, "negative-integer-digit")
                    + " )");
            }

            if (_usesNumber)
            {
                AddRule(
                    "number-value",
                    "integer-value | "
                    + Decimal(
                        negative: false,
                        _options.Limits.MaxGeneratedNumberCharacters,
                        "positive-decimal")
                    + " | "
                    + Decimal(
                        negative: true,
                        _options.Limits.MaxGeneratedNumberCharacters,
                        "negative-decimal"));
            }
        }

        private IReadOnlyList<(int Index, CompiledTool Tool)> SelectTools()
        {
            if (_choice.Kind == ToolChoiceKind.None)
                return [];

            if (_choice.Kind == ToolChoiceKind.Named)
            {
                return _tools
                    .Select((tool, index) => (Index: index, Tool: tool))
                    .Where(item => string.Equals(
                        item.Tool.Definition.Name,
                        _choice.ToolName,
                        StringComparison.Ordinal))
                    .ToArray();
            }

            return _tools.Select((tool, index) => (Index: index, Tool: tool)).ToArray();
        }

        private void AddToolRequest(IReadOnlyList<(int Index, CompiledTool Tool)> tools)
        {
            var callRules = new List<string>(tools.Count);
            foreach (var (toolIndex, tool) in tools)
            {
                var argumentsRule = EnsureSchemaRule(toolIndex, tool.Arguments);
                var callRule = $"tool-call-{toolIndex}";
                callRules.Add(callRule);
                AddRule(
                    callRule,
                    $"{Terminal("{")} gap {Terminal("\"name\"")} gap {Terminal(":")} gap "
                    + $"{Terminal(CanonicalJson.SerializeString(tool.Definition.Name))} gap "
                    + $"{Terminal(",")} gap {Terminal("\"arguments\"")} gap {Terminal(":")} gap "
                    + $"{argumentsRule} gap {Terminal("}")}");
            }

            AddRule("tool-call", string.Join(" | ", callRules));

            var repeat = BoundedRepetition(
                $"( gap {Terminal(",")} gap tool-call )",
                0,
                _options.MaxCallsPerTurn - 1,
                "additional-tool-call");
            AddRule(
                "tool-request",
                $"{Terminal("{")} gap {Terminal("\"tool_calls\"")} gap {Terminal(":")} gap "
                + $"{Terminal("[")} gap tool-call"
                + (repeat.Length == 0 ? string.Empty : $" {repeat}")
                + $" gap {Terminal("]")} gap {Terminal("}")}");
        }

        private string EnsureSchemaRuleOnFreshStack(int toolIndex, SchemaNode schema) =>
            StackGuard.RunOnFreshStack(() => EnsureSchemaRule(toolIndex, schema));

        private string EnsureSchemaRule(int toolIndex, SchemaNode schema)
        {
            if (!StackGuard.HasRoom)
                return EnsureSchemaRuleOnFreshStack(toolIndex, schema);

            var key = (toolIndex, schema.Id);
            if (_schemaRules.TryGetValue(key, out var existing))
                return existing;

            var name = $"t{toolIndex}-schema-{schema.Id}";
            _schemaRules[key] = name;

            var body = schema.Constant is { } constant
                ? Literal(constant)
                : schema.EnumValues.Count > 0
                    ? string.Join(
                        " | ",
                        schema.EnumValues
                            .DistinctBy(value => value.GetRawText(), StringComparer.Ordinal)
                            .Select(Literal))
                    : schema.Kind switch
                    {
                        SchemaKind.Object => BuildObject(toolIndex, schema),
                        SchemaKind.Array => BuildArray(toolIndex, schema),
                        SchemaKind.String => BuildString(toolIndex, schema),
                        SchemaKind.Integer => UseInteger(),
                        SchemaKind.Number => UseNumber(),
                        SchemaKind.Boolean => $"{Terminal("true")} | {Terminal("false")}",
                        SchemaKind.Null => Terminal("null"),
                        _ => throw new InvalidOperationException(
                            $"Compiled schema node {schema.Id} has unsupported "
                            + $"kind '{schema.Kind}'. This indicates a package defect because every "
                            + "admitted schema kind must have an explicit grammar rule. Do not start "
                            + "inference; report the schema and plan diagnostics to the package "
                            + "maintainer."),
                    };

            // A const or an enum already holds null among its values.
            if (schema.AllowsNull && schema.Constant is null && schema.EnumValues.Count == 0)
                body += $" | {Terminal("null")}";

            AddRule(name, body);
            return name;
        }

        private string BuildObject(int toolIndex, SchemaNode schema)
        {
            var required = schema.Properties.Where(property => property.IsRequired).ToArray();
            var optional = schema.Properties.Where(property => !property.IsRequired).ToArray();

            if (required.Length > 0)
            {
                var body = new StringBuilder();
                body.Append(Terminal("{")).Append(" gap ");
                for (var index = 0; index < required.Length; index++)
                {
                    if (index > 0)
                        body.Append(" gap ").Append(Terminal(",")).Append(" gap ");
                    body.Append(Property(toolIndex, required[index]));
                }

                foreach (var property in optional)
                {
                    body.Append(" ( gap ")
                        .Append(Terminal(","))
                        .Append(" gap ")
                        .Append(Property(toolIndex, property))
                        .Append(" )?");
                }

                body.Append(" gap ").Append(Terminal("}"));
                return body.ToString();
            }

            return BuildOptionalObject(toolIndex, schema.Id, optional);
        }

        // Each property that may come first is followed by runs of the later ones. A run of two,
        // four, eight and so on is a rule that all alternatives share, so the grammar does not grow
        // with the square of the number of properties. The runs are halved and not chained: llama.cpp
        // refuses rules that are chained more than 256 levels deep.
        private string BuildOptionalObject(int toolIndex, int nodeId, SchemaProperty[] optional)
        {
            var written = new string[optional.Length];
            for (var index = 0; index < optional.Length; index++)
                written[index] = Property(toolIndex, optional[index]);

            // UGG override: UGG7001
            // Why: shared runs are two, four, eight and so on properties long; a single property needs no run.
            for (var length = 2; length <= written.Length; length *= 2)
            {
                for (var start = length; start <= written.Length - length; start += length)
                    AddRule(Run(start, length), $"{Run(start, length / 2)} {Run(start + (length / 2), length / 2)}");
            }

            var alternatives = new List<string> { $"{Terminal("{")} gap {Terminal("}")}" };
            for (var first = 0; first < written.Length; first++)
            {
                var body = new StringBuilder();
                body.Append(Terminal("{")).Append(" gap ").Append(written[first]);
                var length = 1;
                for (var next = first + 1; next < written.Length; next += length)
                {
                    // The longest run that may start here and does not pass the last property.
                    length = next & -next;
                    while (length > written.Length - next)
                        // UGG override: UGG7001
                        // Why: a run longer than the properties that are left is halved until it fits.
                        length /= 2;
                    body.Append(' ').Append(Run(next, length));
                }

                body.Append(" gap ").Append(Terminal("}"));
                alternatives.Add(body.ToString());
            }

            return string.Join(" | ", alternatives);

            // The properties from start, each of which may be left out.

            // UGG override: UGG7001
            // Why: a run of one property is written in place; only longer runs have rules of their own.
            string Run(int start, int length) => length == 1
                ? $"( gap {Terminal(",")} gap {written[start]} )?"
                : $"t{toolIndex}-schema-{nodeId}-run-{start}-{length}";
        }

        private string BuildArray(int toolIndex, SchemaNode schema)
        {
            var itemRule = EnsureSchemaRule(toolIndex, schema.ItemSchema);
            if (schema.MaximumItems == 0)
                return $"{Terminal("[")} gap {Terminal("]")}";

            var nonEmpty = new StringBuilder()
                .Append(Terminal("["))
                .Append(" gap ")
                .Append(itemRule);
            var minimumTail = Math.Max(0, schema.MinimumItems - 1);
            var maximumTail = schema.MaximumItems - 1;
            if (maximumTail > 0)
            {
                var additionalItems = BoundedRepetition(
                    $"( gap {Terminal(",")} gap {itemRule} )",
                    minimumTail,
                    maximumTail,
                    $"t{toolIndex}-schema-{schema.Id}-additional-item");
                nonEmpty.Append(' ').Append(additionalItems);
            }

            nonEmpty.Append(" gap ").Append(Terminal("]"));
            return schema.MinimumItems == 0
                ? $"{Terminal("[")} gap {Terminal("]")} | {nonEmpty}"
                : nonEmpty.ToString();
        }

        private string BuildString(int toolIndex, SchemaNode schema)
        {
            _usesJsonCharacter = true;
            return QuotedString(
                schema.MinimumLength,
                schema.MaximumLength,
                $"t{toolIndex}-schema-{schema.Id}-character");
        }

        private string Property(int toolIndex, SchemaProperty property) =>
            $"{PropertyName(property.Name)} gap {Terminal(":")} gap "
            + EnsureSchemaRule(toolIndex, property.Schema);

        // An object writes a name in many places, so a name with choices gets a rule of its own.
        private string PropertyName(string name)
        {
            if (_nameRules.TryGetValue(name, out var existing))
                return existing;

            var parts = QuotedText(name);
            // UGG override: UGG7001
            // Why: a name written as one part needs no rule of its own.
            if (parts.Count == 1)
                return parts[0];

            var rule = $"property-name-{_nameRules.Count}";
            _nameRules.Add(name, rule);
            AddRule(rule, string.Join(" ", parts));
            return rule;
        }

        private string UseInteger()
        {
            _usesInteger = true;
            return "integer-value";
        }

        private string UseNumber()
        {
            _usesNumber = true;
            return "number-value";
        }

        private void AddRule(string name, string body) => _rules.Add((name, body));

        private string QuotedString(int minimum, int maximum, string rulePrefix)
        {
            if (maximum == 0)
                return Terminal("\"\"");

            var characters = BoundedRepetition(
                "json-char",
                minimum,
                maximum,
                rulePrefix);
            return $"{Terminal("\"")} {characters} {Terminal("\"")}";
        }

        private string BoundedRepetition(
            string atom,
            int minimum,
            int maximum,
            string rulePrefix)
        {
            var required = ExactCount(atom, minimum, rulePrefix);
            var remaining = maximum - minimum;
            if (remaining == 0)
                return required;

            var optional = AtMost(atom, remaining, rulePrefix);
            return required.Length == 0 ? optional : $"{required} {optional}";
        }

        private string AtMost(string atom, int maximum, string rulePrefix)
        {
            // UGG override: UGG7001
            // Why: at most one repetition needs no rule of its own.
            if (maximum == 1)
                return $"( {atom} )?";

            var key = (atom, maximum);
            if (_atMostRules.TryGetValue(key, out var existing))
                return existing;

            var name = $"{rulePrefix}-up-to-{maximum}";
            _atMostRules.Add(key, name);
            var largestPower = HighestPowerOfTwo(maximum);
            var below = new List<string>();
            // UGG override: UGG7001
            // Why: each halving of the largest power adds one optional run, down to a single repetition.
            for (var power = largestPower / 2; power > 0; power /= 2)
            {
                below.Add($"( {ExactPower(atom, power, rulePrefix)} )?");
            }

            var high = ExactPower(atom, largestPower, rulePrefix);
            var remainder = maximum - largestPower;
            if (remainder > 0)
                high += $" {AtMost(atom, remainder, rulePrefix)}";

            AddRule(name, $"{string.Join(" ", below)} | {high}");
            return name;
        }

        private string ExactCount(string atom, int count, string rulePrefix)
        {
            if (count == 0)
                return string.Empty;

            var parts = new List<string>();
            // UGG override: UGG7001
            // Why: each power of two that makes up the count adds one run, down to a single repetition.
            for (var power = HighestPowerOfTwo(count); power > 0; power /= 2)
            {
                if ((count & power) != 0)
                    parts.Add(ExactPower(atom, power, rulePrefix));
            }

            return string.Join(" ", parts);
        }

        private string ExactPower(string atom, int power, string rulePrefix)
        {
            // UGG override: UGG7001
            // Why: one repetition is the atom itself, so no rule is added.
            if (power == 1)
                return atom;

            var key = (atom, power);
            if (_exactPowerRules.TryGetValue(key, out var existing))
                return existing;

            var name = $"{rulePrefix}-exact-{power}";
            _exactPowerRules.Add(key, name);
            var half = ExactPower(atom, power / 2, rulePrefix);
            AddRule(name, $"{half} {half}");
            return name;
        }

        // For a positive value.
        private static int HighestPowerOfTwo(int value) => 1 << BitOperations.Log2((uint)value);

        // The number check holds every value to the decimal range, so a whole part as long as
        // the largest decimal is written only up to it. A fraction may not follow the largest
        // itself, so only an integer includes it.
        private string UnsignedInteger(int maximumCharacters, bool withLargest, string rulePrefix)
        {
            // UGG override: UGG7001
            // Why: a number of one character is a single digit.
            if (maximumCharacters == 1)
                return "[0-9]";

            var largest = decimal.MaxValue.ToString(CultureInfo.InvariantCulture);
            var reachesLargest = maximumCharacters >= largest.Length;
            var freeDigits = reachesLargest ? largest.Length - 2 : maximumCharacters - 1;
            var alternatives = new List<string>
            {
                Terminal("0"),
                "[1-9] " + BoundedRepetition("[0-9]", 0, freeDigits, rulePrefix),
            };
            if (reachesLargest)
            {
                AddSameLengthBelow(alternatives, largest, rulePrefix);
                if (withLargest)
                    alternatives.Add(Terminal(largest));
            }

            return string.Join(" | ", alternatives);
        }

        // One alternative for each position at which a number as long as the largest can first
        // be lower than it.
        private void AddSameLengthBelow(List<string> alternatives, string largest, string rulePrefix)
        {
            for (var position = 0; position < largest.Length; position++)
            {
                var lowest = position == 0 ? '1' : '0';
                var highest = (char)(largest[position] - 1);
                if (highest < lowest)
                    continue;

                var parts = new List<string>();
                if (position > 0)
                    parts.Add(Terminal(largest[..position]));
                parts.Add(lowest == highest ? Terminal($"{lowest}") : $"[{lowest}-{highest}]");
                var rest = ExactCount("[0-9]", largest.Length - 1 - position, rulePrefix);
                if (rest.Length > 0)
                    parts.Add(rest);
                alternatives.Add(string.Join(" ", parts));
            }
        }

        private string Decimal(bool negative, int maximumCharacters, string rulePrefix)
        {
            var (wholeDigits, fractionDigits) = DecimalDigits(maximumCharacters - (negative ? 1 : 0));
            var prefix = negative ? $"{Terminal("-")} " : string.Empty;
            var whole = UnsignedInteger(wholeDigits, withLargest: false, $"{rulePrefix}-whole");
            return $"{prefix}( {whole} ) "
                   + $"{Terminal(".")} "
                   + BoundedRepetition(
                       "[0-9]",
                       1,
                       fractionDigits,
                       $"{rulePrefix}-fraction");
        }

        // A const or enum value. A number has the one spelling SchemaCompiler chose. A text is
        // accepted as the schema spells it. One with an escape, a character outside ASCII, or a
        // "<" or DEL, which the prompt shows as an escape, is accepted in the other spellings too.
        private static string Literal(JsonElement value)
        {
            var written = value.GetRawText();
            if (value.ValueKind != JsonValueKind.String
                || written.All(character =>
                    char.IsAscii(character) && character is not ('\\' or '<' or '\u007F')))
            {
                return Terminal(written);
            }

            var spellings = string.Join(" ", QuotedText(JsonStringUnicode.Text(value)));
            return written.Contains('\\') && spellings != Terminal(written)
                ? $"{spellings} | {Terminal(written)}"
                : spellings;
        }

        // A given text as a JSON string, as the parts of a grammar sequence. Where JSON allows a
        // character as it is and the serializer writes an escape, the model may write either,
        // and the hex digits of the escape may be lowercase.
        private static List<string> QuotedText(string text)
        {
            var parts = new List<string>();
            var fixedText = new StringBuilder("\"");
            foreach (var rune in text.EnumerateRunes())
            {
                var character = rune.ToString();
                var escaped = JavaScriptEncoder.Default.Encode(character);
                if (escaped == character)
                {
                    fixedText.Append(character);
                    continue;
                }

                var spellings = new List<string>();
                // A control character or a backslash cannot stand as it is.
                if (rune.Value >= ' ' && rune.Value != '\\')
                    spellings.Add(Terminal(rune.Value == '"' ? "\\\"" : character));
                spellings.Add(Terminal(escaped));
                var lowercase = escaped.ToLowerInvariant();
                if (lowercase != escaped)
                    spellings.Add(Terminal(lowercase));

                // UGG override: UGG7001
                // Why: a character with a single spelling stays part of the fixed text.
                if (spellings.Count == 1)
                {
                    fixedText.Append(escaped);
                    continue;
                }

                if (fixedText.Length > 0)
                    parts.Add(Terminal(fixedText.ToString()));
                fixedText.Clear();
                parts.Add($"( {string.Join(" | ", spellings)} )");
            }

            parts.Add(Terminal(fixedText.Append('"').ToString()));
            return parts;
        }

        private static string Terminal(string value)
        {
            var builder = new StringBuilder(value.Length + 2).Append('"');
            foreach (var character in value)
            {
                if (character is '"' or '\\')
                    builder.Append('\\');
                builder.Append(character);
            }

            return builder.Append('"').ToString();
        }
    }
}
