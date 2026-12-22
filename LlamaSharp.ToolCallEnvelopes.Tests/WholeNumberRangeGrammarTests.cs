using System.Globalization;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class WholeNumberRangeGrammarTests
{
    private static readonly string Largest = decimal.MaxValue.ToString(CultureInfo.InvariantCulture);

    private static readonly string BelowLargest =
        (decimal.MaxValue - 1).ToString(CultureInfo.InvariantCulture);

    private static readonly string AboveLargest =
        (System.Numerics.BigInteger.Parse(Largest, CultureInfo.InvariantCulture) + 1)
        .ToString(CultureInfo.InvariantCulture);

    public static IEnumerable<string> Written =>
    [
        "0",
        "-0",
        "9",
        new string('9', 28),
        Largest,
        "-" + Largest,
        "7" + new string('0', 28),
        BelowLargest + ".9",
        "-" + BelowLargest + ".9",
    ];

    public static IEnumerable<string> Refused =>
    [
        AboveLargest,
        "-" + AboveLargest,
        "8" + new string('0', 28),
        "1" + new string('0', 29),
        Largest + ".5",
        "-" + Largest + ".5",
    ];

    [TestCaseSource(nameof(Written))]
    public void TheNumberRule_WritesAValueInTheDecimalRange(string value)
    {
        var turn = Turn("number", ToolEnvelopeLimits.Constrained);

        Matches(turn.Grammar, "number-value", value).Should().BeTrue();
        turn.TryParse(Request(value), out _, out _).Should().BeTrue();
    }

    [TestCaseSource(nameof(Refused))]
    public void TheNumberRule_DoesNotWriteAValueOutsideTheDecimalRange(string value)
    {
        var turn = Turn("number", ToolEnvelopeLimits.Constrained);

        Matches(turn.Grammar, "number-value", value).Should().BeFalse();
        turn.TryParse(Request(value), out _, out _).Should().BeFalse();
    }

    [Test]
    public void TheIntegerRule_EndsAtTheLargestDecimal()
    {
        var grammar = Turn("integer", ToolEnvelopeLimits.Constrained).Grammar;

        Matches(grammar, "integer-value", Largest).Should().BeTrue();
        Matches(grammar, "integer-value", "-" + Largest).Should().BeTrue();
        Matches(grammar, "integer-value", AboveLargest).Should().BeFalse();
    }

    [Test]
    public void ALimitShorterThanTheLargestDecimal_LeavesTheRuleAsItWas()
    {
        var turn = Turn(
            "integer",
            ToolEnvelopeLimits.Constrained with { MaxGeneratedNumberCharacters = 4 });

        turn.Grammar.Split('\n').Should().Contain(
            "integer-value ::= \"0\" | [1-9] positive-integer-digit-up-to-3 "
            + "| \"-\" ( \"0\" | [1-9] negative-integer-digit-up-to-2 )");
    }

    private static string Request(string value) =>
        TestCatalog.ToolRequest("t", $"{{\"v\":{value}}}");

    private static ToolEnvelopeTurn Turn(string type, ToolEnvelopeLimits limits)
    {
        var schema = "{\"type\":\"object\",\"properties\":{\"v\":{\"type\":\"" + type
                     + "\"}},\"required\":[\"v\"],\"additionalProperties\":false}";
        return TestCatalog.Turn(
            ToolChoice.Required,
            tools: [ToolDefinition.Parse("t", "Test.", schema)],
            limits: limits);
    }

    // Reads as much of the grammar language as the number rules use: literals, character
    // ranges, rule names, groups, optional groups and alternatives.
    private static bool Matches(string grammar, string rule, string text)
    {
        var rules = grammar.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(" ::= ", 2))
            .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);
        var known = new Dictionary<(string Rule, int Start), HashSet<int>>();

        return Rule(rule, 0).Contains(text.Length);

        HashSet<int> Rule(string name, int start)
        {
            if (!known.TryGetValue((name, start), out var ends))
            {
                var at = 0;
                ends = Alternatives(rules[name], ref at, [start]);
                known.Add((name, start), ends);
            }

            return ends;
        }

        HashSet<int> Alternatives(string body, ref int at, HashSet<int> starts)
        {
            var ends = Sequence(body, ref at, starts);
            while (at < body.Length && body[at] == '|')
            {
                at++;
                ends.UnionWith(Sequence(body, ref at, starts));
            }

            return ends;
        }

        HashSet<int> Sequence(string body, ref int at, HashSet<int> starts)
        {
            var ends = new HashSet<int>(starts);
            while (true)
            {
                while (at < body.Length && body[at] == ' ')
                    at++;
                if (at >= body.Length || body[at] is '|' or ')')
                    return ends;
                ends = Item(body, ref at, ends);
            }
        }

        HashSet<int> Item(string body, ref int at, HashSet<int> starts)
        {
            if (body[at] == '(')
            {
                at++;
                var ends = Alternatives(body, ref at, starts);
                at++;
                if (at < body.Length && body[at] == '?')
                {
                    at++;
                    ends.UnionWith(starts);
                }

                return ends;
            }

            if (body[at] == '"')
            {
                var literal = new System.Text.StringBuilder();
                for (at++; body[at] != '"'; at++)
                    literal.Append(body[at] == '\\' ? body[++at] : body[at]);
                at++;
                var value = literal.ToString();
                return starts
                    .Where(start => string.CompareOrdinal(text, start, value, 0, value.Length) == 0
                                    && start + value.Length <= text.Length)
                    .Select(start => start + value.Length)
                    .ToHashSet();
            }

            if (body[at] == '[')
            {
                var lowest = body[at + 1];
                var highest = body[at + 3];
                at += 5;
                return starts
                    .Where(start => start < text.Length
                                    && text[start] >= lowest && text[start] <= highest)
                    .Select(start => start + 1)
                    .ToHashSet();
            }

            var from = at;
            while (at < body.Length && body[at] is not (' ' or ')'))
                at++;
            var name = body[from..at];
            return starts.SelectMany(start => Rule(name, start)).ToHashSet();
        }
    }
}
