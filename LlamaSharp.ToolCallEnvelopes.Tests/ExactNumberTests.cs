using System.Numerics;

namespace LlamaSharp.ToolCallEnvelopes.Tests;

[TestFixture]
public sealed class ExactNumberTests
{
    [TestCase("number", "\"maximum\":7", "7.00000000000000000000000000001")]
    [TestCase("integer", "", "3.00000000000000000000000000000000001")]
    [TestCase("number", "\"minimum\":1", "0.99999999999999999999999999999999")]
    [TestCase("number", "\"enum\":[7]", "7.00000000000000000000000000000001")]
    [TestCase("number", "\"const\":7", "7.00000000000000000000000000000001")]
    [TestCase(
        "number",
        "\"maximum\":7.0000000000000000000000000000001",
        "7.00000000000000000000000000001")]
    [TestCase("number", "\"minimum\":0", "-1e-999999999")]
    public void Parser_RejectsAValueThatOnlyRoundingWouldAccept(
        string type,
        string constraint,
        string value)
    {
        var error = Turn(type, constraint).ErrorFor(TestCatalog.ValueRequest(value));

        error.Code.Should().Be(ToolEnvelopeErrorCode.SchemaViolation);
    }

    [TestCase("integer", "", "3.0")]
    [TestCase("integer", "", "1e2")]
    [TestCase("number", "\"const\":7", "7.000")]
    [TestCase("number", "\"minimum\":0", "-0")]
    [TestCase("number", "\"enum\":[100]", "1E+2")]
    public void Parser_AcceptsOtherSpellingsOfAnAllowedValue(
        string type,
        string constraint,
        string value)
    {
        Turn(type, constraint).AcceptsValue(value).Should().BeTrue();
    }

    // The decimal spelling of an exact bound is kept, and every digit of one that decimal rounds.
    [TestCase("\"minimum\":-0.50,\"maximum\":7.000", "min -0.50, max 7.000",
        "above the maximum 7.000.")]
    [TestCase("\"maximum\":7.0000000000000000000000000000001",
        "max 7.0000000000000000000000000000001", "maximum 7.0000000000000000000000000000001.")]
    public void Messages_ShowABoundAsItWasDeclared(string constraint, string prompt, string message)
    {
        var turn = Turn("number", constraint);

        turn.Prompt[0].Content.Should().Contain(prompt);
        turn.ErrorFor(TestCatalog.ValueRequest("8")).Message.Should().Contain(message);
    }

    [TestCase("\"minimum\":1.00000000000000000000000000000001,\"maximum\":1")]
    [TestCase("\"enum\":[1],\"const\":1.00000000000000000000000000000001")]
    public void Compile_RejectsConstraintsThatConflictBelowDecimalPrecision(string constraint)
    {
        Action compile = () => Turn("number", constraint);

        compile.Should().Throw<ToolEnvelopePlanException>()
            .Which.Diagnostics.Should().Contain(diagnostic =>
                diagnostic.Code == ToolEnvelopePlanDiagnosticCode.InvalidConstraint);
    }

    [Test]
    public void Compile_AcceptsEnumValuesThatDifferBelowDecimalPrecision()
    {
        Action compile = () => Turn("number", "\"enum\":[1,1.00000000000000000000000000000001]");

        compile.Should().NotThrow();
    }

    [Test]
    public void Validator_AgreesWithBigIntegerArithmetic()
    {
        var random = new Random(97);
        for (var schema = 0; schema < 60; schema++)
        {
            var first = Random(random);
            var second = Random(random);
            var (low, high) = first <= second ? (first, second) : (second, first);
            var integer = schema % 3 == 0;
            var range = $"\"minimum\":{Text(low)},\"maximum\":{Text(high)}";
            // The lowest whole number that isn't below low.
            var whole = BigInteger.Divide(low, Unit) * Unit;
            if (integer && (whole < low ? whole + Unit : whole) > high)
            {
                Action compile = () => Turn("integer", range);
                compile.Should().Throw<ToolEnvelopePlanException>();
                continue;
            }

            var turn = Turn(integer ? "integer" : "number", range);

            for (var sample = 0; sample < 20; sample++)
            {
                var value = (sample % 4) switch
                {
                    0 => low + random.Next(-1, 2),
                    1 => high + random.Next(-1, 2),
                    2 => Random(random),
                    _ => Random(random) / Unit * Unit,
                };
                var expected = value >= low && value <= high && (!integer || value % Unit == 0);

                turn.AcceptsValue(Text(value))
                    .Should().Be(expected, $"{Text(low)} <= {Text(value)} <= {Text(high)}");
            }
        }
    }

    // Values are integers scaled by 10^-Scale, finer than decimal's 28 decimal places.
    private const int Scale = 34;
    private static readonly BigInteger Unit = BigInteger.Pow(10, Scale);

    private static BigInteger Random(Random random)
    {
        var fraction = BigInteger.Zero;
        for (var digit = 0; digit < Scale; digit++)
            fraction = (fraction * 10) + (random.Next(4) == 0 ? random.Next(10) : 0);
        return (random.Next(-3, 4) * Unit) + fraction;
    }

    private static string Text(BigInteger value)
    {
        var digits = BigInteger.Abs(value).ToString().PadLeft(Scale + 1, '0');
        return (value < 0 ? "-" : string.Empty) + digits[..^Scale] + "." + digits[^Scale..];
    }

    private static ToolEnvelopeTurn Turn(string type, string constraint)
    {
        var comma = constraint.Length == 0 ? string.Empty : ",";
        var property = $"{{\"type\":\"{type}\"{comma}{constraint}}}";
        return TestCatalog.Turn(tools: [TestCatalog.ValueTool(property, required: false)]);
    }
}
