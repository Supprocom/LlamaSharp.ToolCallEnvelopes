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

        GrammarMatcher.Matches(turn.Grammar, "number-value", value).Should().BeTrue();
        turn.TryParse(Request(value), out _, out _).Should().BeTrue();
    }

    [TestCaseSource(nameof(Refused))]
    public void TheNumberRule_DoesNotWriteAValueOutsideTheDecimalRange(string value)
    {
        var turn = Turn("number", ToolEnvelopeLimits.Constrained);

        GrammarMatcher.Matches(turn.Grammar, "number-value", value).Should().BeFalse();
        turn.TryParse(Request(value), out _, out _).Should().BeFalse();
    }

    [Test]
    public void TheIntegerRule_EndsAtTheLargestDecimal()
    {
        var grammar = Turn("integer", ToolEnvelopeLimits.Constrained).Grammar;

        GrammarMatcher.Matches(grammar, "integer-value", Largest).Should().BeTrue();
        GrammarMatcher.Matches(grammar, "integer-value", "-" + Largest).Should().BeTrue();
        GrammarMatcher.Matches(grammar, "integer-value", AboveLargest).Should().BeFalse();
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
}
